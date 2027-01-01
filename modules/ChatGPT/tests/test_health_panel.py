"""Temporary data only. No active profile or model required."""
import base64
from pathlib import Path
import json
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import health_panel as panel


class PanelTests(unittest.TestCase):
    def test_handoff_pins_profile_and_disables_custom_monitor(self):
        selected = self.path.parent / "配置 甲"
        selected.mkdir()
        encoded = base64.b64encode(str(selected).encode("utf-8")).decode("ascii")
        args = ["helper", "--zh", "0", encoded, "restricted", "2.1.0.0"]
        with patch.dict(panel.os.environ, {"CODEX_HOME": str(self.path.parent)}):
            self.assertEqual(panel.health_scope(args), (selected, False, "2.1.0.0"))
        with patch.object(panel, "HOME", selected):
            identity = selected.stat()
            panel.verify_config_target(selected / "config.toml", identity)
            with self.assertRaises(ValueError):
                panel.verify_config_target(self.path, identity)
            selected.rename(self.path.parent / "former")
            selected.mkdir()
            with self.assertRaises(ValueError):
                panel.verify_config_target(selected / "config.toml", identity)
        with patch.object(panel, "GUARD_ALLOWED", False), patch("health_panel.subprocess.run") as run:
            self.assertEqual(panel.monitor(), {"restricted": True})
            run.assert_not_called()

    def test_unconfirmed_profile_fails_closed(self):
        for path in ("relative", r"\\example\share\profile", r"X:relative", "X:\\", "x:\\a:ads"):
            with self.assertRaises(ValueError):
                panel.local_home(path)
        with self.assertRaises(ValueError):
            panel.health_scope(["helper", "--zh", "0"])

    @patch("health_panel.ps")
    def test_inventory_ignores_unknown_or_malformed_fields(self, ps):
        ps.return_value = json.dumps({"location": ["unexpected"], "node": "private", "unknown": "private", "cua": 2})
        self.assertEqual(panel.inventory(), {"cua": 2})
        valid = r"X:\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0"
        ps.return_value = json.dumps({"location": valid})
        self.assertEqual(panel.inventory(), {"location": valid})

    def test_only_enumerated_window_states_reach_report(self):
        base = dict(watcher=True, supervisor=True)
        self.assertEqual(panel.monitor_summary(base)["window_guard"], "off")
        for state in panel.WINDOW_REASONS:
            result = panel.monitor_summary(dict(base, window_guard=state, other="private"))
            self.assertEqual(result["window_guard"], state)
            self.assertNotIn("private", json.dumps(result))
        for state in ({"token": "private"}, "private", None, ["private"]):
            self.assertEqual(panel.monitor_summary(dict(base, window_guard=state))["window_guard"], "unavailable")
        self.assertEqual(panel.monitor_summary({"window_guard": "ready"})["window_guard"], "unavailable")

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
        for call in urlopen.call_args_list:
            request = call.args[0]
            self.assertEqual(request.get_method(), "HEAD")
            self.assertEqual(request.get_header("User-agent").split()[0], f"ChatGPTAdminLauncher/{panel.VERSION}")

    def test_direct_updates_require_local_opt_in(self):
        with (patch.object(panel, "HOME", self.path.parent), patch.object(panel, "LOCAL", self.path.parent),
              patch.object(panel, "monitor", return_value={}), patch.object(panel, "probe") as probe,
              patch.object(panel, "inventory", side_effect=lambda: {"location": str(self.path.parent)})):
            marker = panel.LOCAL / "ChatGPTAdminLauncher/direct-github-doctor.enabled"
            marker.parent.mkdir()
            for enabled in (False, True, False):
                if enabled:
                    marker.touch()
                else:
                    marker.unlink(missing_ok=True)
                probe.reset_mock()
                panel.scan(lambda _: None, self.path.parent / "codex.exe")
                self.assertEqual([c.kwargs["direct_updates"] for c in probe.call_args_list], [enabled, enabled])

    def test_report_privacy(self):
        with patch.object(panel, "HOME", self.path.parent), patch.object(panel, "inventory", return_value={}), \
                patch.object(panel, "monitor", return_value={}), patch.object(panel, "cli_path", return_value=None):
            report = panel.scan(lambda _: None, None)
            for lang in (0, 1):
                data = panel.exported(report, lambda *s: s[lang])
                self.assertEqual(data["version"], panel.VERSION)
                output = json.dumps(data)
                for token in ("secret", self.path.parent.name, "KEEP"):
                    self.assertNotIn(token, output)


if __name__ == "__main__":
    unittest.main()
