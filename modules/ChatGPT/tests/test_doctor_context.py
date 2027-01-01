"""Synthetic profiles, no access to the user's live config or conversations."""
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
import codex_health as health
import doctor_context as ctx
import health_panel as panel


class ContextTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name)
        env = patch.dict(os.environ, {"LOCALAPPDATA": str(self.home)})
        env.start()
        self.addCleanup(env.stop)
        for name in ctx.BROWSER_ENV:
            os.environ.pop(name, None)
        self.exe = self.home / "OpenAI/Codex/runtimes/cua_node/abc123/bin/node_repl.exe"
        self.exe.parent.mkdir(parents=True)
        self.exe.touch()
        self.config = self.home / "config.toml"
        self.config.write_text("[mcp_servers.node_repl]\ncommand = " + json.dumps(str(self.exe)) +
                               "\nenv_vars = " + json.dumps(ctx.BROWSER_ENV) + "\n", encoding="utf-8")
        self.mcp = {"configured servers": "2", "disabled servers": "0", "stdio servers": "2",
                    "node_repl": ["env var " + k + " is not set" for k in ctx.BROWSER_ENV]}

    def summary(self, name, details, status="warning", config="ok"):
        data = {"checks": {"config.load": {"status": config}, name: {"status": status, "details": details}}}
        report = health.doctor_summary_bytes(json.dumps(data).encode("utf-8"), self.home)
        self.assertEqual(report["checks"][name], status)
        self.assertNotIn("PRIVATE_VALUE", json.dumps(report))
        self.assertNotIn(self.home.name, json.dumps(report))
        return report

    def test_exact_host_probe_only_preserves_raw_warning(self):
        d = self.summary(ctx.MCP, self.mcp)
        self.assertEqual(d["ok"], 1)
        self.assertEqual(d["total"], 2)
        self.assertEqual(d["context"][ctx.MCP], "host_only")
        self.assertEqual(set(d["node_missing_in_probe"]), set(ctx.BROWSER_ENV))
        for lang in (0, 1):
            label, _ = panel.diagnostic_label(ctx.MCP, "warning", "host_only", lambda *s: s[lang])
            self.assertNotEqual(label, "warning")

    def test_standalone_isolated_python(self):
        result = subprocess.run([sys.executable, "-I", "-B", health.__file__, "--home", str(self.home)],
                                cwd=self.home, stdout=subprocess.PIPE, check=True, timeout=20)
        self.assertEqual(json.loads(result.stdout)["config"]["mcp_enabled_entries"], 1)
        self.assertFalse((self.home / "logs_2.sqlite").exists())

    def test_export_labels_and_raw_checks(self):
        report = self.summary(ctx.MCP, self.mcp)
        item = {"doctor": report, "strict_exit": 0, "startup_output": True, "doctor_exit": 0}
        data = dict(Desktop=item, CLI=item, config={}, processes={}, approvals={}, monitor={}, logs={})
        for lang, label in enumerate(("宿主环境", "Host context")):
            out = panel.exported(data, lambda *s: s[lang])
            self.assertEqual(sum(row[1] == label for row in out["summary"]), 2)
            self.assertEqual(out["checks"]["CLI"]["doctor"]["checks"][ctx.MCP], "warning")
        data["CLI"] = {**item, "doctor": {"unavailable": "ValueError"}}
        self.assertIn("error", [row[1] for row in panel.lines(data, lambda a, b: a)])

    def test_mixed_mcp_failures_stay_visible(self):
        msgs = self.mcp["node_repl"]
        variants = [{"node_repl": msgs[:1]}, {"node_repl": msgs + ["stdio command PRIVATE_VALUE"]},
                    {"node_repl": msgs + ["env var " + health.FLAG + " is not set"]},
                    {"node_repl": ["env var BROWSER_USE_ACCESS_UNKNOWN is not set"]},
                    {"other": "PRIVATE_VALUE"}, {"optional reachability failed": "PRIVATE_VALUE"},
                    {"node_repl": None}, {"node_repl": msgs + msgs}, {"stdio servers": "bad"}]
        for change in variants:
            d = self.summary(ctx.MCP, self.mcp | change)
            self.assertNotEqual(d["context"][ctx.MCP], "host_only")
        self.assertNotEqual(self.summary(ctx.MCP, self.mcp, config="fail")["context"][ctx.MCP], "host_only")
        for status in ("fail", "error"):
            self.assertFalse(self.summary(ctx.MCP, self.mcp, status)["context"])
            self.assertEqual(panel.diagnostic_label(ctx.MCP, status, "host_only", lambda a, b: b)[0], status)

    def test_runtime_and_environment_checked(self):
        with patch.dict(os.environ, {ctx.BROWSER_ENV[0]: "PRIVATE_VALUE"}):
            self.assertNotEqual(self.summary(ctx.MCP, self.mcp)["context"][ctx.MCP], "host_only")
        self.exe.unlink()
        self.assertNotEqual(self.summary(ctx.MCP, self.mcp)["context"][ctx.MCP], "host_only")
        self.config.write_text("[broken", encoding="utf-8")
        self.assertEqual(self.summary(ctx.MCP, self.mcp)["context"][ctx.MCP], "unverified")

    def profile(self):
        files = self.home / "sessions/2026/09/01"
        files.mkdir(parents=True)
        self.tid = "00112233-1234-1234-1234-0123456789ab"
        self.seg = "44556677-1234-1234-1234-0123456789ab"
        stem = "rollout-2026-09-01T12-34-56-" + self.tid
        self.first = files / (stem + ".jsonl")
        self.head = files / (stem + "_" + self.seg + ".jsonl")
        self.first.write_bytes(b'{"type":"test"}\n')
        self.head.write_bytes(b'{"type":"test"}\n')
        self.project = self.home / "thread_history_1.sqlite"
        self.state = self.home / "state_5.sqlite"
        conn = sqlite3.connect(self.state)
        conn.execute("CREATE TABLE threads (id,rollout_path,history_mode,archived)")
        conn.execute("INSERT INTO threads VALUES (?,?,'paginated',0)", (self.tid, str(self.head)))
        conn.commit()
        conn.close()
        conn = sqlite3.connect(self.project)
        conn.execute("CREATE TABLE thread_history_projection_state(thread_id,next_rollout_byte_offset)")
        conn.executemany("INSERT INTO thread_history_projection_state VALUES (?,16)", [(self.tid,), (self.seg,)])
        conn.commit()
        conn.close()
        self.fields = {k: 0 for k in ctx.METRICS}
        self.fields.update({"active files": 2, "active rows": 1, "duplicate rollout thread ids": 1,
                            "missing active rows": 1, "scan cap reached": "false", "rows": 1})

    def reason(self, **overrides):
        details = {"rollout DB " + k: str(v) for k, v in (self.fields | overrides).items()}
        return self.summary(ctx.HISTORY, details)["context"][ctx.HISTORY]

    def test_verified_segments_and_no_database_writes(self):
        self.profile()
        before = [db.read_bytes() for db in (self.state, self.project)]
        self.assertEqual(self.reason(), "indexed_segments")
        self.assertEqual(before, [db.read_bytes() for db in (self.state, self.project)])
        self.assertEqual(self.reason(**{"active files": 3}), "inventory_issue")
        for k in ctx.FAULTS:
            self.assertEqual(self.reason(**{k: 1}), "inventory_issue")
        for k, v in [("scan cap reached", True), ("rows", "unknown"), ("unknown detail", 4),
                     ("archived files", 1)]:
            self.assertEqual(self.reason(**{k: v}), "unverified")
        del self.fields["scan errors"]
        self.assertEqual(self.reason(), "unverified")

    def test_same_counts_wrong_segment_id(self):
        self.profile()
        conn = sqlite3.connect(self.project)
        conn.execute("UPDATE thread_history_projection_state SET thread_id='PRIVATE_VALUE' WHERE thread_id=?",
                     (self.seg,))
        conn.commit()
        conn.close()
        self.assertEqual(self.reason(), "inventory_mismatch")

    def test_stale_head_and_unavailable_index(self):
        self.profile()
        conn = sqlite3.connect(self.state)
        conn.execute("UPDATE threads SET rollout_path=?", (str(self.home / "unrelated.jsonl"),))
        conn.commit()
        conn.close()
        self.assertEqual(self.reason(), "inventory_mismatch")
        self.state.unlink()
        self.assertEqual(self.reason(), "unverified")
        self.assertFalse(self.state.exists())

    def test_corrupt_or_missing_file(self):
        self.profile()
        self.first.write_bytes(b"")
        self.assertEqual(self.reason(), "inventory_mismatch")
        self.first.unlink()
        self.assertEqual(self.reason(), "inventory_mismatch")
