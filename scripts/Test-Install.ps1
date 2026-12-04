#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts\installer-tests-' + [Guid]::NewGuid().ToString('N')) }
$testRoot = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($testRoot)
$release = Join-Path $testRoot 'release'
$game = Join-Path $testRoot 'fake-game'
$utf8 = New-Object Text.UTF8Encoding($false)
$passed = New-Object 'System.Collections.Generic.List[string]'

function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw "TEST FAILED: $Message" } }
function Write-Text([string]$Path, [string]$Text) { [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)); [IO.File]::WriteAllText($Path, $Text, $utf8) }
function Expect-Error([scriptblock]$Action, [string]$Pattern) {
    $caught = $false
    try { & $Action | Out-Null }
    catch { if ($_.Exception.Message -notlike $Pattern) { throw }; $caught = $true }
    Assert $caught ('Expected rejection matching ' + $Pattern)
}

# A scoped test double prevents a running real game from affecting fake-folder
# tests. No real process is stopped, launched, or interacted with.
$processState = [pscustomobject]@{ Running = $false }
$processStub = {
    [CmdletBinding()]
    param([string]$Name)
    if ($processState.Running) { [pscustomobject]@{ ProcessName = 'DawnOfWar4' } }
}.GetNewClosure()
Set-Item -Path Function:Get-Process -Value $processStub

