"""Optional local diagnostics. Python 3.11+. Never print raw config or logs."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import re
import sqlite3
import subprocess
import sys
import tomllib

if __name__ == "__main__" and sys.flags.isolated:
    # Isolated Python omits the script directory. Only add this trusted checkout.
    sys.path.insert(0, str(Path(__file__).resolve().parent))

from doctor_context import BROWSER_ENV, HISTORY, MCP, METRICS, count, explain

FLAG = "CODEX_WINDOWS_REGISTERED_CORE"
SIGNALS = {
    "instructions_truncated": r"project doc exceeds remaining budget",
    "hook_failure": r"(?:posttooluse|sessionstart|userpromptsubmit|hook\b).{0,120}(?:failed|timed out|non-zero)|failed to (?:run|execute) hook",
    "mcp_timeout": r"(?:mcp|handshak).{0,120}(?:timed out|timeout)",
    "unrecognized_config": r"unrecognized configuration setting|unknown configuration field",
    "history_unknown_turn": r"dropping turn-scoped item for unknown turn id",
    "analytics_delivery": r"analytics delivery failed",
}
CHECKS = ("config.load", "mcp.config", "state.rollout_db_parity",
          "terminal.env", "updates.status", "windows.uac")


def config_report(home):
    with (home / "config.toml").open("rb") as stream:
        raw = stream.read(4194305)
    if len(raw) > 4194304:
        raise ValueError
    data = tomllib.loads(raw.decode("utf-8-sig"))
    servers = data.get("mcp_servers", {})
    active = {k for k, v in servers.items() if v.get("enabled", True)}
    plugins = data.get("plugins", {})
    node = servers.get("node_repl", {})
    windows = data.get("computer_use", {}).get("windows", {})
    return {
        "mcp_enabled_entries": len(active),
        "plugin_entries": len(plugins),
        "plugins_explicitly_enabled": sum(v.get("enabled") is True for v in plugins.values()),
        "browser_mcp_candidates": sorted(active & {"playwright", "chrome-devtools", "chrome_devtools"}),
        "node_static_flag_requested": FLAG in node.get("env_vars", []),
        "cua_inline_app_table": "always_allowed_app_ids" in windows,
        "project_doc_max_bytes": data.get("project_doc_max_bytes") if
        type(data.get("project_doc_max_bytes")) is int else None,
    }


def log_report(home):
    counts = dict.fromkeys(SIGNALS, 0)
    latest = {}
    uri = (home / "logs_2.sqlite").as_uri() + "?mode=ro"
    with closing(sqlite3.connect(uri, uri=True, timeout=1)) as db:
        db.execute("PRAGMA trusted_schema=OFF")
        rows = db.execute("""
            SELECT ts, level, substr(feedback_log_body,1,4096)
            FROM logs ORDER BY id DESC LIMIT 30000
        """)
        total = warnings = 0
        newest = oldest = None
        for ts, level, body in rows:
            total += 1
            if type(ts) is int:
                if newest is None:
                    newest = ts
                oldest = ts
            if level not in ("WARN", "ERROR"):
                continue
            warnings += 1
            for key, pattern in SIGNALS.items():
                if re.search(pattern, body or "", re.I):
                    counts[key] += 1
                    if type(ts) is int:
                        latest.setdefault(key, ts)
    return dict(rows=total, warnings_and_errors=warnings, newest_ts=newest,
                oldest_ts=oldest, matching_rows=counts, last_seen_ts=latest)


def doctor_summary(data, home=None):
    checks = data["checks"]
    if (not isinstance(checks, dict) or not set(CHECKS).intersection(checks)
            or not all(isinstance(item, dict) for item in checks.values())):
        # A completely renamed schema is not evidence of a healthy installation.
        raise ValueError
    statuses = {}
    for name in CHECKS:
        if name in checks:
            value = checks[name].get("status")
            statuses[name] = value if value in ("ok", "warning", "error", "fail", "skipped") else "unknown"
    parity = checks.get(HISTORY, {}).get("details")
    node_info = checks.get(MCP, {}).get("details")
    parity = parity if isinstance(parity, dict) else {}
    messages = node_info.get("node_repl") if isinstance(node_info, dict) else None
    if isinstance(messages, str):
        messages = [messages]
    metrics = {k: count(parity.get("rollout DB " + k)) for k in METRICS}
    missing = [k for k in (FLAG, *BROWSER_ENV) if isinstance(messages, list)
               and "env var " + k + " is not set" in messages]
    reasons = {}
    for key in (MCP, HISTORY):
        if statuses.get(key) == "warning":
            reasons[key] = (explain(key, checks[key], metrics, home)
                            if statuses.get("config.load") == "ok" else "unverified")
    return dict(total=len(checks), ok=sum(v.get("status") == "ok" for v in checks.values()),
                checks=statuses, rollout=metrics, node_missing_in_probe=missing, context=reasons)


def probe(home, exe, *, direct_updates=False):
    if not exe.is_absolute() or exe.name.lower() != "codex.exe" or not exe.is_file():
        raise ValueError

    def run(*args):
        env = dict(os.environ, CODEX_HOME=str(home))
        if direct_updates and "doctor" in args:
            previous = env.get("NO_PROXY", env.get("no_proxy", ""))
            value = ",".join(filter(None, (previous, "api.github.com")))
            env["NO_PROXY"] = value
            if "no_proxy" in env:
                env["no_proxy"] = value
        return subprocess.run([str(exe), *args], env=env,
                              stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, timeout=30,
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))

    version = run("--version").stdout.decode("utf-8", "replace").strip()
    start = run("app-server", "--strict-config", "--print-startup-config")
    result = {"strict_exit": start.returncode, "startup_output": bool(start.stdout.strip()),
              "version": version if re.fullmatch(r"codex-cli [0-9][\w.+-]{0,60}", version) else None}
    if start.returncode == 0 and result["startup_output"]:
        result["github_direct_requested"] = direct_updates
        doctor = run("--strict-config", "doctor", "--json")
        result["doctor_exit"] = doctor.returncode
        result["doctor"] = inspect(doctor_summary_bytes, doctor.stdout, home)
    return result


def doctor_summary_bytes(raw, home=None):
    return doctor_summary(json.loads(raw), home)


def inspect(fn, *args, **kwargs):
    try:
        return fn(*args, **kwargs)
    except (OSError, sqlite3.Error, ValueError, TypeError, KeyError, AttributeError,
            subprocess.TimeoutExpired, RecursionError) as error:
        return {"unavailable": type(error).__name__}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--home", type=Path, default=Path(os.environ.get("CODEX_HOME") or Path.home() / ".codex"))
    parser.add_argument("--desktop", type=Path, help="Trusted absolute path to bundled codex.exe")
    parser.add_argument("--cli", type=Path, help="Trusted absolute path to standalone codex.exe")
    args = parser.parse_args()
    home = args.home.absolute()
    report = {"config": inspect(config_report, home), "logs": inspect(log_report, home)}
    for key in ("desktop", "cli"):
        if getattr(args, key):
            report[key] = inspect(probe, home, getattr(args, key))
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
