"""Small sequential MCP stdio client, restricted to the 2025-11-25 protocol.

This is not a general SDK: no HTTP, sampling, roots, elicitation or tasks.
Only the child process's JSON-RPC stdout is parsed; stderr is drained/discarded.
"""

from __future__ import annotations

import json
import math
import queue
import subprocess
import threading
import time
from typing import Any, Sequence

PROTOCOL_VERSION = "2025-11-25"
MAX_MESSAGE_BYTES = 16 * 1024 * 1024  # MCP contains both text and structured data.
MAX_REQUEST_BYTES = 64 * 1024


class McpError(Exception):
    def __init__(self, code: str, message: str, *, response: Any = None):
        super().__init__(message)
        self.code = code
        self.response = response


def strict_json(text: str | bytes) -> Any:
    def reject_constant(_: str) -> None:
        raise ValueError("Non-finite JSON number")

    def pairs(items: list[tuple[str, Any]]) -> dict[str, Any]:
        result: dict[str, Any] = {}
        for key, value in items:
            if key in result:
                raise ValueError("Duplicate JSON key")
            result[key] = value
        return result

    def finite_float(text: str) -> float:
        value = float(text)
        if not math.isfinite(value):
            raise ValueError("Non-finite JSON number")
        return value

    return json.loads(text, parse_constant=reject_constant, parse_float=finite_float, object_pairs_hook=pairs)


def tool_data(response: dict[str, Any]) -> dict[str, Any]:
    """Extract the bridge payload without inventing fields or hiding errors."""
    if "isError" in response and type(response["isError"]) is not bool:
        raise McpError("BAD_TOOL_RESULT", "Invalid MCP isError flag.", response=response)
    if response.get("isError") is True:
        raise McpError("TOOL_ERROR", "The MCP tool returned an error; no retry was made.", response=response)
    value = response.get("structuredContent")
    if value is None:
        content = response.get("content")
        if isinstance(content, list) and len(content) == 1 and isinstance(content[0], dict) and content[0].get("type") == "text":
            try:
                value = strict_json(content[0]["text"])
            except (KeyError, ValueError, TypeError, RecursionError):
                pass
    if not isinstance(value, dict):
        raise McpError("BAD_TOOL_RESULT", "The bridge tool did not return a JSON object.", response=response)
    return value


