# Research recorder

Record bounded, timestamped game observations or run a finite list of explicit MCP tool calls. This optional Python 3.10+ tool has no Python package dependencies. It launches the existing Node MCP server; it does not attach to game memory or load model weights.

Start an offline battle with the bridge installed. Use the same Windows account for the game and this client. Close other MCP clients connected to the bridge before starting a recording.

From the extracted release root, in PowerShell:

```powershell
python -m research.dow4_research record --server .\tools\dow4-mcp\dow4-mcp.cjs --output .\observations.jsonl --duration 30 --max-steps 40 --interval 0.5
```

From a source checkout, use `--server .\server\dist\index.js` after building the Node server. `python --version` must report 3.10 or newer; on Windows, `py -3.12` can replace `python` if that interpreter is installed. Node 20.19+ is still required for the MCP server. Python is optional for normal MCP gameplay use.

The output must be a new file in an existing directory. Existing trajectories are never overwritten. The default size ceiling is 256 MiB. Runtime status goes to stderr; stdout stays empty. Press Ctrl+C to stop. Cancellation cannot undo commands already dispatched to the game.

For a fresh owned entity ID, add `--action-entity ID` to collect its current available/blocked native actions, or `--inspect-entity ID` for details. Replace `ID` with an integer from a recent observation. These optional calls must be advertised by the bridge. All observations request `owner: visible`; hidden entities remain unavailable. Limits and missing fields are preserved.

Run an explicitly chosen script:

```powershell
python -m research.dow4_research script --server .\tools\dow4-mcp\dow4-mcp.cjs --actions .\research\examples\read-state.jsonl --output .\script-observations.jsonl --duration 30 --max-steps 10
```

Each nonblank line is exactly `{"tool":"discovered_tool_name","arguments":{...}}`. The supplied `read-state.jsonl` example only reads state. The separate `pause-resume.jsonl` example **changes the game pause state and leaves it unpaused if both calls finish**; it does not restore the previous state. Choose it only when those are the actions you intend.

All script tool names are checked before executing script actions. The recorder takes an observation before the script and after each call. It adds `expectedBattleGeneration` when the discovered schema supports it and rejects a conflicting scripted generation. It stops on errors, generation changes, timeout, cancellation, or configured limits. It never retries commands or invents support for reset/stepping. Native action handles expire; copying a handle into a later run does not make it valid or replayable.

See [research behavior, dataset format and model integration](../docs/RESEARCH.md). In a source checkout, run isolated tests with:

```powershell
python -m unittest discover -s research/tests -p "test_*.py" -v
```

The real Node SDK interoperability test runs when `server/dist/server.js` and its installed dependencies exist. Otherwise that one test is explicitly skipped. Test fixtures never access the game. Test files are not included in the user ZIP.
