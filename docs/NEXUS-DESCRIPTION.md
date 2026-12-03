# Nexus page draft

Maintainer note: Fill the release information and verified capabilities below before pasting the public description. This file is a draft, not a published mod page.

**Suggested title:** Dawn of War IV MCP Bridge

**Suggested summary:** Connect an MCP-compatible assistant to supported Dawn of War IV game-state and control tools through a local BepInEx bridge.

**Tags:** AI-Generated Content; AI Media if this AI-written description is used. Choose the closest relevant utility tag available in the form.

**Requirement:** [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), version specified in the release notes. This dependency is installed separately.

---

## What this does

Dawn of War IV MCP Bridge connects the game to an MCP-compatible client. A plugin runs inside the game, and a local server exposes the supported game operations as tools the client can call.

The available operations depend on the game build and current session. The capabilities tool reports which operations are available; unsupported operations return an error.

This is an integration for game observation and control. It does not include an AI model, a trained strategy, or a ready-made autonomous campaign player. You choose the MCP client and model.

## Release information

- Version: **[insert tested release version]**
- Tested game build: **[insert exact tested build]**
- Tested loader: **[insert exact tested loader version]**
- Source and issue tracker: **[insert verified public GitHub URL]**
- Verified capabilities: **[list only live-tested operations]**
- Known limitations: **[list unsupported and untested operations]**

Use the documented tools in offline single-player matches. Multiplayer compatibility is not claimed.

## Installation

1. Close the game.
2. Install the required BepInEx Pack from its own page. Launch the game once to finish its setup, then close it.
3. Extract this mod's plugin package into the inner `DawnOfWar4` folder. The DLL should be at `BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll`.
4. Install/configure the included MCP server as described in the release README. It runs with Node.js and uses stdio to connect to your client.
5. Start the game, connect the server, and call `dow4_status` and `dow4_get_capabilities` before using other tools.

The MCP server and game must run under the same Windows account. No session token needs to be copied into your client configuration.

## Local connection and privacy

The bridge uses a local authenticated named pipe. It does not expose a public game-control web server. Your MCP client decides what game information it sends to a model; a hosted model may receive tool results through that client.

Do not share `%LOCALAPPDATA%\DoW4Mcp\bridge.json`: it contains the current local session token. Redact private paths and tokens from logs before reporting a problem.

## Removal

Close the game and stop the MCP server. Remove `BepInEx\plugins\DawnOfWarIV.McpBridge`, then remove its server entry from your MCP client. Other BepInEx mods can remain installed.

## AI disclosure

OpenAI Codex generated the majority of this project's initial source code and this page draft. The development process includes source review, automated checks, and the live test results described for each release. AI generation is not a claim of reliability; refer to those results and the known limitations.

## Credits and permissions

Original project code is provided under the MIT license. See the source repository for the full license and dependency information.

- [BepInEx](https://github.com/BepInEx/BepInEx) and [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop) provide the plugin/runtime infrastructure.
- The [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2) is a separate required download; its files are not redistributed in this mod.
- [Model Context Protocol](https://modelcontextprotocol.io/) provides the client/server tool protocol.

This is unofficial community tooling and is not affiliated with the game's creators or publishers. No game binaries, metadata, generated game interop assemblies, or other authors' mod packages are included.
