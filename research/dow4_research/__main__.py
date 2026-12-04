"""Run from the repository root: python -m research.dow4_research --help."""

from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

from .mcp_client import McpClient, McpError
from .recorder import Recorder, TraceWriter, load_script


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Bounded Dawn of War IV MCP trajectory recorder (Python 3.10+; no dependencies).")
    parser.add_argument("mode", choices=("record", "script"))
    parser.add_argument("--server", required=True, type=Path, help="Path to the trusted dow4-mcp.cjs or server/dist/index.js")
    parser.add_argument("--node", default="node", help="Node executable, passed directly without a shell")
    parser.add_argument("--output", required=True, type=Path, help="New trajectory JSONL file; existing files are never overwritten")
    parser.add_argument("--actions", type=Path, help="Required in script mode: explicit {tool,arguments} JSONL")
    parser.add_argument("--duration", type=float, default=60, help="Total deadline including discovery, in seconds (0.1..3600)")
    parser.add_argument("--max-steps", type=int, default=100, help="Maximum observations or script calls (1..10000)")
    parser.add_argument("--interval", type=float, default=0.5, help="Wait after each cycle, seconds (0.05..60); no catch-up bursts")
    parser.add_argument("--timeout", type=float, default=20, help="Per-request timeout, capped by remaining duration (0.1..120)")
    parser.add_argument("--entity-limit", type=int, default=32, help="Maximum visible entities per observation (1..200)")
    parser.add_argument("--inspect-entity", type=int, action="append", default=[], help="Also inspect this fresh entity ID each cycle (at most 16)")
    parser.add_argument("--action-entity", type=int, action="append", default=[], help="Also collect action options for this owned entity ID each cycle (at most 16)")
    parser.add_argument("--max-output-mib", type=int, default=256, help="Trajectory size ceiling in MiB (1..2048)")
    args = parser.parse_args(argv)
    if (args.mode == "script") != (args.actions is not None):
        parser.error("--actions is required only in script mode")
    if not args.server.is_file():
        parser.error("--server must name an existing trusted Node MCP entrypoint")
    if not 0.1 <= args.timeout <= 120 or not 1 <= args.max_output_mib <= 2048:
        parser.error("--timeout or --max-output-mib is outside its allowed range")
    writer = None
    try:
        script, digest = load_script(args.actions, args.max_steps) if args.actions is not None else (None, None)
        writer = TraceWriter(args.output, max_bytes=args.max_output_mib * 1024 * 1024)
        with McpClient([args.node, str(args.server.resolve())], timeout=args.timeout) as client:
            recorder = Recorder(client, writer, duration=args.duration, max_steps=args.max_steps,
                                interval=args.interval, entity_limit=args.entity_limit,
                                inspect_entities=args.inspect_entity, action_entities=args.action_entity)
            result = recorder.run(script=script, script_sha256=digest)
        # stdout is intentionally empty. The dataset has its own explicit path.
        print(json.dumps(result, separators=(",", ":")), file=sys.stderr)
        return 0 if result["successfulRun"] else 1
    except (McpError, ValueError, OSError) as exc:
        code = exc.code if isinstance(exc, McpError) else type(exc).__name__
        print(f"{code}: {exc}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        print("CANCELLED: stopped without retrying or restoring game state.", file=sys.stderr)
        return 130
    finally:
        if writer is not None:
            writer.close()


if __name__ == "__main__":
    raise SystemExit(main())
