"""Finite observations and explicitly supplied calls; not a Gym/RL environment."""

from __future__ import annotations

import hashlib
import json
import math
from pathlib import Path
import threading
import time
from typing import Any, Sequence
from datetime import datetime, timezone
from uuid import uuid4

from .mcp_client import McpClient, McpError, strict_json, tool_data

READ_TOOLS = frozenset({"dow4_status", "dow4_get_capabilities", "dow4_get_state",
                       "dow4_list_entities", "dow4_observe", "dow4_get_actions",
                       "dow4_inspect_entity", "dow4_get_map", "dow4_get_events"})


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds")


class TraceWriter:
    def __init__(self, path: Path, *, max_bytes: int = 256 * 1024 * 1024):
        self.file = path.open("x", encoding="utf-8", newline="\n")
        self.started = time.monotonic()
        self.sequence = 0
        self.written_bytes = 0
        self.max_bytes = max_bytes

    def emit(self, kind: str, **values: Any) -> None:
        event = {"type": kind, "sequence": self.sequence, "utc": utc_now(),
                 "elapsedSeconds": round(time.monotonic() - self.started, 6), **values}
        line = json.dumps(event, ensure_ascii=False, separators=(",", ":"), allow_nan=False) + "\n"
        size = len(line.encode("utf-8"))
        reserve = 0 if kind == "end" else 4096
        if self.written_bytes + size > self.max_bytes - reserve:
            raise McpError("OUTPUT_LIMIT", "The trajectory reached its byte limit.")
        self.file.write(line)
        self.file.flush()
        self.written_bytes += size
        self.sequence += 1

    def close(self) -> None:
        self.file.close()


def provenance(value: Any) -> list[dict[str, Any]]:
    """Retain separate native sample times, never merge distinct ticks into one."""
    found: list[dict[str, Any]] = []

    def visit(node: Any, path: str, depth: int) -> None:
        if depth > 8 or not isinstance(node, dict):
            return
        keys = ("schemaVersion", "source", "battleGeneration", "tick", "issuedAtTick",
                "selectionRequestedAtTick", "capturedAt", "perspective", "visibilityPolicy")
        if any(key in node for key in ("battleGeneration", "tick", "capturedAt", "issuedAtTick")):
            found.append({"path": path, **{key: node[key] for key in keys if key in node}})
        # Arrays can have thousands of per-entity values; retain them in raw data,
        # but summarize only the response and its named snapshot envelopes.
        for key in ("state", "result", "observation", "snapshot", "entities", "map", "provenance"):
            if key in node:
                visit(node[key], path + "/" + key, depth + 1)

    visit(value, "", 0)
    return found


def load_script(path: Path, max_steps: int) -> tuple[list[dict[str, Any]], str]:
    if path.stat().st_size > 4 * 1024 * 1024:
        raise McpError("BAD_SCRIPT", "Script exceeds 4 MiB.")
    raw = path.read_bytes()
    steps: list[dict[str, Any]] = []
    try:
        for line in raw.decode("utf-8-sig").splitlines():
            if not line.strip():
                continue
            item = strict_json(line)
            if not isinstance(item, dict) or set(item) - {"tool", "arguments"} or not isinstance(item.get("tool"), str) or not isinstance(item.get("arguments"), dict):
                raise ValueError("Invalid script line")
            if len(line.encode("utf-8")) > 60 * 1024 or len(steps) >= max_steps:
                raise ValueError("Script exceeds configured step or line limit")
            steps.append(item)
    except (UnicodeError, ValueError, RecursionError) as exc:
        raise McpError("BAD_SCRIPT", "Each script line must be a bounded JSON object with tool and arguments.") from exc
    if not steps:
        raise McpError("BAD_SCRIPT", "The script contains no calls.")
    return steps, hashlib.sha256(raw).hexdigest()


