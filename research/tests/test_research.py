from __future__ import annotations

import contextlib
import io
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

from research.dow4_research.mcp_client import McpClient, McpError, strict_json, tool_data
from research.dow4_research.recorder import Recorder, TraceWriter, load_script

FIXTURE = Path(__file__).with_name("fake_mcp.py")
ROOT = Path(__file__).resolve().parents[2]


class ResearchTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.audit = self.folder / "requests.jsonl"

    def client(self, scenario="native", **kwargs):
        client = McpClient([sys.executable, "-u", str(FIXTURE), scenario, str(self.audit)], **kwargs)
        self.addCleanup(client.close)
        return client

    def requests(self):
        return [json.loads(line) for line in self.audit.read_text(encoding="utf-8").splitlines()]

    def run_record(self, scenario="native", script=None, **kwargs):
        output = self.folder / "trajectory.jsonl"
        writer = TraceWriter(output)
        try:
            with self.client(scenario, timeout=kwargs.pop("timeout", 2)) as client:
                recorder = Recorder(client, writer, duration=kwargs.pop("duration", 5),
                                    max_steps=kwargs.pop("max_steps", 2), interval=0.05, **kwargs)
                summary = recorder.run(script=script)
        finally:
            writer.close()
        rows = [json.loads(line) for line in output.read_text(encoding="utf-8").splitlines()]
        return summary, rows

    def test_handshake_and_dynamic_discovery(self):
        with self.client() as client:
            client.initialize()
            self.assertEqual(set(client.list_tools()), {"dow4_status", "dow4_get_capabilities"})
            tool_data(client.call_tool("dow4_get_capabilities", {}))
            self.assertTrue(client.tools_changed)
            self.assertIn("dow4_observe", client.list_tools())
        self.assertEqual([x["method"] for x in self.requests()[:2]], ["initialize", "notifications/initialized"])

    def test_pagination(self):
        with self.client("pagination") as client:
            client.initialize()
            self.assertEqual(len(client.list_tools()), 2)

    def test_bad_cursor_is_bounded(self):
        with self.client("cursor-loop") as client:
            client.initialize()
            with self.assertRaises(McpError) as error:
                client.list_tools()
            self.assertEqual(error.exception.code, "BAD_TOOLS")
        self.assertEqual(sum(x.get("method") == "tools/list" for x in self.requests()), 2)

    def test_rejects_unknown_protocol(self):
        with self.client("version") as client:
            with self.assertRaises(McpError) as error:
                client.initialize()
            self.assertEqual(error.exception.code, "PROTOCOL_VERSION")
        self.assertNotIn("notifications/initialized", [x.get("method") for x in self.requests()])

    def test_no_initialize_cancellation(self):
        with self.client("init-timeout", timeout=0.15) as client:
            with self.assertRaises(McpError) as error:
                client.initialize()
            self.assertEqual(error.exception.code, "TIMEOUT")
        self.assertEqual([x["method"] for x in self.requests()], ["initialize"])

    def test_timeout_sends_cancel_and_cannot_reuse_session(self):
        with self.client("timeout", timeout=0.2) as client:
            client.initialize()
            with self.assertRaises(McpError) as error:
                client.call_tool("dow4_status", {})
            self.assertEqual(error.exception.code, "TIMEOUT")
            with self.assertRaises(McpError) as second:
                client.call_tool("dow4_status", {})
            self.assertEqual(second.exception.code, "SESSION_CLOSED")
        requests = self.requests()
        self.assertEqual(sum(x.get("method") == "tools/call" for x in requests), 1)
        self.assertEqual(requests[-1]["method"], "notifications/cancelled")
        self.assertEqual(requests[-1]["params"]["requestId"], requests[-2]["id"])

    def test_explicit_cancel_while_waiting(self):
        cancel = threading.Event()
        with self.client("timeout", timeout=2) as client:
            client.initialize()
            timer = threading.Timer(0.1, cancel.set)
            timer.start()
            try:
                with self.assertRaises(McpError) as error:
                    client.call_tool("dow4_status", {}, cancel=cancel)
                self.assertEqual(error.exception.code, "CANCELLED")
            finally:
                timer.join()
        self.assertEqual(self.requests()[-1]["method"], "notifications/cancelled")

    def test_cancel_before_dispatch_sends_nothing(self):
        cancel = threading.Event()
        cancel.set()
        with self.client() as client:
            client.initialize()
            with self.assertRaises(McpError):
                client.call_tool("dow4_status", {}, cancel=cancel)
        self.assertEqual(sum(x.get("method") == "tools/call" for x in self.requests()), 0)

    def test_invalid_stdout_stops(self):
        for scenario in ("bad-stdout", "partial", "oversize", "wrong-id"):
            with self.subTest(scenario=scenario), self.client(scenario, max_message_bytes=4096) as client:
                client.initialize()
                with self.assertRaises(McpError) as error:
                    client.call_tool("dow4_status", {})
                self.assertEqual(error.exception.code, "BAD_FRAME")

    def test_known_between_call_protocol_failure_prevents_later_mutation(self):
        with self.client("between-calls") as client:
            client.initialize()
            deadline = time.monotonic() + 1
            while client._fatal is None and time.monotonic() < deadline:
                time.sleep(0.01)
            self.assertIsNotNone(client._fatal)
            with self.assertRaises(McpError) as error:
                client.call_tool("dow4_issue_order", {"kind": "stop", "entityIds": [42]})
            self.assertEqual(error.exception.code, "BAD_FRAME")
        self.assertFalse(any(x.get("method") == "tools/call" for x in self.requests()))

    def test_invalid_frame_limits_rejected_before_launch(self):
        for limit in (-1, 0, True, 1.5, 128 * 1024 * 1024):
            with self.subTest(limit=limit), self.assertRaises(ValueError):
                McpClient(["does-not-exist"], max_message_bytes=limit)

    def test_stderr_cannot_block_or_pollute_data(self):
        stdout = io.StringIO()
        with contextlib.redirect_stdout(stdout), self.client("stderr") as client:
            client.initialize()
            value = tool_data(client.call_tool("dow4_status", {}))
            self.assertEqual(value["battleGeneration"], 7)
        self.assertEqual(stdout.getvalue(), "")

    def test_server_ping_answered(self):
        with self.client("ping") as client:
            client.initialize()
            client.call_tool("dow4_status", {})
            time.sleep(0.05)
        self.assertTrue(any(x.get("id") == "server-ping" and x.get("result") == {} for x in self.requests()))

    def test_rpc_error_and_tool_error_are_distinct(self):
        with self.client("rpc-error") as client:
            client.initialize()
            with self.assertRaises(McpError) as error:
                client.call_tool("dow4_status", {})
            self.assertEqual(error.exception.code, "RPC_ERROR")
            self.assertEqual(error.exception.response["code"], -32602)
        with self.client("tool-error") as client:
            client.initialize()
            with self.assertRaises(McpError) as error:
                tool_data(client.call_tool("dow4_status", {}))
            self.assertEqual(error.exception.code, "TOOL_ERROR")

    def test_readonly_records_raw_data_and_provenance(self):
        summary, rows = self.run_record(inspect_entities=[42], action_entities=[42])
        self.assertEqual(summary["reason"], "MAX_STEPS")
        self.assertEqual(summary["completedSteps"], 2)
        calls = [x for x in rows if x["type"] == "call"]
        self.assertFalse(any(x["tool"] in {"dow4_issue_order", "dow4_perform_action", "dow4_set_paused"} for x in calls))
        observed = [x for x in rows if x["type"] == "result" and x["tool"] == "dow4_observe"]
        self.assertEqual(len(observed), 2)
        self.assertTrue(observed[0]["response"]["structuredContent"]["truncated"])
        self.assertIsNone(observed[0]["response"]["structuredContent"]["entities"][0]["health"])
        self.assertEqual(observed[0]["nativeProvenance"][0]["battleGeneration"], 7)
        self.assertTrue(all("utc" in row and "elapsedSeconds" in row for row in rows))
        self.assertEqual([row["sequence"] for row in rows], list(range(len(rows))))
        self.assertEqual([x for x in calls if x["tool"] == "dow4_observe"][1]["arguments"]["expectedBattleGeneration"], 7)

    def test_legacy_fallback_labeled_non_atomic(self):
        summary, rows = self.run_record("legacy", max_steps=1)
        self.assertTrue(summary["successfulRun"])
        discovery = next(row for row in rows if row["type"] == "discovery")
        self.assertEqual(discovery["observationMode"], "separate-state-and-entities")
        ticks = [p["tick"] for row in rows if row["type"] == "result" for p in row["nativeProvenance"] if "tick" in p]
        self.assertEqual(ticks, [10, 20])

    def test_generation_change_stops_before_next_action(self):
        script = [{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42]}}] * 2
        summary, rows = self.run_record("generation", script=script)
        self.assertEqual(summary["reason"], "GENERATION_CHANGED")
        self.assertEqual(sum(x["type"] == "call" and x["tool"] == "dow4_issue_order" for x in rows), 1)

    def test_explicit_actions_receive_generation_guard_and_no_retry(self):
        script = [{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42]}}]
        summary, rows = self.run_record(script=script)
        self.assertEqual(summary["reason"], "SCRIPT_COMPLETE")
        calls = [x for x in rows if x["type"] == "call" and x["purpose"] == "script"]
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]["arguments"]["expectedBattleGeneration"], 7)

    def test_stale_script_not_dispatched(self):
        script = [{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42], "expectedBattleGeneration": 99}}]
        summary, rows = self.run_record(script=script)
        self.assertEqual(summary["reason"], "STALE_SCRIPT")
        self.assertFalse(any(x["type"] == "call" and x["purpose"] == "script" for x in rows))

    def test_unsupported_reset_not_simulated_and_all_script_names_preflighted(self):
        script = [{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42]}},
                  {"tool": "dow4_reset", "arguments": {}}]
        summary, rows = self.run_record(script=script)
        self.assertEqual(summary["reason"], "UNSUPPORTED_TOOL")
        self.assertFalse(any(x["type"] == "call" and x["purpose"] == "script" for x in rows))

    def test_action_timeout_has_unmatched_attempt_and_stops(self):
        script = [{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42]}}] * 2
        summary, rows = self.run_record("action-timeout", script=script, timeout=0.2)
        self.assertEqual(summary["reason"], "TIMEOUT")
        calls = [row for row in rows if row["type"] == "call" and row["purpose"] == "script"]
        self.assertEqual(len(calls), 1)
        self.assertFalse(any(row["type"] == "result" and row["callId"] == calls[0]["callId"] for row in rows))
        self.assertTrue(next(row for row in rows if row["type"] == "error")["actionOutcomeMayBeUnknown"])

    def test_menu_and_missing_generation_refuse_actions(self):
        for scenario, code in (("menu", "BATTLE_UNAVAILABLE"), ("missing-generation", "MISSING_GENERATION")):
            with self.subTest(scenario=scenario):
                # Separate paths preserve exclusive-create behavior.
                path = self.folder / f"{scenario}.jsonl"
                writer = TraceWriter(path)
                with self.client(scenario) as client:
                    result = Recorder(client, writer, max_steps=1).run(script=[{"tool": "dow4_issue_order", "arguments": {}}])
                writer.close()
                self.assertEqual(result["reason"], code)

    def test_tool_error_raw_response_is_preserved(self):
        summary, rows = self.run_record("tool-error")
        self.assertEqual(summary["reason"], "TOOL_ERROR")
        self.assertTrue(next(row for row in rows if row["type"] == "result")["response"]["isError"])

    def test_duration_is_finite(self):
        started = time.monotonic()
        summary, _ = self.run_record(duration=0.25, max_steps=10000)
        self.assertIn(summary["reason"], {"DURATION_LIMIT", "TIMEOUT"})
        self.assertLess(time.monotonic() - started, 2)

    def test_nonreading_child_timeout_and_shutdown_bounded(self):
        started = time.monotonic()
        with self.client("not-reading", timeout=0.1) as client:
            with self.assertRaises(McpError):
                client.initialize()
        self.assertLess(time.monotonic() - started, 2)

    def test_script_parse_size_and_nonfinite_rejected(self):
        script = self.folder / "script.jsonl"
        script.write_text('{"tool":"dow4_set_paused","arguments":{"paused":true}}\n', encoding="utf-8")
        steps, digest = load_script(script, 1)
        self.assertEqual(len(steps), 1)
        self.assertEqual(len(digest), 64)
        script.write_text('{"tool":"x","arguments":{"x":NaN}}\n', encoding="utf-8")
        with self.assertRaises(McpError):
            load_script(script, 1)
        for value in ('{"x":1,"x":2}', 'NaN', '{"x":1e999}'):
            with self.assertRaises(ValueError):
                strict_json(value)

    def test_output_never_overwrites_and_ceiling_retains_end(self):
        path = self.folder / "tiny.jsonl"
        writer = TraceWriter(path, max_bytes=4500)
        with self.assertRaises(McpError):
            writer.emit("result", payload="x" * 1000)
        writer.emit("end", reason="OUTPUT_LIMIT")
        writer.close()
        self.assertLess(path.stat().st_size, 4500)
        with self.assertRaises(FileExistsError):
            TraceWriter(path)

    def test_cli_help_has_no_dependencies(self):
        completed = subprocess.run([sys.executable, "-m", "research.dow4_research", "--help"],
                                   cwd=ROOT, capture_output=True, text=True, timeout=5)
        self.assertEqual(completed.returncode, 0)
        self.assertIn("--action-entity", completed.stdout)

    def test_cli_record_stdout_empty_and_exclusive_output(self):
        output = self.folder / "cli.jsonl"
        command = [sys.executable, "-m", "research.dow4_research", "record", "--node", sys.executable,
                   "--server", str(FIXTURE), "--output", str(output), "--max-steps", "1"]
        completed = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, timeout=5)
        self.assertEqual(completed.returncode, 0, completed.stderr)
        self.assertEqual(completed.stdout, "")
        original = output.read_bytes()
        again = subprocess.run(command, cwd=ROOT, capture_output=True, text=True, timeout=5)
        self.assertNotEqual(again.returncode, 0)
        self.assertEqual(output.read_bytes(), original)

    def test_programmatic_bad_script_is_rejected_before_discovery(self):
        summary, rows = self.run_record(script=[{"tool": "dow4_issue_order", "arguments": {"x": float("nan")}}])
        self.assertEqual(summary["reason"], "BAD_SCRIPT")
        self.assertFalse(any(row["type"] == "handshake" for row in rows))

    def test_unexpected_exception_never_records_success(self):
        output = self.folder / "exception.jsonl"
        writer = TraceWriter(output)
        try:
            with self.client() as client:
                recorder = Recorder(client, writer, duration=5, max_steps=1)
                with patch.object(recorder, "observe", side_effect=RuntimeError("fixture unexpected failure")):
                    with self.assertRaises(RuntimeError):
                        recorder.run()
        finally:
            writer.close()
        final = json.loads(output.read_text(encoding="utf-8").splitlines()[-1])
        self.assertEqual(final["type"], "end")
        self.assertEqual(final["reason"], "INCOMPLETE")
        self.assertFalse(final["successfulRun"])
        self.assertEqual(final["completedSteps"], 0)

    @unittest.skipUnless(shutil.which("node") and (ROOT / "server/dist/server.js").is_file() and
                         (ROOT / "server/node_modules/@modelcontextprotocol/sdk").is_dir(),
                         "Build the server and install its dependencies for official SDK interoperability")
    def test_real_node_sdk_production_server_interoperability(self):
        writer = TraceWriter(self.folder / "sdk.jsonl")
        try:
            with McpClient(["node", str(FIXTURE.with_name("sdk_server.mjs"))], timeout=3) as client:
                result = Recorder(client, writer, duration=5, max_steps=1).run(
                    script=[{"tool": "dow4_issue_order", "arguments": {"kind": "stop", "entityIds": [42]}}])
                self.assertEqual(client.server_info["name"], "dow4-mcp")
                self.assertEqual(result["reason"], "SCRIPT_COMPLETE")
        finally:
            writer.close()
        rows = [json.loads(line) for line in (self.folder / "sdk.jsonl").read_text(encoding="utf-8").splitlines()]
        self.assertEqual(next(row for row in rows if row["type"] == "discovery")["observationMode"], "native-observe")


if __name__ == "__main__":
    unittest.main()
