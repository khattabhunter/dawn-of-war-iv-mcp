# Local access and data handling

The MCP server is intended for a trusted client on the same Windows computer and under the same user account as the game. Its named pipe and per-session token form the local access boundary. This does not isolate the game from other software already running with the same user's privileges.

## Supported boundary

- The public tools expose a bounded, game-specific interface.
- The server uses stdio for MCP and a local named pipe for the game bridge.
- The bridge accepts only explicitly implemented methods and validated arguments.
- Game mutations must run through supported game bindings on the game thread.
- An unavailable capability must return an error rather than a simulated result.
- Session tokens must not appear in logs, tool results, or release artifacts.
- Tool inputs do not accept arbitrary shell commands, native memory addresses, or arbitrary method names to invoke.

Review the release tests before relying on these properties in a new build. They are engineering boundaries, not a guarantee that software has no vulnerabilities.

## Model providers

The plugin/server pair does not supply a model. Your MCP client decides what game data to send to its model. With a hosted model, tool results may be transmitted to that provider by the client. A local model can keep that part of the workflow local, subject to the client's own configuration.

## Reporting problems

For ordinary bugs, report the game build, plugin/server version, tool name, and a short redacted error. Exclude the discovery document, tokens, game binaries, save files, and personal absolute paths.

For a suspected security issue, use the repository's private vulnerability-reporting option if it is enabled. Do not post working exploits, credentials, or session tokens in a public issue. If that option is unavailable, open a minimal issue requesting a private contact channel without publishing the sensitive details.
