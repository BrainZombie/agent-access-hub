"""Exercise the opt-in observer against isolated data and simulated product changes."""
from contextlib import nullcontext
from pathlib import Path
import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import window_guard as wg


API = """
type AppIdentifier = string;
list_windows(): Promise<Array<Window>>
get_window(input: GetWindowInput): Promise<Window>
get_window_state(input: GetWindowStateInput): Promise<WindowState>
activate_window(input: ActivateWindowInput): Promise<void>
type Window = { app: AppIdentifier; id: number; title?: string }
type GetWindowInput = { app?: AppIdentifier; id: number }
type ActivateWindowInput = { window: Window }
type GetWindowStateInput = { window: Window; include_text?: boolean; include_screenshot?: boolean }
type WindowState = { window: Window; screenshots: Array<Screenshot>; accessibility: AccessibilityState }
"""


def write(path, data):
    path.parent.mkdir(exist_ok=True, parents=True)
    path.write_bytes(data)
    return path


class GuardTests(unittest.TestCase):
    def test_changed_identifier_shape_needs_review(self):
        self.assertTrue(wg.compatible(API))
        self.assertFalse(wg.compatible(API.replace("AppIdentifier = string", "AppIdentifier = number")))

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.ROOT = Path(folder.name).resolve()
        (self.ROOT / "backups").mkdir()
        self.HOME = self.ROOT / "profile"
        self.STOP = self.ROOT / "STOP"
        self.runtime = self.ROOT / "runtime"
        bin_dir = self.runtime / "test/bin"
        exe = write(bin_dir / "node_repl.exe", b"x")
        sky = bin_dir / "node_modules/@oai/sky"
        write(sky / "package.json", b'{"name":"@oai/sky","main":"index.js"}')
        self.entry = write(sky / "index.js", b"no execution")
        self.cfg = write(self.HOME / "config.toml", (
            '[plugins."computer-use@openai-bundled"]\nenabled=true\n'
            f"[mcp_servers.node_repl]\ncommand='{exe}'\n"
            f"[mcp_servers.node_repl.env]\nNODE_REPL_NODE_MODULE_DIRS='{bin_dir / 'node_modules'}'\n"
        ).encode())
        self.saved = write(self.HOME / "computer-use/config.toml", b"untouched")
        self.api = self.plugin("1.0.0")
        self.section = b"## Windows Computer Use\r\nimport cua-window.mjs\r\n\r\n"
        self.instructions = b"\xef\xbb\xbf# Example\r\n" + self.section + b"## Tail"
        self.rules = write(self.HOME / "AGENTS.md", self.instructions)
        self.helper = write(self.HOME / "cua-window.mjs", b"adapter")
        self.template = write(self.ROOT / self.helper.name, self.helper.read_bytes())
        data = wg.enrollment(self.helper.read_bytes(), self.instructions, self.section)
        self.policy = write(self.ROOT / "window-policy.json", data)
        self.marker = write(self.ROOT / "window-v1.enabled", b"")
        self.guard = wg.WindowGuard(self, self, wg.digest(data), self.runtime)
        self.now, self.desktop, self.cli, self.mode = 0, 1, 1, "bridge"
        self.events = []

    def plugin(self, version):
        folder = self.HOME / "plugins/cache/openai-bundled/computer-use" / version
        write(folder / ".codex-plugin/plugin.json",
              wg.encode({"name": "computer-use", "version": version}))
        write(folder / "skills/computer-use/SKILL.md", b"@oai/sky")
        for doc in ("guidance", "confirmations"):
            write(folder / f"docs/{doc}.md", b"reference")
        return write(folder / "docs/api.md", API.encode())

    def safe_file(self, path):
        self.assertEqual(path.lstat().st_nlink, 1)
        self.assertEqual(path.resolve(), path)
        return path.read_bytes()

    def lock(self, *args):
        return nullcontext()

    def log(self, event, **info):
        self.events.append((event, info))

    def observe(self):
        return [self.desktop, self.cli]

    def status(self):
        return dict(release=self.mode, launchers=["protected"] * 2)

    def identity(self, path):
        return path.stat().st_size

    def bridge(self):
        return self

    def new(self, path, data):
        with path.open("xb") as f:
            f.write(data)

    def swap(self, path, before, after):
        self.assertEqual(path.read_bytes(), before)
        path.write_bytes(after)

    def tick(self, n=2):
        for _ in range(n):
            self.guard.tick(self.now)
            self.now += 7

    def test_recheck_changes_and_same_version_reinstall(self):
        self.assertEqual(self.guard.status(), "pending")
        self.tick()
        self.assertEqual(self.guard.status(), "ready")
        self.tick()
        self.assertEqual(len(self.events), 1)
        self.desktop += 1
        self.tick(1)
        self.assertEqual(self.guard.status(), "pending")
        self.cli += 1
        self.tick()
        self.plugin("1.1.0")
        self.tick()
        self.entry.write_bytes(b"runtime changed")
        self.tick()
        self.api.write_bytes(API.encode() + b"\n")
        self.tick()
        self.assertEqual(self.guard.status(), "ready")
        self.assertEqual(len(self.events), 5)
        self.assertEqual(json.loads(self.guard.receipt.read_bytes())["caches"], 2)
        self.assertNotIn(str(self.ROOT), self.guard.receipt.read_text(encoding="utf-8"))

    @unittest.skipUnless(os.name == "nt", "Windows exclusive rename")
    def test_missing_restore_backup(self):
        old = self.instructions.replace(self.section, b"")
        self.rules.write_bytes(old)
        self.helper.unlink()
        self.tick(1)
        self.assertFalse(self.helper.exists())
        self.tick(1)
        self.assertEqual(self.rules.read_bytes(), self.instructions)
        self.assertEqual(self.helper.read_bytes(), b"adapter")
        self.assertEqual(self.saved.read_bytes(), b"untouched")
        self.assertEqual(next((self.ROOT / "backups").glob("*/AGENTS.md")).read_bytes(), old)
        self.assertEqual(self.guard.status(), "ready")

    def test_refuse_unknown_or_partial_edits(self):
        self.rules.write_bytes(self.instructions.replace(b"import", b"use"))
        self.tick()
        self.assertEqual(self.guard.status(), "instructions")
        self.rules.write_bytes(self.instructions + b"\r\ncustom")
        self.helper.write_bytes(b"custom")
        self.tick()
        self.assertEqual(self.guard.status(), "helper")
        self.assertEqual(self.helper.read_bytes(), b"custom")
        self.helper.write_bytes(b"adapter")
        self.tick()
        self.assertEqual(self.guard.status(), "ready")
        self.assertTrue(self.rules.read_bytes().endswith(b"custom"))

    def test_override_or_changed_signature(self):
        self.assertFalse(wg.compatible(API.replace("activate_window", "deactivate_window")))
        self.assertFalse(wg.compatible(API.replace("include_text?", "old_include_text?")))
        write(self.HOME / "AGENTS.override.md", b"override")
        self.helper.unlink()
        self.tick()
        self.assertEqual(self.guard.status(), "instructions")
        self.assertFalse(self.helper.exists())

    def test_skip_unstable_files(self):
        self.rules.write_bytes(self.instructions.replace(self.section, b""))
        self.tick(1)
        self.rules.write_bytes(b"edit in progress")
        self.tick()
        self.assertEqual(self.rules.read_bytes(), b"edit in progress")
        self.assertFalse(self.guard.receipt.exists())

    def test_incompatible_or_paused_never_restores(self):
        self.helper.unlink()
        self.mode = "pending"
        self.tick()
        self.assertEqual(self.guard.status(), "pending")
        self.mode = "native"
        self.plugin("1.2.0").write_bytes(b"unsupported")
        self.tick()
        self.assertEqual(self.guard.status(), "api")
        self.plugin("1.2.0")
        self.cfg.write_bytes(self.cfg.read_bytes().replace(b"true", b"false"))
        self.tick()
        self.assertEqual(self.guard.status(), "disabled")
        self.STOP.touch()
        self.tick()
        self.assertEqual(self.guard.status(), "off")
        self.STOP.unlink()
        self.marker.unlink()
        self.tick()
        self.assertFalse(self.helper.exists())

    def test_tampered_policy_template_and_hardlinks(self):
        self.template.write_bytes(b"other")
        self.tick()
        self.assertEqual(self.guard.status(), "policy")
        self.template.write_bytes(b"adapter")
        os.link(self.helper, self.ROOT / "shared")
        self.tick()
        self.assertEqual(self.guard.status(), "unavailable")
        self.policy.write_bytes(b"{}")
        self.tick()
        self.assertEqual(self.guard.status(), "policy")
        self.assertEqual(self.helper.read_bytes(), b"adapter")
        self.assertFalse(self.guard.receipt.exists())


if __name__ == "__main__":
    unittest.main()
