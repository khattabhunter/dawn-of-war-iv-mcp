# Local access and data handling

The MCP server is intended for a trusted client on the same Windows computer and under the same user account as the game. Its named pipe and per-session token form the local access boundary. This does not isolate the game from other software already running with the same user's privileges.

## Supported boundary

- The public tools expose a bounded, game-specific interface.
- The server uses stdio for MCP and a local named pipe for the game bridge.
- The bridge accepts only explicitly implemented methods and validated arguments.
- Game mutations must run through supported game bindings on the game thread.
- Control requires the recognized game fingerprint and an active, unpaused offline battle; unknown builds do not gain control from successful read bindings.
- Entity details are limited to owned or currently visible entities; discovery of action options is restricted to owned entities.
- An unavailable capability must return an error rather than a simulated result.
- Session tokens must not appear in logs, tool results, or release artifacts.
- Tool inputs do not accept arbitrary shell commands, native memory addresses, or arbitrary method names to invoke.

Review the release tests before relying on these properties in a new build. They are engineering boundaries, not a guarantee that software has no vulnerabilities.

## Native actions and research data

An action handle is an opaque, short-lived reference to a discovered game option. It is not the named-pipe authentication token. Handles are bound to an entity and match/player identity, expire after 30 seconds, are single-use, and are revalidated before dispatch. Do not replace these handles with guessed native IDs or redact every 32-hex value as a credential: doing so can make a recorded action impossible to interpret. The actual discovery-file session token remains private and must never be included in a trajectory.

Native production, research, upgrade, construction and ability requests can spend resources or change combat state. The model/controller should inspect the option's availability, blocked reasons and targeting contract. A timeout is not proof that a command had no effect; the client must not retry automatically. Cancellation cannot roll back an action already dispatched, and deferred operations may have changed selection before cancellation.

The optional research harness launches the explicitly configured Node executable/entrypoint without a shell. Use a trusted entrypoint: choosing a program to launch is a local configuration decision, not a model-exposed shell tool. Read-only mode uses a fixed read-tool allowlist. Script mode runs explicitly supplied JSONL calls and adds supported battle-generation guards. It has bounded steps, duration, requests, frames and output size, stops on protocol errors or generation changes, and has no upload or automatic retry function.

Trajectories contain raw returned game observations, optional action lists, and scripted arguments/results. They do not automatically include the local discovery document, authentication token, launch environment or server stderr. Review files before sharing because game identifiers and other returned game data remain present. The repository/package excludes collected trajectories; only original harness source and examples are shipped. Treat game/model/tool text as data rather than trusted instructions for the host application.

## Model providers

The plugin/server pair does not supply a model. Your MCP client decides what game data to send to its model. With a hosted model, tool results may be transmitted to that provider by the client. A local model can keep that part of the workflow local, subject to the client's own configuration.

## Reporting problems

For ordinary bugs, report the game build, plugin/server version, tool name, and a short redacted error. For a research issue, include the harness stop reason and relevant request/result sequence numbers. Exclude the discovery document, tokens, game binaries, save files, and personal absolute paths. Do not imply that a partial scan or passing fixture suite proves the package has no vulnerabilities.

For a suspected security issue, use the repository's private vulnerability-reporting option if it is enabled. Do not post working exploits, credentials, or session tokens in a public issue. If that option is unavailable, open a minimal issue requesting a private contact channel without publishing the sensitive details.
