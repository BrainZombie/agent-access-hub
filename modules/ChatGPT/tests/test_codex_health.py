from pathlib import Path
import json
import sqlite3
import sys
import tempfile
import unittest
from unittest.mock import patch
from subprocess import CompletedProcess

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import codex_health as health


class HealthTests(unittest.TestCase):
    def test_future_doctor_shape_is_not_success(self):
        for checks in ({"renamed": {"status": "ok"}}, {"mcp.config": []}, []):
            result = health.inspect(health.doctor_summary, {"checks": checks})
            self.assertIn("unavailable", result)
        result = health.doctor_summary({"checks": {"mcp.config": {"status": "new"}}})
        self.assertEqual(result["checks"]["mcp.config"], "unknown")

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def test_config(self):
        path = self.root / "config.toml"
        path.write_text('[mcp_servers.node_repl]\nenv_vars=["CODEX_WINDOWS_REGISTERED_CORE"]\n'
                        '[mcp_servers.playwright]\nenabled=false\n'
                        '[computer_use.windows.always_allowed_app_ids]\nprivate="secret"\n',
                        encoding="utf-8-sig")
        result = health.config_report(self.root)
        self.assertTrue(result["node_static_flag_requested"])
        self.assertTrue(result["cua_inline_app_table"])
        self.assertEqual(result["browser_mcp_candidates"], [])
        self.assertNotIn("secret", json.dumps(result))

    def test_missing_database_stays_missing(self):
        self.assertIn("unavailable", health.inspect(health.log_report, self.root))
        self.assertFalse(list(self.root.iterdir()))

    def test_log_filter(self):
        db = sqlite3.connect(self.root / "logs_2.sqlite")
        db.execute("CREATE TABLE logs(id INTEGER PRIMARY KEY, ts, level, feedback_log_body)")
        db.executemany("INSERT INTO logs VALUES(NULL,?,?,?)",
                       [(1, "INFO", "hook failed"), (2, "WARN", "PostToolUse failed secret"),
                        (3, "ERROR", "project doc exceeds remaining budget; truncating")])
        db.commit()
        db.close()
        result = health.log_report(self.root)
        self.assertEqual(result["matching_rows"]["hook_failure"], 1)
        self.assertEqual(result["last_seen_ts"]["instructions_truncated"], 3)
        self.assertNotIn("secret", json.dumps(result))

    def test_doctor_metrics(self):
        result = health.doctor_summary({"checks": {"state.rollout_db_parity": {
            "status": "warning", "details": {"rollout DB stale rows": "0",
            "rollout DB missing active rows": "9", "private": "secret"}}}})
        self.assertEqual(result["rollout"]["stale rows"], 0)
        self.assertEqual(result["rollout"]["missing active rows"], 9)
        self.assertNotIn("secret", json.dumps(result))

    @patch.dict("os.environ", {"NO_PROXY": "localhost"})
    @patch("codex_health.subprocess.run")
    def test_github_route_scoped_to_doctor(self, run):
        exe = self.root / "codex.exe"
        exe.touch()
        run.return_value = CompletedProcess([], 0, b"{}")
        health.probe(self.root, exe, direct_updates=True)
        self.assertEqual([c.kwargs["env"]["NO_PROXY"] for c in run.call_args_list],
                         ["localhost", "localhost", "localhost,api.github.com"])
        health.probe(self.root, exe)
        self.assertEqual(run.call_args.kwargs["env"]["NO_PROXY"], "localhost")

    @patch("codex_health.subprocess.run")
    def test_strict_failure_skips_doctor(self, run):
        exe = self.root / "codex.exe"
        exe.touch()
        run.side_effect = [CompletedProcess([], 0, b"codex-cli 1.0"),
                           CompletedProcess([], 1, b"secret")]
        result = health.probe(self.root, exe)
        self.assertEqual(result["strict_exit"], 1)
        self.assertEqual(run.call_count, 2)
        self.assertNotIn("secret", json.dumps(result))


if __name__ == "__main__":
    unittest.main()