class McpClient:
    """One request at a time. Any timeout/cancellation makes the session unusable.

    Cancellation is best effort: it cannot roll back an already dispatched game
    action. Call close() on every exit, preferably via a context manager.
    """

    def __init__(self, command: Sequence[str], *, timeout: float = 20.0,
                 max_message_bytes: int = MAX_MESSAGE_BYTES):
        if not command or not all(isinstance(item, str) and item for item in command):
            raise ValueError("command must contain nonempty strings")
        if not math.isfinite(timeout) or timeout <= 0:
            raise ValueError("timeout must be positive and finite")
        if type(max_message_bytes) is not int or not 128 <= max_message_bytes <= 64 * 1024 * 1024:
            raise ValueError("max_message_bytes must be an integer between 128 and 64 MiB")
        self.timeout = timeout
        self.max_message_bytes = max_message_bytes
        self.process = subprocess.Popen(list(command), stdin=subprocess.PIPE,
                                        stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                        bufsize=0, shell=False)
        self._incoming: queue.Queue[Any] = queue.Queue(maxsize=64)
        self._outgoing: queue.Queue[bytes | None] = queue.Queue(maxsize=4)
        self._fatal: McpError | None = None
        self._lock = threading.Lock()
        self._next_id = 0
        self._closed = False
        self._broken = False
        self.initialized = False
        self.tools_changed = False
        self.server_info: dict[str, Any] = {}
        self._threads = [threading.Thread(target=fn, daemon=True) for fn in
                         (self._read_stdout, self._write_stdin, self._drain_stderr)]
        for thread in self._threads:
            thread.start()

    def _read_stdout(self) -> None:
        assert self.process.stdout is not None
        # BufferedReader bounds each readline; FileIO.readline reads one byte at
        # a time, which is prohibitively slow for detailed entity observations.
        import io
        reader = io.BufferedReader(self.process.stdout)
        try:
            while True:
                line = reader.readline(self.max_message_bytes + 1)
                if not line:
                    raise McpError("SERVER_EXITED", "The MCP subprocess closed stdout.")
                if len(line) > self.max_message_bytes or not line.endswith(b"\n"):
                    raise McpError("BAD_FRAME", "MCP stdout exceeded its limit or contained an incomplete frame.")
                try:
                    message = strict_json(line.decode("utf-8"))
                except (UnicodeError, ValueError, TypeError, RecursionError) as exc:
                    raise McpError("BAD_FRAME", "MCP stdout contained invalid JSON or non-protocol output.") from exc
                if not isinstance(message, dict) or message.get("jsonrpc") != "2.0":
                    raise McpError("BAD_FRAME", "MCP stdout contained an invalid JSON-RPC envelope.")
                try:
                    self._incoming.put_nowait(message)
                except queue.Full as exc:
                    raise McpError("MESSAGE_FLOOD", "MCP output exceeded the bounded message queue.") from exc
        except McpError as exc:
            self._fatal = exc
        except (OSError, ValueError):
            self._fatal = McpError("SERVER_EXITED", "The MCP output stream closed.")
        finally:
            reader.close()

    def _write_stdin(self) -> None:
        assert self.process.stdin is not None
        try:
            while True:
                payload = self._outgoing.get()
                if payload is None:
                    return
                remaining = memoryview(payload)
                while remaining:
                    written = self.process.stdin.write(remaining)
                    if not written:
                        raise OSError("Closed pipe")
                    remaining = remaining[written:]
        except (OSError, ValueError):
            self._fatal = McpError("SERVER_EXITED", "The MCP input stream closed.")

    def _drain_stderr(self) -> None:
        assert self.process.stderr is not None
        try:
            while self.process.stderr.read(4096):
                pass  # Neither arbitrary server logs nor local paths enter the dataset.
        except (OSError, ValueError):
            pass

    def _send(self, message: dict[str, Any]) -> None:
        if self._fatal is not None:
            raise self._fatal
        try:
            payload = (json.dumps(message, separators=(",", ":"), ensure_ascii=False, allow_nan=False) + "\n").encode("utf-8")
        except (ValueError, TypeError, RecursionError) as exc:
            raise McpError("BAD_REQUEST", "The request is not finite JSON.") from exc
        if len(payload) > MAX_REQUEST_BYTES:
            raise McpError("REQUEST_TOO_LARGE", "The request exceeds the client byte limit.")
        try:
            self._outgoing.put_nowait(payload)
        except queue.Full as exc:
            raise McpError("MESSAGE_FLOOD", "The bounded MCP input queue is full.") from exc

    def request(self, method: str, params: dict[str, Any] | None = None, *,
                timeout: float | None = None, cancel: threading.Event | None = None) -> dict[str, Any]:
        duration = self.timeout if timeout is None else min(timeout, self.timeout)
        if not math.isfinite(duration) or duration <= 0:
            raise McpError("TIMEOUT", "No time remains for this request.")
        if not self._lock.acquire(blocking=False):
            raise McpError("CONCURRENT_REQUEST", "The research client permits one request at a time.")
        sent = False
        request_id = None
        try:
            if self._closed or self._broken:
                raise McpError("SESSION_CLOSED", "This MCP session cannot be reused.")
            if self._fatal is not None:
                raise self._fatal
            if cancel is not None and cancel.is_set():
                raise McpError("CANCELLED", "Cancelled before dispatch.")
            if method != "initialize" and not self.initialized:
                raise McpError("NOT_INITIALIZED", "Initialize the MCP session first.")
            self._next_id += 1
            request_id = self._next_id
            end = time.monotonic() + duration
            self._send({"jsonrpc": "2.0", "id": request_id, "method": method, "params": params or {}})
            sent = True
            while True:
                if self._fatal is not None and self._fatal.code != "SERVER_EXITED":
                    raise self._fatal
                if cancel is not None and cancel.is_set():
                    raise McpError("CANCELLED", "Cancelled while awaiting a reply; an action may already have occurred.")
                remaining = end - time.monotonic()
                if remaining <= 0:
                    raise McpError("TIMEOUT", "MCP request timed out; an action may already have occurred. No retry was made.")
                try:
                    message = self._incoming.get(timeout=min(0.05, remaining))
                except queue.Empty:
                    if self._fatal is not None:
                        raise self._fatal
                    continue
                if "method" in message:
                    if not isinstance(message["method"], str) or "result" in message or "error" in message:
                        raise McpError("BAD_FRAME", "Invalid MCP request or notification.")
                    if "id" in message:
                        response = {"result": {}} if message["method"] == "ping" else {
                            "error": {"code": -32601, "message": "Client capability not supported"}}
                        self._send({"jsonrpc": "2.0", "id": message["id"], **response})
                    elif message["method"] == "notifications/tools/list_changed":
                        self.tools_changed = True
                    continue
                if type(message.get("id")) is not int or message["id"] != request_id:
                    raise McpError("BAD_FRAME", "Unexpected MCP response ID.")
                if ("result" in message) == ("error" in message):
                    raise McpError("BAD_FRAME", "MCP response must contain exactly one result or error.")
                if "error" in message:
                    raise McpError("RPC_ERROR", "The MCP request returned a JSON-RPC error.", response=message["error"])
                if not isinstance(message["result"], dict):
                    raise McpError("BAD_FRAME", "Expected an MCP object result.")
                return message["result"]
        except (McpError, KeyboardInterrupt) as exc:
            code = exc.code if isinstance(exc, McpError) else "CANCELLED"
            if code in {"TIMEOUT", "CANCELLED"} and sent and method != "initialize":
                try:
                    self._send({"jsonrpc": "2.0", "method": "notifications/cancelled",
                                "params": {"requestId": request_id, "reason": code}})
                except McpError:
                    pass
            if code != "RPC_ERROR":
                self._broken = True
            raise
        finally:
            self._lock.release()

    def initialize(self, **kwargs: Any) -> dict[str, Any]:
        if self.initialized:
            raise McpError("ALREADY_INITIALIZED", "This session is already initialized.")
        result = self.request("initialize", {"protocolVersion": PROTOCOL_VERSION, "capabilities": {},
                              "clientInfo": {"name": "dow4-research", "version": "1.0.0"}}, **kwargs)
        if result.get("protocolVersion") != PROTOCOL_VERSION:
            self._broken = True
            raise McpError("PROTOCOL_VERSION", "The server selected an unsupported MCP protocol version.")
        if not isinstance(result.get("serverInfo"), dict) or not isinstance(result.get("capabilities"), dict):
            self._broken = True
            raise McpError("BAD_HANDSHAKE", "Missing MCP server information or capabilities.")
        self.server_info = result["serverInfo"]
        self._send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        self.initialized = True
        return result

    def list_tools(self, **kwargs: Any) -> dict[str, dict[str, Any]]:
        tools: dict[str, dict[str, Any]] = {}
        cursor = None
        seen: set[str] = set()
        deadline = time.monotonic() + min(kwargs.pop("timeout", self.timeout), self.timeout)
        for _ in range(16):
            page = self.request("tools/list", {} if cursor is None else {"cursor": cursor},
                                timeout=deadline - time.monotonic(), **kwargs)
            if not isinstance(page.get("tools"), list):
                raise McpError("BAD_TOOLS", "The server returned an invalid tool list.")
            for tool in page["tools"]:
                if not isinstance(tool, dict) or not isinstance(tool.get("name"), str) or not isinstance(tool.get("inputSchema"), dict):
                    raise McpError("BAD_TOOLS", "The server returned an invalid tool schema.")
                if tool["name"] in tools or len(tools) >= 256:
                    raise McpError("BAD_TOOLS", "The tool list is repeated or too large.")
                tools[tool["name"]] = tool
            cursor = page.get("nextCursor")
            if cursor is None:
                self.tools_changed = False
                return tools
            if not isinstance(cursor, str) or not cursor or cursor in seen:
                raise McpError("BAD_TOOLS", "The server repeated an invalid pagination cursor.")
            seen.add(cursor)
        raise McpError("BAD_TOOLS", "The tool list exceeded the page limit.")

    def call_tool(self, name: str, arguments: dict[str, Any], **kwargs: Any) -> dict[str, Any]:
        return self.request("tools/call", {"name": name, "arguments": arguments}, **kwargs)

    def close(self) -> None:
        if self._closed:
            return
        self._closed = True
        # Let a queued cancellation reach the server before ending the process.
        # This is not a guarantee of cancellation or a game-state rollback.
        if self._broken and self.process.poll() is None:
            time.sleep(0.1)
        if self.process.stdin is not None:
            self.process.stdin.close()
        try:
            self.process.wait(timeout=0.3)
        except subprocess.TimeoutExpired:
            self.process.terminate()
            try:
                self.process.wait(timeout=0.5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait(timeout=1)
        try:
            self._outgoing.put_nowait(None)
        except queue.Full:
            pass
        for thread in self._threads:
            thread.join(timeout=0.2)
        if self.process.stderr is not None:
            self.process.stderr.close()

    def __enter__(self) -> "McpClient":
        return self

    def __exit__(self, *_: Any) -> None:
        self.close()