class Recorder:
    def __init__(self, client: McpClient, writer: TraceWriter, *, duration: float = 60,
                 max_steps: int = 100, interval: float = 0.5, entity_limit: int = 32,
                 inspect_entities: Sequence[int] = (), action_entities: Sequence[int] = (),
                 cancel: threading.Event | None = None):
        if not math.isfinite(duration) or not 0.1 <= duration <= 3600:
            raise ValueError("duration must be 0.1..3600 seconds")
        if type(max_steps) is not int or not 1 <= max_steps <= 10000:
            raise ValueError("max_steps must be 1..10000")
        if not math.isfinite(interval) or not 0.05 <= interval <= 60:
            raise ValueError("interval must be 0.05..60 seconds")
        if type(entity_limit) is not int or not 1 <= entity_limit <= 200:
            raise ValueError("entity_limit must be 1..200")
        for ids in (inspect_entities, action_entities):
            if len(ids) > 16 or any(type(i) is not int or not 0 <= i <= 0x7fffffff for i in ids):
                raise ValueError("Optional entity lists accept at most 16 nonnegative Int32 IDs")
        self.client, self.writer = client, writer
        self.duration, self.max_steps, self.interval = duration, max_steps, interval
        self.entity_limit = entity_limit
        self.inspect_entities, self.action_entities = list(inspect_entities), list(action_entities)
        self.cancel = cancel if cancel is not None else threading.Event()
        self.deadline = time.monotonic() + duration
        self.tools: dict[str, dict[str, Any]] = {}
        self.generation: int | None = None
        self.call_id = 0
        self.steps = 0
        self.observation_mode = "undiscovered"

    def remaining(self) -> float:
        if self.cancel.is_set():
            raise McpError("CANCELLED", "Recording cancelled. No later calls will be dispatched.")
        remaining = self.deadline - time.monotonic()
        if remaining <= 0:
            raise McpError("DURATION_LIMIT", "The recording duration ended.")
        return remaining

    def guarded(self, tool: str, arguments: dict[str, Any]) -> dict[str, Any]:
        args = dict(arguments)
        if tool not in self.tools:
            raise McpError("UNSUPPORTED_TOOL", f"The bridge does not advertise {tool}.")
        properties = self.tools[tool]["inputSchema"].get("properties", {})
        if "expectedBattleGeneration" in properties and self.generation is not None:
            if "expectedBattleGeneration" in args and args["expectedBattleGeneration"] != self.generation:
                raise McpError("STALE_SCRIPT", "The scripted action refers to another battle generation.")
            args["expectedBattleGeneration"] = self.generation
        return args

    def call(self, tool: str, arguments: dict[str, Any], purpose: str, *, read_only: bool = False) -> dict[str, Any]:
        self.remaining()
        if read_only and tool not in READ_TOOLS:
            raise McpError("READ_ONLY", "Record mode does not permit this tool.")
        args = self.guarded(tool, arguments)
        self.call_id += 1
        call_id = self.call_id
        self.writer.emit("call", callId=call_id, purpose=purpose, tool=tool, arguments=args)
        start = time.monotonic()
        raw = self.client.call_tool(tool, args, timeout=self.remaining(), cancel=self.cancel)
        # Preserve errors as returned by MCP before raising. A transport timeout
        # instead leaves an unmatched call plus the final error record.
        data = None
        try:
            data = tool_data(raw)
        finally:
            self.writer.emit("result", callId=call_id, purpose=purpose, tool=tool,
                             latencySeconds=round(time.monotonic() - start, 6),
                             nativeProvenance=provenance(data), response=raw)
        assert data is not None
        for item in provenance(data):
            generation = item.get("battleGeneration")
            if generation is None:
                continue
            if type(generation) is not int or generation < 0:
                raise McpError("BAD_PROVENANCE", "Invalid native battle generation.")
            if self.generation is None:
                self.generation = generation
            elif self.generation != generation:
                raise McpError("GENERATION_CHANGED", "Battle generation changed; recording stopped without further actions.")
        return data

    def discover(self) -> None:
        handshake = self.client.initialize(timeout=self.remaining(), cancel=self.cancel)
        self.writer.emit("handshake", response=handshake)
        self.tools = self.client.list_tools(timeout=self.remaining(), cancel=self.cancel)
        capabilities = self.call("dow4_get_capabilities", {}, "capabilities", read_only=True)
        self.tools = self.client.list_tools(timeout=self.remaining(), cancel=self.cancel)
        if "dow4_observe" in self.tools:
            self.observation_mode = "native-observe"
        elif {"dow4_get_state", "dow4_list_entities"} <= self.tools.keys():
            self.observation_mode = "separate-state-and-entities"
        else:
            raise McpError("UNSUPPORTED_OBSERVATION", "This bridge cannot supply battle observations.")
        for tool, ids in (("dow4_inspect_entity", self.inspect_entities), ("dow4_get_actions", self.action_entities)):
            if ids and tool not in self.tools:
                raise McpError("UNSUPPORTED_TOOL", f"The bridge does not advertise requested {tool}.")
        self.writer.emit("discovery", capabilities=capabilities, tools=list(self.tools.values()),
                         observationMode=self.observation_mode,
                         stepSupported="dow4_step" in self.tools,
                         resetSupported=False,
                         limitations=["Finite sampled observations; no gap-free event stream.",
                                      "No deterministic environment reset or reward function is implemented.",
                                      "Action acknowledgement does not establish completion or success."])

    def observe(self, purpose: str) -> None:
        if self.observation_mode == "native-observe":
            data = self.call("dow4_observe", {"owner": "visible", "limit": self.entity_limit,
                              "includeDetails": True, "includeMap": True}, purpose, read_only=True)
            state = data.get("state", data)
        else:
            state = self.call("dow4_get_state", {}, purpose, read_only=True)
            if state.get("available") is False:
                raise McpError("BATTLE_UNAVAILABLE", "An active offline battle is required.")
            data = self.call("dow4_list_entities", {"owner": "visible", "limit": self.entity_limit}, purpose, read_only=True)
        if isinstance(state, dict) and state.get("available") is False:
            raise McpError("BATTLE_UNAVAILABLE", "An active offline battle is required.")
        if self.generation is None or not any("battleGeneration" in item for item in provenance(data)) or not any("battleGeneration" in item for item in provenance(state)):
            raise McpError("MISSING_GENERATION", "Observation lacks a battle generation; refusing unguarded recording.")
        for tool, ids in (("dow4_inspect_entity", self.inspect_entities), ("dow4_get_actions", self.action_entities)):
            for entity_id in ids:
                self.call(tool, {"entityId": entity_id}, purpose, read_only=True)

    def run(self, *, script: list[dict[str, Any]] | None = None, script_sha256: str | None = None) -> dict[str, Any]:
        reason, success = "INCOMPLETE", False
        self.writer.emit("header", schemaVersion=1, runId=str(uuid4()), mode="record" if script is None else "script",
                         durationSeconds=self.duration, maxSteps=self.max_steps, intervalSeconds=self.interval,
                         entityLimit=self.entity_limit, inspectEntities=self.inspect_entities,
                         actionEntities=self.action_entities, scriptSha256=script_sha256,
                         automaticRetries=False, deterministicReplay=False)
        try:
            if script is not None and (not script or len(script) > self.max_steps):
                raise McpError("BAD_SCRIPT", "The explicit script must fit the configured step limit.")
            if script is not None:
                for item in script:
                    if not isinstance(item, dict) or set(item) != {"tool", "arguments"} or not isinstance(item["tool"], str) or not isinstance(item["arguments"], dict):
                        raise McpError("BAD_SCRIPT", "Every explicit script entry needs tool and arguments.")
                    try:
                        json.dumps(item, allow_nan=False)
                    except (ValueError, TypeError, RecursionError) as exc:
                        raise McpError("BAD_SCRIPT", "Script arguments must be finite JSON.") from exc
            self.discover()
            if script is not None:
                # Check all names before any script action. Tool capability can
                # still be revoked at dispatch; the server revalidates each call.
                for item in script:
                    if item["tool"] not in self.tools:
                        raise McpError("UNSUPPORTED_TOOL", f"The bridge does not advertise {item['tool']}; step/reset are never simulated.")
                self.observe("before-script")
            for index in range(self.max_steps):
                self.remaining()
                if script is None:
                    self.observe("observation")
                else:
                    item = script[index]
                    tool = item["tool"]
                    if tool not in READ_TOOLS:
                        properties = self.tools[tool]["inputSchema"].get("properties", {})
                        if "expectedBattleGeneration" not in properties:
                            raise McpError("UNGUARDED_ACTION", "Scripted mutation lacks a supported battle-generation guard.")
                    self.call(tool, item["arguments"], "script")
                    self.observe("after-script")
                self.steps += 1
                if script is not None and self.steps == len(script):
                    reason = "SCRIPT_COMPLETE"
                    break
                if self.steps == self.max_steps:
                    reason = "MAX_STEPS"
                    break
                # Sleep after work: never queue catch-up bursts when inference,
                # serialization or the game is slower than the requested cadence.
                if self.cancel.wait(min(self.interval, self.remaining())):
                    raise McpError("CANCELLED", "Recording cancelled between samples.")
            success = True
        except McpError as exc:
            reason = exc.code
            success = reason == "DURATION_LIMIT"
            if reason != "OUTPUT_LIMIT":
                try:
                    self.writer.emit("error", code=exc.code, message=str(exc), details=exc.response,
                                     lastCallId=self.call_id,
                                     actionOutcomeMayBeUnknown=exc.code in {"TIMEOUT", "CANCELLED", "SERVER_EXITED", "BAD_FRAME"})
                except McpError as output_exc:
                    if output_exc.code != "OUTPUT_LIMIT":
                        raise
        except KeyboardInterrupt:
            reason, success = "CANCELLED", False
        finally:
            summary = {"reason": reason, "successfulRun": success, "completedSteps": self.steps,
                       "lastCallId": self.call_id, "battleGeneration": self.generation}
            self.writer.emit("end", **summary)
        return summary
