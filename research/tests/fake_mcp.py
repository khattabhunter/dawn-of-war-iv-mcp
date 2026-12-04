"""Deterministic subprocess fixture. Never connects to the game or a network."""

import json
from pathlib import Path
import sys
import time

scenario = sys.argv[1] if len(sys.argv) > 1 else "native"
audit = Path(sys.argv[2]) if len(sys.argv) > 2 else None
discovered = False
initialized = False
observations = 0
calls = 0


def send(value):
    sys.stdout.write(json.dumps(value, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def tool(name, guarded=False):
    return {"name": name, "inputSchema": {"type": "object", "properties":
            {"expectedBattleGeneration": {"type": "integer"}} if guarded else {}},
            "annotations": {"readOnlyHint": name != "dow4_issue_order"}}


def payload(data, error=False):
    return {"content": [{"type": "text", "text": json.dumps(data)}],
            "structuredContent": data, "isError": error}


if scenario == "not-reading":
    time.sleep(30)
    raise SystemExit

for line in sys.stdin:
    request = json.loads(line)
    if audit:
        with audit.open("a", encoding="utf-8") as file:
            file.write(json.dumps(request) + "\n")
    method = request.get("method")
    if method == "notifications/initialized":
        initialized = True
        if scenario == "between-calls":
            print("invalid stdout between requests", flush=True)
        continue
    if "id" not in request or "method" not in request:
        continue
    request_id = request["id"]
    if method == "initialize":
        if scenario == "init-timeout":
            continue
        result = {"protocolVersion": "invalid" if scenario == "version" else "2025-11-25",
                  "serverInfo": {"name": "fake-dow4", "version": "fixture"}, "capabilities": {"tools": {"listChanged": True}}}
    elif not initialized:
        raise RuntimeError("Missing initialized notification")
    elif method == "tools/list":
        entries = [tool("dow4_status"), tool("dow4_get_capabilities")]
        if discovered:
            entries += [tool("dow4_get_state"), tool("dow4_list_entities"),
                        tool("dow4_issue_order", True), tool("dow4_set_paused", True),
                        tool("dow4_get_actions", True), tool("dow4_inspect_entity", True),
                        tool("dow4_get_map", True), tool("dow4_perform_action", True)]
            if scenario != "legacy":
                entries += [tool("dow4_observe", True)]
        result = {"tools": entries}
        if scenario == "pagination" and "cursor" not in request.get("params", {}):
            result = {"tools": entries[:1], "nextCursor": "two"}
        elif scenario == "pagination":
            result = {"tools": entries[1:]}
        if scenario == "cursor-loop":
            result = {"tools": [], "nextCursor": "loop"}
    elif method == "tools/call":
        calls += 1
        name = request["params"]["name"]
        args = request["params"].get("arguments", {})
        if scenario == "timeout" and name == "dow4_status":
            continue
        if scenario == "bad-stdout":
            print("An accidental log on stdout", flush=True)
            continue
        if scenario == "partial":
            sys.stdout.write('{"jsonrpc":"2.0"')
            sys.stdout.flush()
            break
        if scenario == "oversize":
            print("x" * 5000, flush=True)
            continue
        if scenario == "rpc-error":
            send({"jsonrpc": "2.0", "id": request_id, "error": {"code": -32602, "message": "fixture invalid params"}})
            continue
        if scenario == "ping":
            send({"jsonrpc": "2.0", "id": "server-ping", "method": "ping"})
        if name == "dow4_get_capabilities":
            discovered = True
            send({"jsonrpc": "2.0", "method": "notifications/tools/list_changed"})
            result = payload({"methods": ["game.observe", "game.state", "game.entities", "game.order"],
                              "supportedOrderKinds": ["move", "stop"]})
        elif name in {"dow4_observe", "dow4_get_state", "dow4_list_entities"}:
            observations += 1
            generation = 8 if scenario == "generation" and observations >= 2 else 7
            state = {"available": True, "battleGeneration": generation, "tick": observations * 10,
                     "capturedAt": "2026-01-01T00:00:00Z", "resources": {"Power": {"value": 99}}}
            entities = [{"id": 42, "position": {"x": 1.0, "y": 2.0}, "health": None, "unavailableFields": ["health"]}]
            data = state if name == "dow4_get_state" else {**state, "entities": entities, "truncated": True}
            if name == "dow4_observe":
                data.update({"state": state, "source": "native", "schemaVersion": 1,
                             "map": {"bounds": None, "unavailableFields": ["bounds"]},
                             "visibilityPolicy": "owned-or-currently-visible"})
            if scenario == "menu":
                data["available"] = False
                if "state" in data:
                    data["state"]["available"] = False
            if scenario == "missing-generation":
                data.pop("battleGeneration", None)
                if "state" in data:
                    data["state"].pop("battleGeneration", None)
            result = payload(data)
        elif name in {"dow4_issue_order", "dow4_set_paused", "dow4_perform_action"}:
            if scenario == "action-timeout":
                continue
            result = payload({"result": {"queued": True, "battleGeneration": 7, "issuedAtTick": 21},
                              "state": {"battleGeneration": 7, "tick": 22}})
        else:
            result = payload({"battleGeneration": 7, "tick": 10, "fixture": True})
        if scenario == "tool-error":
            result = payload({"error": {"code": "GAME_PAUSED", "message": "fixture paused"}}, True)
        if scenario == "stderr":
            sys.stderr.write("private stderr is not protocol data\n" * 10000)
            sys.stderr.flush()
    else:
        result = {}
    send({"jsonrpc": "2.0", "id": 999 if scenario == "wrong-id" and method != "initialize" else request_id, "result": result})
