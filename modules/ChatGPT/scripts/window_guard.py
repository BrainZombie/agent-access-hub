"""Optional, standard-user extension for an existing per-user compatibility monitor.

The monitor provides verified file reads, a transaction lock, atomic replacement
and the existing Desktop/CLI release checks. No plugin code is imported here.
"""
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import tomllib
from uuid import uuid4


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encode(value):
    return (json.dumps(value, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")


def enrollment(helper, instructions, section):
    """Pin a reviewed section locally, including its original byte boundaries."""
    if not section.startswith(b"## Windows Computer Use") or instructions.count(section) != 1:
        raise ValueError("section")
    if instructions.count(b"cua-window.mjs") != 1 or b"cua-window.mjs" not in section:
        raise ValueError("reference")
    head, tail = instructions.split(section)
    return encode(dict(helper=digest(helper), rule=section.decode("utf-8"),
                       offset=len(head), absent=digest(head + tail)))


class Review(Exception):
    pass


def require(condition, reason):
    if not condition:
        raise Review(reason)


def compatible(api):
    # Require the documented method and field shapes used by the adapter.
    api = re.sub(r"//[^\r\n]*", "", api)
    if not re.search(r"(?m)^\s*type\s+AppIdentifier\s*=\s*string\s*(?:;|$)", api):
        return False
    for method, args, returns in (
        ("list_windows", "", "Array<Window>"), ("get_window", "input: GetWindowInput", "Window"),
        ("get_window_state", "input: GetWindowStateInput", "WindowState"),
        ("activate_window", "input: ActivateWindowInput", "void"),
    ):
        signature = re.escape(f"{method}({args}): Promise<{returns}>")
        if not re.search(r"(?m)^\s*" + signature + r"\s*(?:;|$)", api):
            return False
    for kind, fields in (
        ("Window", ("app: AppIdentifier", "id: number", "title?: string")),
        ("GetWindowInput", ("app?: AppIdentifier", "id: number")),
        ("ActivateWindowInput", ("window: Window",)),
        ("GetWindowStateInput", ("include_screenshot?: boolean", "include_text?: boolean", "window: Window")),
        ("WindowState", ("window: Window", "screenshots: Array<Screenshot>", "accessibility: AccessibilityState")),
    ):
        match = re.search(r"\btype " + kind + r"\s*=\s*\{([^}]*)\}", api)
        if not match or not all(re.search(r"(?:^|;)\s*" + re.escape(f) + r"\s*(?:;|\||$)", match[1])
                                for f in fields):
            return False
    return True


class WindowGuard:
    def __init__(self, host, upgrades, policy_hash, runtime):
        self.host, self.upgrades = host, upgrades
        self.root, self.home = host.ROOT, host.HOME
        self.pin, self.runtime = policy_hash, runtime
        self.marker = self.root / "window-v1.enabled"
        self.receipt = self.root / "window-status.json"
        self.helper, self.rules = self.home / "cua-window.mjs", self.home / "AGENTS.md"
        self.next = 0
        self.seen = self.previous = None

    def read(self, path):
        return self.host.safe_file(path)

    def optional(self, path):
        try:
            path.lstat()
        except FileNotFoundError:
            return None
        return self.read(path)

    def plugins(self):
        base = self.home / "plugins/cache/openai-bundled/computer-use"
        versions = {}
        require(base.resolve(strict=True) == base, "plugin")
        # Cached versions can coexist during rollout. Never assume the newest is active.
        for folder in base.iterdir():
            if not folder.is_dir():
                continue
            v = folder.name
            require(len(versions) < 32 and re.fullmatch(r"[0-9]{1,8}(?:\.[0-9]{1,8}){2,3}", v), "plugin")
            parts = [self.read(folder / name) for name in (
                ".codex-plugin/plugin.json", "skills/computer-use/SKILL.md",
                "docs/api.md", "docs/guidance.md", "docs/confirmations.md")]
            meta = json.loads(parts[0])
            require(meta.get("name") == "computer-use" and meta.get("version") == v, "plugin")
            require(b"@oai/sky" in parts[1] and compatible(parts[2].decode("utf-8")), "api")
            versions[v] = [self.upgrades.identity(folder), list(map(digest, parts))]
        require(versions, "plugin")
        return versions

    def node(self):
        cfg = tomllib.loads(self.read(self.home / "config.toml").decode("utf-8-sig"))
        plugin = cfg.get("plugins", {}).get("computer-use@openai-bundled", {})
        node = cfg.get("mcp_servers", {}).get("node_repl", {})
        require(plugin.get("enabled") is True and node.get("enabled", True) is True, "disabled")
        exe = Path(node.get("command", ""))
        modules = Path(node.get("env", {}).get("NODE_REPL_NODE_MODULE_DIRS", ""))
        require(exe.parent.parent.parent == self.runtime and exe.parent.name == "bin"
                and exe.name == "node_repl.exe" and modules == exe.parent / "node_modules"
                and exe.resolve(strict=True) == exe and exe.is_file(), "runtime")
        sky = modules / "@oai/sky"
        manifest = self.read(sky / "package.json")
        package = json.loads(manifest)
        main = (sky / package["main"]).resolve(strict=True)
        require(package.get("name") == "@oai/sky" and main.is_relative_to(sky) and main.is_file(), "runtime")
        return [self.upgrades.identity(exe), digest(manifest), self.upgrades.identity(main)]

    def inspect(self):
        if self.host.STOP.exists() or self.optional(self.marker) is None:
            raise Review("off")
        require(self.read(self.marker) == b"", "policy")
        raw = self.read(self.root / "window-policy.json")
        require(digest(raw) == self.pin, "policy")
        policy = json.loads(raw)
        source = self.read(self.root / "cua-window.mjs")
        require(digest(source) == policy["helper"], "policy")
        release = self.upgrades.status()
        if release.get("release") == "pending":
            raise Review("updating")
        require(release.get("release") in ("bridge", "mixed", "native"), "release")
        require(release.get("launchers") == ["protected", "protected"], "release")
        node, plugins = self.node(), self.plugins()
        require(not self.optional(self.home / "AGENTS.override.md"), "instructions")
        helper, rules = self.optional(self.helper), self.read(self.rules)
        require(helper in (None, source), "helper")
        section = policy["rule"].encode("utf-8")
        edits = []
        if helper is None:
            edits.append((self.helper, None, source))
        if digest(rules) == policy["absent"]:
            pos = policy["offset"]
            edits.append((self.rules, rules, rules[:pos] + section + rules[pos:]))
        else:
            require(rules.count(section) == 1 and rules.count(b"cua-window.mjs") == 1
                    and rules.count(b"## Windows Computer Use") == 1, "instructions")
        stamp = digest(encode([self.pin, release, self.upgrades.observe(), plugins, node,
                               helper is not None, digest(rules)]))
        return stamp, edits, len(plugins)

    def status(self):
        try:
            stamp, edits, count = self.inspect()
            receipt = json.loads(self.optional(self.receipt) or b"{}")
            if edits or receipt.get("stamp") != stamp:
                return "pending"
            return "ready"
        except Review as exc:
            return "pending" if str(exc) == "updating" else str(exc)
        except Exception:
            return "unavailable"

    def apply(self, stamp, edits):
        lib = self.host.bridge()
        if edits:
            backups = self.root / "backups"
            require(backups.resolve(strict=True) == backups, "backup")
            folder = backups / ("window-" + uuid4().hex)
            folder.mkdir()
            require(folder.resolve(strict=True) == folder, "backup")
            for path, before, after in edits:
                if before is not None:
                    lib.new(folder / path.name, before)
                    require(self.read(folder / path.name) == before, "backup")
            lib.new(folder / "before.json", encode({p.name: digest(b) if b is not None else None
                                                    for p, b, _ in edits}))
            require(self.inspect()[0] == stamp, "updating")
            for path, before, after in edits:
                require(not self.host.STOP.exists() and self.read(self.marker) == b"", "off")
                require(self.optional(path) == before, "updating")
                if before is None:
                    # On Windows rename refuses to overwrite a concurrently created file.
                    require(os.name == "nt", "platform")
                    tmp = path.with_name("." + uuid4().hex + ".tmp")
                    lib.new(tmp, after)
                    try:
                        os.rename(tmp, path)
                    finally:
                        if self.optional(tmp) == after:
                            tmp.unlink()
                else:
                    lib.swap(path, before, after)
                require(self.read(path) == after, "verify")
        final, remaining, count = self.inspect()
        require(not remaining and (edits or final == stamp), "updating")
        prior = self.optional(self.receipt)
        if edits or json.loads(prior or b"{}").get("stamp") != final:
            receipt = encode(dict(stamp=final, checked=datetime.now(timezone.utc).isoformat(), caches=count))
            if prior is None:
                lib.new(self.receipt, receipt)
            else:
                lib.swap(self.receipt, prior, receipt)
            self.host.log("window-verified", repaired=len(edits), caches=count)
        return final

    def tick(self, now):
        if now < self.next:
            return
        self.next = now + 6
        try:
            stamp, edits, _ = self.inspect()
            if stamp != self.seen:
                self.seen = stamp
                return
            if self.previous == stamp and self.optional(self.receipt) is not None:
                if json.loads(self.read(self.receipt)).get("stamp") == stamp:
                    return
            with self.host.lock("transaction.lock", .1):
                require(self.inspect()[0] == stamp, "updating")
                self.previous = self.seen = self.apply(stamp, edits)
        except Exception as exc:
            reason = str(exc) if isinstance(exc, Review) else "unavailable"
            self.seen = None
            if self.previous != reason and reason != "off":
                self.host.log("window-review", reason=reason)
            self.previous = reason