# Compile harmless empty assemblies with the loader names/version. They are
# metadata fixtures only: neither these nor any fake game file is executed.
$stub = Join-Path $testRoot 'stub-source'
Write-Text (Join-Path $stub 'Stub.csproj') '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyVersion>6.0.0.0</AssemblyVersion></PropertyGroup></Project>'
Write-Text (Join-Path $stub 'Marker.cs') 'public sealed class EmptyInstallerTestFixture { }'
foreach ($name in @('BepInEx.Core', 'BepInEx.Unity.IL2CPP')) {
    & dotnet build (Join-Path $stub 'Stub.csproj') --configuration Release --output (Join-Path $stub $name) ('-p:AssemblyName=' + $name) --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Unable to build metadata-only installer fixtures.' }
}
function New-FakeGame([string]$Directory) {
    foreach ($relative in @('DawnOfWar4.exe', 'GameAssembly.dll', 'winhttp.dll', 'BepInEx\core\Il2CppInterop.Runtime.dll', 'BepInEx\core\LibCpp2IL.dll', 'BepInEx\interop\DummyGenerated.dll')) { Write-Text (Join-Path $Directory $relative) 'DUMMY TEST FILE - NOT EXECUTABLE' }
    foreach ($name in @('BepInEx.Core', 'BepInEx.Unity.IL2CPP')) { Copy-Item -LiteralPath (Join-Path $stub ($name + '\' + $name + '.dll')) -Destination (Join-Path $Directory ('BepInEx\core\' + $name + '.dll')) }
    Write-Text (Join-Path $Directory 'BepInEx\config\BepInEx.cfg') "[Logging]`nUnityLogListening = false`n"
}
New-FakeGame $game
foreach ($relative in @('BepInEx/plugins/DawnOfWarIV.McpBridge/DawnOfWarIV.McpBridge.dll', 'tools/dow4-mcp/dow4-mcp.cjs', 'tools/dow4-mcp/THIRD_PARTY_NOTICES.txt', 'tools/dow4-mcp/bundle-manifest.json', 'tools/dow4-mcp/SERVER-README.md', 'README.md', 'LICENSE', 'docs/INSTALLATION.md')) { Write-Text (Join-Path $release $relative) ('DUMMY RELEASE FIXTURE: ' + $relative) }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.ps1') -Destination (Join-Path $release 'Install.ps1')
$entries = @()
foreach ($file in Get-ChildItem -LiteralPath $release -File -Recurse | Sort-Object FullName) {
    $entries += [ordered]@{ path = $file.FullName.Substring($release.Length).TrimStart('\', '/').Replace('\', '/'); bytes = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$manifestPath = Join-Path $release 'release-manifest.json'
$manifestText = [ordered]@{ schemaVersion = 1; version = '0.2.0-alpha.1'; files = $entries } | ConvertTo-Json -Depth 5
Write-Text $manifestPath $manifestText
$installer = Join-Path $release 'Install.ps1'
$ownedPlugin = Join-Path $game 'BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll'
$originalGameHash = (Get-FileHash -LiteralPath (Join-Path $game 'GameAssembly.dll')).Hash

$plan = & $installer -GameDirectory $game -WhatIf
Assert ($plan.Status -eq 'Planned') 'WhatIf should describe planned installation.'
Assert (-not (Test-Path -LiteralPath $ownedPlugin)) 'WhatIf must not create plugin files.'
$passed.Add('WhatIf creates no game/plugin/tool files')

$installed = & $installer -GameDirectory $game
Assert ($installed.Status -eq 'Installed') 'Install should succeed in the compatible fake directory.'
Assert (Test-Path -LiteralPath $ownedPlugin -PathType Leaf) 'Owned plugin should be installed.'
Assert ((Get-FileHash -LiteralPath (Join-Path $game 'GameAssembly.dll')).Hash -eq $originalGameHash) 'Game DLL must remain untouched.'
$config = Get-Content -LiteralPath (Join-Path $game 'tools\dow4-mcp\mcp-config.example.json') -Raw | ConvertFrom-Json
Assert ($config.mcpServers.'dawn-of-war-iv'.args[0] -eq (Join-Path $game 'tools\dow4-mcp\dow4-mcp.cjs')) 'MCP example must point to the actual installed script.'
Assert ((Get-Content -LiteralPath (Join-Path $game 'tools\dow4-mcp\codex-mcp.example.toml') -Raw) -match '\[mcp_servers.dawn_of_war_iv\]') 'Codex example must be generated.'
$passed.Add('Install copies whitelist and generates actual-path JSON/TOML examples')

Write-Text $ownedPlugin 'PREVIOUS OWNED VERSION'
Write-Text (Join-Path $game 'BepInEx\plugins\unrelated-mod.txt') 'KEEP UNRELATED FILE'
$reinstalled = & $installer -GameDirectory $game
Assert ($null -ne $reinstalled.BackupDirectory) 'Reinstall should report backup directory.'
$savedPlugin = Join-Path $reinstalled.BackupDirectory 'BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll'
Assert ((Get-Content -LiteralPath $savedPlugin -Raw) -eq 'PREVIOUS OWNED VERSION') 'Backup must preserve prior owned plugin.'
Assert ((Get-Content -LiteralPath (Join-Path $game 'BepInEx\plugins\unrelated-mod.txt') -Raw) -eq 'KEEP UNRELATED FILE') 'Unrelated files must remain untouched.'
$passed.Add('Reinstall backs up overwritten owned files and preserves unrelated files')

$processState.Running = $true
Expect-Error { & $installer -GameDirectory $game } '*DawnOfWar4 is running*'
$processState.Running = $false
$passed.Add('Running game is rejected without stopping it')

$payload = Join-Path $release 'BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll'
$originalPayload = [IO.File]::ReadAllBytes($payload)
Write-Text $payload 'TAMPERED'
Expect-Error { & $installer -GameDirectory $game } '*integrity check failed*'
[IO.File]::WriteAllBytes($payload, $originalPayload)
$passed.Add('Tampered payload is rejected before writes')

$badManifest = [ordered]@{ schemaVersion = 1; version = '0.2.0-alpha.1'; files = @([ordered]@{path='../escape';bytes=1;sha256=('0' * 64)}) }
Write-Text $manifestPath ($badManifest | ConvertTo-Json -Depth 5)
Expect-Error { & $installer -GameDirectory $game } '*Unsafe relative path*'
Write-Text $manifestPath $manifestText
$passed.Add('Manifest path traversal is rejected')

$badConfig = Join-Path $game 'BepInEx\config\BepInEx.cfg'
Write-Text $badConfig "[Logging]`nUnityLogListening = true`n"
Expect-Error { & $installer -GameDirectory $game } '*UnityLogListening = false*'
Write-Text $badConfig "[Logging]`nUnityLogListening = false`n"
$passed.Add('Incompatible loader configuration is rejected')

$report = [ordered]@{ scope='Isolated dummy game/release files and metadata-only stub assemblies; no real game modified'; passed=$passed.Count; tests=@($passed) }
Write-Text (Join-Path $testRoot 'installer-test-results.json') ($report | ConvertTo-Json -Depth 4)
$report | ConvertTo-Json -Depth 4
Write-Host "Installer fixtures retained at $testRoot"
