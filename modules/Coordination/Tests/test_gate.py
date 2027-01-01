"""Offline tests of the worker admission protocol. Run with Python 3.11 -I -B -S."""
import importlib.util
import json
import os
import threading
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from queue import Queue
from unittest.mock import patch


path = Path(__file__).resolve().parents[1] / "runtime" / "hub_worker.py"
spec = importlib.util.spec_from_file_location("worker_under_test", path)
worker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(worker)  # main() and both upstream adapters remain uncalled.


class GateTests(unittest.TestCase):
    def setUp(self):
        self.out = Queue()
        self.state = dict(busy=0, loaded=False, model="fixture")
        self.actions = []
        self.gate = worker.Gate(self.out.put)
        self.gate.bind(self.state.copy, lambda: self.change("release", False),
                       lambda: self.change("activate", True), lambda: self.actions.append("shutdown"))
        self.pool = ThreadPoolExecutor(max_workers=2)
        self.addCleanup(self.pool.shutdown)

    def change(self, op, loaded):
        self.actions.append(op)
        self.state["loaded"] = loaded

    def command(self, op):
        self.gate.handle({"op": op})
        msg = self.out.get(timeout=3)
        self.assertIs(msg["ok"], True)
        return msg

    def request(self, **kwargs):
        # The check message is a barrier. No timing sleeps or network services.
        result = self.pool.submit(self.gate.enter, **kwargs)
        check = self.out.get(timeout=3)
        self.assertIn("check", check)
        return result, check

    def permit(self, check, ok=True):
        self.gate.handle(dict(op="permit", ticket=check["check"], ok=ok))

    def serve(self, *ops):
        self.gate.serve(json.dumps({"op": op}) + "\n" for op in ops)

    def test_idle_lifecycle_and_closed_default(self):
        self.assertFalse(self.gate.enter())
        self.assertEqual(self.command("status"), dict(self.state, ok=True, pid=os.getpid(), sealed=True))
        self.assertTrue(self.command("activate")["loaded"])
        with self.assertRaises(RuntimeError):
            self.command("shutdown")
        self.assertFalse(self.command("open")["sealed"])
        for op in ("release", "activate", "shutdown"):
            with self.subTest(op=op), self.assertRaises(RuntimeError):
                self.command(op)
        self.assertTrue(self.command("seal")["sealed"])
        self.assertFalse(self.command("release")["loaded"])
        self.assertEqual(self.actions, ["activate", "release"])

    def test_bad_status_never_counts_as_idle(self):
        for key, value in (("busy", -1), ("busy", False), ("busy", None), ("loaded", 0)):
            with self.subTest(key=key, value=value), patch.dict(self.state, {key: value}):
                with self.assertRaises(RuntimeError):
                    self.command("release")
        self.assertEqual(self.actions, [])

    def test_competing_tickets_and_out_of_order_replies(self):
        self.command("open")
        first, a = self.request()
        second, b = self.request(reserved_mib=512)
        self.assertEqual(a["reserveMiB"], 0)
        self.assertEqual(b["reserveMiB"], 512)
        self.assertNotEqual(a["check"], b["check"])
        self.assertEqual(self.command("status")["busy"], 2)
        self.permit(b)
        self.assertTrue(second.result(timeout=3))
        self.permit(a, 1)  # Only a JSON true is a permit.
        self.assertFalse(first.result(timeout=3))
        self.permit(a)
        self.assertEqual(self.command("status")["busy"], 1)
        self.gate.leave()
        self.assertEqual(self.command("status")["busy"], 0)

    def test_duplicate_permit_does_not_reverse_denial(self):
        self.command("open")
        result, check = self.request()
        with self.gate.mutex:
            self.permit(check, False)
            self.permit(check, True)
        self.assertFalse(result.result(timeout=3))
        self.assertEqual(self.command("status")["busy"], 0)

    def test_seal_rejects_pending_but_preserves_accepted_and_queued_work(self):
        self.command("open")
        accepted, a = self.request()
        self.permit(a)
        self.assertTrue(accepted.result(timeout=3))
        pending, b = self.request()
        self.command("seal")
        self.permit(b)
        self.assertFalse(pending.result(timeout=3))
        self.assertFalse(self.gate.enter())
        self.assertEqual(self.command("status")["busy"], 1)
        with self.assertRaises(RuntimeError):
            self.command("release")
        self.state["busy"] = 2  # One task running and a second already queued.
        self.assertEqual(self.command("status")["busy"], 2)
        self.gate.leave()
        for n in (2, 1):
            self.state["busy"] = n
            for op in ("activate", "release", "shutdown"):
                with self.subTest(n=n, op=op), self.assertRaises(RuntimeError):
                    self.command(op)
        self.assertEqual(self.actions, [])
        self.state["busy"] = 0
        self.command("release")
        self.assertEqual(self.actions, ["release"])

    def test_timeout_and_late_reply_do_not_reserve_capacity(self):
        self.command("open")
        # Replace only this module's event factory, not threading used by the test runner.
        event = threading.Event()
        with (patch.object(worker, "threading", Event=lambda: event),
              patch.object(event, "wait", return_value=False) as wait):
            self.assertFalse(self.gate.enter())
        wait.assert_called_once()
        late = self.out.get(timeout=3)
        current, check = self.request()
        self.permit(late)
        self.permit(check, False)
        self.assertFalse(current.result(timeout=3))
        self.assertEqual(self.command("status")["busy"], 0)
        self.assertEqual(self.gate.pending, {})

    def test_timeout_wins_if_permission_arrives_just_before_cleanup(self):
        self.command("open")
        event = threading.Event()

        def timed_out(timeout):
            self.assertGreater(timeout, 0)
            self.permit(self.out.get(timeout=3))
            return False

        with patch.object(worker, "threading", Event=lambda: event), patch.object(event, "wait", timed_out):
            self.assertFalse(self.gate.enter())
        self.assertEqual(self.command("status")["busy"], 0)

    def test_seal_then_reopen_invalidates_old_ticket(self):
        self.command("open")
        result, check = self.request()
        # Hold the re-entrant lock until the delayed ticket has been delivered.
        # This forces a repeatable ordering without relying on thread scheduling.
        with self.gate.mutex:
            self.command("seal")
            self.command("open")
            self.permit(check)
        self.assertFalse(result.result(timeout=3))
        self.assertEqual(self.command("status")["busy"], 0)

    def test_disconnect_wakes_pending_and_keeps_accepted_work(self):
        self.command("open")
        accepted, a = self.request()
        self.permit(a)
        self.assertTrue(accepted.result(timeout=3))
        pending, b = self.request()
        self.serve()
        self.assertFalse(pending.result(timeout=3))
        self.permit(b)
        self.assertFalse(self.gate.enter())
        self.assertEqual(self.gate.snapshot()["busy"], 1)
        self.gate.leave()
        self.assertEqual(self.gate.snapshot()["busy"], 0)
        with self.assertRaises(RuntimeError):
            self.command("open")
        self.assertEqual(self.actions, [])

    def test_disconnect_unused_idle_worker_closes_once(self):
        self.serve()
        self.assertEqual(self.actions, ["shutdown"])

    def test_explicit_shutdown_closes_once(self):
        self.serve("shutdown", "activate")
        self.assertEqual(self.actions, ["shutdown"])
        self.assertTrue(self.out.get(timeout=3)["sealed"])
        self.assertEqual(self.out.get(timeout=3), dict(ok=True, closed=True))

    def test_eof_never_retries_a_failed_explicit_shutdown(self):
        def partial_shutdown():
            self.actions.append("shutdown")
            raise RuntimeError("private callback detail")

        self.gate.shutdown = partial_shutdown
        self.serve("shutdown")
        self.assertEqual(self.actions, ["shutdown"])
        self.assertTrue(self.out.get(timeout=3)["sealed"])
        self.assertEqual(self.out.get(timeout=3), dict(ok=False, error="RuntimeError"))
        self.assertFalse(self.gate.enter())

    def test_disconnect_never_closes_activated_worker_after_release(self):
        self.serve("activate", "release")
        self.assertEqual(self.actions, ["activate", "release"])

    def test_disconnect_never_closes_native_busy_worker(self):
        self.state["busy"] = 1
        self.serve()
        self.assertEqual(self.actions, [])

    def test_disconnect_never_closes_resident_worker(self):
        self.state["loaded"] = True
        self.serve()
        self.assertEqual(self.actions, [])


if __name__ == "__main__":
    unittest.main()
