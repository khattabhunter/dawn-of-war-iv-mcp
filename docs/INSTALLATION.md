# Installation and removal

Use the release's compatibility notes to check the tested game build and supported capabilities. A server connection by itself does not establish that every gameplay tool works on the installed build.

## Requirements

- A Windows installation of Warhammer 40,000: Dawn of War IV matching a supported release.
- The [Dawn of War IV BepInEx Pack](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), version 2 or the specific version listed in the release notes. Install this dependency from its author; it is not bundled here.
- Node.js 20.19 or newer, as specified in the server's `package.json`. Prefer a currently supported Node.js release.
- An MCP client that can start a local stdio server.

Use an offline single-player match for the documented validation procedure. Multiplayer support is not claimed.

## Install the game plugin

1. Close the game.
2. Follow the BepInEx Pack's installation instructions. Its files belong beside `DawnOfWar4.exe` in the inner `DawnOfWar4` folder, rather than beside the outer `Addressables` folder.
3. Start the game once and allow the loader to generate its interop files. Close the game after startup completes.
4. Extract this project's plugin package so the DLL is at `BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll`. Keep the release's directory structure intact.
5. Start the game. Check `BepInEx\LogOutput.log` for this plugin's startup status and consult `dow4_status` after configuring the server.

Do not replace `GameAssembly.dll`, `UnityPlayer.dll`, or the game's metadata. Do not copy generated interop files from another player's computer.

## Configure the MCP server

Keep the server files together in a permanent directory. The release places its standalone server under `tools\dow4-mcp`. If building from source, run `npm ci --ignore-scripts` and `npm run build` in `server`; the compiled entrypoint is `server\dist\index.js`.

In your MCP client's local stdio server settings:

1. Set the command to the installed Node.js executable.
2. Set its argument to the absolute path of the server entrypoint supplied by the release.
3. Use the same Windows account that runs the game.
4. Restart or reconnect the MCP server through the client.

The release README gives the exact packaged entrypoint and a copyable configuration. Paths in that configuration are examples to replace with your own installation paths.

No token needs to be copied into the MCP configuration. The plugin creates the local discovery document and the server reads it. Never upload that document to an issue or paste its token into chat.

### Connection troubleshooting

Run the game and MCP client under the same Windows account. Prefer launching the game normally, without administrator privileges. If a pipe connection reports `EPERM`, `ACCESS_DENIED`, or the server's access-denied diagnostic, close the game and relaunch it normally before reconnecting. An elevated game may require a matching elevated client if elevation is necessary. The bridge and installer do not elevate either process automatically. A live test encountered this mismatch; normal game launch allowed the local connection.

## First connection

1. Start an offline match.
2. Call `dow4_status`, followed by `dow4_get_capabilities`.
3. Call `dow4_get_state` only when its capability is available. Compare the returned values with the game.
4. Validate one supported action at a time using [SMOKE-TEST.md](SMOKE-TEST.md).

Orders require an unpaused match. Read state and choose valid local entities first; resume a pause owned by the bridge, then send the order. A player-created pause must be resumed using the game. `GAME_PAUSED` means the bridge rejected the order before changing selection, because the native game handler would discard it while paused.

An unsupported operation should return an explanatory error. Do not treat a tool merely appearing in the client as evidence of game support.

## Update

Close the game and stop the MCP server. Replace only this project's plugin and server directories with the new release. Read the new compatibility notes before re-enabling game control. Leave the loader and other mods in place unless their own update instructions require a change.

## Remove or roll back

1. Close the game and stop the MCP server in the client.
2. Remove `BepInEx\plugins\DawnOfWarIV.McpBridge`.
3. Remove the MCP server entry from the client. Remove its standalone server files if no longer needed.
4. If no instance is running, the stale `%LOCALAPPDATA%\DoW4Mcp\bridge.json` discovery file may be removed.
5. Launch the game normally. Other BepInEx mods remain installed.

To roll back, reinstall a previously tested release of this project's plugin and matching server. Do not mix plugin and server protocol versions. Removing the entire BepInEx loader affects all BepInEx mods and is a separate operation described by its author.
