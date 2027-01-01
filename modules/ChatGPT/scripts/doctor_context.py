"""Explain two narrowly defined doctor warnings. Never change the original verdict."""
from collections import Counter
from contextlib import closing
import os
from pathlib import Path
import re
import sqlite3
import stat
import tomllib


BROWSER_ENV = ("BROWSER_USE_ACCESS_EXECUTOR_ID", "BROWSER_USE_ACCESS_PIPE_PATH",
               "BROWSER_USE_ACCESS_VERIFYING_IDENTITY")
MCP = "mcp.config"
HISTORY = "state.rollout_db_parity"
FAULTS = ("stale rows", "archive mismatches", "duplicate DB paths",
          "malformed file names", "scan errors", "missing archived rows")
METRICS = FAULTS + ("active files", "active rows", "missing active rows",
                    "duplicate rollout thread ids", "archived files", "archived rows", "rows")
MAX_FILES = 4096
UUID = r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}"
ROLLOUT = re.compile(rf"rollout-\d{{4}}-\d\d-\d\dT\d\d-\d\d-\d\d-({UUID})(?:_({UUID}))?\.jsonl(?:\.zst)?")


def count(value):
    return int(value) if re.fullmatch(r"[0-9]{1,10}", str(value)) else None


def browser_only(details, home):
    """Match the entire diagnostic, including other servers and errors."""
    counters = {"configured servers", "disabled servers", "stdio servers", "streamable_http servers"}
    if (set(details) - counters != {"node_repl"} or
            any(count(details[k]) is None for k in counters & details.keys()) or
            not count(details.get("stdio servers")) or not count(details.get("configured servers"))):
        return False
    messages = details["node_repl"]
    if not isinstance(messages, list) or sorted(messages) != sorted(
            "env var " + k + " is not set" for k in BROWSER_ENV):
        return False
    if not home or any(os.environ.get(k) for k in BROWSER_ENV):
        return False
    with (home / "config.toml").open("rb") as stream:
        raw = stream.read(4194305)
    if len(raw) > 4194304:
        return False
    node = tomllib.loads(raw.decode("utf-8-sig"))["mcp_servers"]["node_repl"]
    runtime = Path(os.environ["LOCALAPPDATA"]) / "OpenAI/Codex/runtimes/cua_node"
    exe = Path(node["command"])
    return (node.get("enabled", True) is True and node.get("required", False) is False
            and exe.name.lower() == "node_repl.exe" and exe.parent.name.lower() == "bin"
            and exe.parent.parent.parent == runtime and exe.is_file()
            and sorted(node["env_vars"]) == sorted(BROWSER_ENV)
            and not set(BROWSER_ENV).intersection(node.get("env", {})))


def read_index(path, query):
    # A live WAL must remain visible. Never use immutable mode or create a missing DB.
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=0.5)) as db:
        db.execute("PRAGMA trusted_schema=OFF")
        db.execute("PRAGMA query_only=ON")
        return db.execute(query, (MAX_FILES + 1,)).fetchall()


def logical(path):
    # SQLite can store an extended Windows path, a local account junction or
    # the logical .jsonl path of a compressed rollout.
    raw = str(path).removeprefix("\\\\?\\")
    if not Path(raw).is_absolute() or raw.startswith(("\\\\", "//", "UNC\\")):
        raise ValueError
    return os.path.normcase(str(Path(raw).resolve()).removesuffix(".zst"))


def inventory(home, expected):
    """Check file identity and projection coverage only, without decoding conversations."""
    by_thread = Counter()
    paths = {}
    segments = set()
    pending = [home / "sessions"]
    budget = 4 * MAX_FILES
    while pending:
        folder = pending.pop()
        if getattr(folder.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT or folder.is_symlink():
            return False
        with os.scandir(folder) as entries:
            for entry in entries:
                budget -= 1
                if budget < 0 or entry.is_symlink():
                    return False
                if entry.is_dir(follow_symlinks=False):
                    pending.append(Path(entry.path))
                    continue
                if not entry.name.startswith("rollout-") or not entry.name.endswith((".jsonl", ".jsonl.zst")):
                    continue
                match = ROLLOUT.fullmatch(entry.name)
                if not match or not entry.is_file(follow_symlinks=False):
                    return False
                thread, branch = match.groups()
                segment = branch or thread
                path = logical(entry.path)
                if path in paths or segment in segments or len(paths) >= expected["active files"]:
                    return False
                with open(entry.path, "rb") as stream:
                    prefix = stream.read(4)
                magic = b"\x28\xb5\x2f\xfd" if entry.name.endswith(".zst") else b"{"
                if not prefix.startswith(magic):
                    return False
                paths[path] = thread
                segments.add(segment)
                by_thread[thread] += 1
    if (len(paths) != expected["active files"] or len(by_thread) != expected["active rows"]
            or sum(n > 1 for n in by_thread.values()) != expected["duplicate rollout thread ids"]):
        return False
    rows = read_index(home / "state_5.sqlite",
                      "SELECT id, rollout_path, history_mode, archived FROM threads LIMIT ?")
    if len(rows) != len(by_thread) or {r[0] for r in rows} != set(by_thread):
        return False
    for thread, path, mode, archived in rows:
        if archived or paths.get(logical(path)) != thread or (by_thread[thread] > 1 and mode != "paginated"):
            return False
    projections = read_index(home / "thread_history_1.sqlite",
                             "SELECT thread_id, next_rollout_byte_offset FROM thread_history_projection_state LIMIT ?")
    return (len(projections) == len(segments) and {r[0] for r in projections} == segments
            and all(type(offset) is int and offset > 0 for _, offset in projections))


def history_reason(details, metrics, home):
    if any(metrics[k] for k in FAULTS):
        return "inventory_issue"
    allowed = set(METRICS) | {"scan cap reached", "model providers", "sources",
                              "missing active sample", "duplicate rollout thread id sample"}
    fields = {"rollout DB " + key for key in allowed} | {"default model provider"}
    if (set(details) - fields
            or str(details.get("rollout DB scan cap reached")).lower() != "false"
            or None in metrics.values() or metrics["archived files"] or metrics["archived rows"]
            or metrics["rows"] != metrics["active rows"] or not home
            or metrics["active files"] > MAX_FILES):
        return "unverified"
    if (not metrics["duplicate rollout thread ids"] or not metrics["missing active rows"] or
            metrics["active files"] - metrics["active rows"] != metrics["missing active rows"]):
        return "inventory_issue"
    return "indexed_segments" if inventory(home, metrics) else "inventory_mismatch"


def explain(name, check, metrics, home):
    if check.get("status") != "warning":
        return "unverified"
    try:
        details = check["details"]
        if name == MCP:
            return "host_only" if browser_only(details, home) else "mcp_review"
        return history_reason(details, metrics, home)
    except (OSError, sqlite3.Error, ValueError, TypeError, KeyError, AttributeError, RuntimeError):
        return "unverified"
