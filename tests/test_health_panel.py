"""Temporary data only. No active profile or model required."""
from pathlib import Path
import json
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import health_panel as panel


class PanelTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.path = Path(temp.name) / "config.toml"
        self.raw = (f"[mcp_servers.node_repl]\ncommand = '{panel.RUNTIME / 'abc/bin/node_repl.exe'}'\n"
                    f'env_vars = ["KEEP", "{panel.FLAG}"]  # ok\n'
                    f'[mcp_servers.node_repl.env]\nNODE_REPL_UNTRUSTED_ENV_ALLOWLIST="{panel.FLAG}"\n'
                    '[other]\nkey = "secret"\n').replace("\n", "\r\n").encode("utf-8-sig")
        self.path.write_bytes(self.raw)

    def test_repair_restore(self):
        new = panel.plan(self.raw)
        self.assertEqual(new, self.raw.replace(b', "CODEX_WINDOWS_REGISTERED_CORE"', b""))
        self.assertIsNone(panel.plan(new))
        saved = panel.replace(self.path, self.raw, new)
        self.assertEqual(self.path.read_bytes(), new)
        self.assertEqual(saved.read_bytes(), self.raw)
        panel.replace(self.path, new, saved.read_bytes())
        self.assertEqual(self.path.read_bytes(), self.raw)

    def test_custom_runtime_and_explicit_value(self):
        self.assertIsNone(panel.plan(self.raw, self.path.parent))
        self.assertIsNone(panel.plan(self.raw.replace(b"[other]", b'CODEX_WINDOWS_REGISTERED_CORE="1"\n[other]')))

    def test_changed_in_meantime(self):
        self.path.write_bytes(b"changed = true")
        with self.assertRaises(ValueError):
            panel.replace(self.path, self.raw, panel.plan(self.raw))
        self.assertEqual(self.path.read_bytes(), b"changed = true")

    def test_browser_single_entry(self):
        data = b'[mcp_servers.playwright]\r\ncommand="x"\r\n[mcp_servers.keep]\nenabled=true'
        result = panel.browser_plan(data, "playwright")
        self.assertEqual(result.replace(b"enabled = false\r\n", b""), data)
        self.assertIsNone(panel.browser_plan(result, "playwright"))
        explicit = data.replace(b'command="x"', b'enabled = true # retain')
        self.assertIn(b"enabled = false # retain", panel.browser_plan(explicit, "playwright"))
        with self.assertRaises(ValueError):
            panel.browser_plan(data, "keep")

    @patch("health_panel.urllib.request.urlopen")
    def test_network_identifies_launcher_and_keeps_denial(self, urlopen):
        urlopen.side_effect = [panel.HTTPError("https://chatgpt.com", 403, "Denied", {}, None), OSError()]
        result = panel.network()
        self.assertTrue(result["chatgpt.com"].startswith("HTTP 403 /"))
        self.assertEqual(result["ab.chatgpt.com"], "unavailable")
        self.assertTrue(urlopen.call_args.args[0].get_header("User-agent").startswith("ChatGPTAdminLauncher/"))

    def test_report_privacy(self):
        with patch.object(panel, "HOME", self.path.parent), patch.object(panel, "inventory", return_value={}), \
                patch.object(panel, "monitor", return_value={}), patch.object(panel, "cli_path", return_value=None):
            report = panel.scan(lambda _: None, None)
            for lang in (0, 1):
                output = json.dumps(panel.exported(report, lambda *s: s[lang]))
                for token in ("secret", self.path.parent.name, "KEEP"):
                    self.assertNotIn(token, output)


if __name__ == "__main__":
    unittest.main()
