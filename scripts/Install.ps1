#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$GameDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ReleaseRoot = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\', '/')
$GameRoot = [IO.Path]::GetFullPath($GameDirectory).TrimEnd('\', '/')
$Version = '0.2.0-alpha.1'

function Get-SafeChild([string]$Root, [string]$Relative) {
    if ([IO.Path]::IsPathRooted($Relative) -or $Relative -match '(^|[\\/])\.\.([\\/]|$)' -or $Relative -match '[:\x00-\x1f]') { throw "Unsafe relative path: $Relative" }
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $full = [IO.Path]::GetFullPath((Join-Path $fullRoot $Relative))
    if (-not $full.StartsWith($fullRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw "Path escapes its intended directory: $Relative" }
    return $full
}

function Assert-NoLinks([string]$Root, [string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    while ($current.Length -ge $fullRoot.Length) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Use a physical folder, not a symbolic link or junction: $current" }
        }
        if ($current.Equals($fullRoot, [StringComparison]::OrdinalIgnoreCase)) { break }
        $parent = [IO.Path]::GetDirectoryName($current)
        if (-not $parent -or $parent -eq $current) { throw 'Could not validate destination ancestry.' }
        $current = $parent
    }
}

function Assert-RegularFile([string]$Root, [string]$Relative) {
    $full = Get-SafeChild $Root $Relative
    Assert-NoLinks $Root $full
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "Required file missing: $full" }
    return $full
}

function Read-IniValue([string]$Path, [string]$Section, [string]$Key) {
    $currentSection = ''
    $foundValue = $null
    foreach ($line in Get-Content -LiteralPath $Path) {
        if ($line -match '^\s*\[([^\]]+)\]\s*$') { $currentSection = $matches[1]; continue }
        if ($currentSection -ieq $Section -and $line -match '^\s*([^#;=][^=]*?)\s*=\s*(.*?)\s*$' -and $matches[1].Trim() -ieq $Key) { $foundValue = $matches[2].Trim() }
    }
    return $foundValue
}

if (-not (Test-Path -LiteralPath $GameRoot -PathType Container)) { throw 'GameDirectory must be the existing folder containing DawnOfWar4.exe and GameAssembly.dll.' }
Assert-NoLinks $GameRoot $GameRoot
[void](Assert-RegularFile $GameRoot 'DawnOfWar4.exe')
[void](Assert-RegularFile $GameRoot 'GameAssembly.dll')
if (@(Get-Process -Name DawnOfWar4 -ErrorAction SilentlyContinue).Count -gt 0) { throw 'DawnOfWar4 is running. Close the game normally before installing; this installer will not stop it.' }

# Confirm an initialized BepInEx 6 IL2CPP installation. The game-specific loader
# pack is a separate requirement and is never downloaded or bundled here.
foreach ($name in @('BepInEx.Core', 'BepInEx.Unity.IL2CPP')) {
    $file = Assert-RegularFile $GameRoot ('BepInEx\core\' + $name + '.dll')
    try { $assembly = [Reflection.AssemblyName]::GetAssemblyName($file) }
    catch { throw "The existing loader file is not a valid managed assembly: $file" }
    if ($assembly.Name -ne $name -or $assembly.Version.Major -ne 6) { throw 'This release requires the Dawn of War IV BepInEx 6 IL2CPP pack. Install the correct pack first.' }
}
[void](Assert-RegularFile $GameRoot 'winhttp.dll')
[void](Assert-RegularFile $GameRoot 'BepInEx\core\Il2CppInterop.Runtime.dll')
[void](Assert-RegularFile $GameRoot 'BepInEx\core\LibCpp2IL.dll')
$loaderConfig = Assert-RegularFile $GameRoot 'BepInEx\config\BepInEx.cfg'
if ((Read-IniValue $loaderConfig 'Logging' 'UnityLogListening') -ine 'false') { throw 'The game-specific loader requires [Logging] UnityLogListening = false. Restore the working pack configuration before installing.' }
$interop = Get-SafeChild $GameRoot 'BepInEx\interop'
Assert-NoLinks $GameRoot $interop
if (-not (Test-Path -LiteralPath $interop -PathType Container) -or @(Get-ChildItem -LiteralPath $interop -File -Filter '*.dll').Count -eq 0) { throw 'Complete one successful game launch with the BepInEx pack first, then close the game. Its BepInEx/interop directory must contain generated assemblies.' }

$node = Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1
$nodeVersionText = & $node.Source --version
if ($LASTEXITCODE -ne 0 -or $nodeVersionText -notmatch '^v(\d+)\.(\d+)\.(\d+)') { throw 'Could not determine the installed Node.js version. Node.js 20.19 or later is required.' }
$nodeVersion = [Version]::new([int]$matches[1], [int]$matches[2], [int]$matches[3])
if ($nodeVersion -lt [Version]'20.19.0') { throw 'Node.js 20.19 or later is required. Install it separately; this installer does not download software.' }

$manifestPath = Assert-RegularFile $ReleaseRoot 'release-manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1 -or $manifest.version -ne $Version) { throw 'This release manifest has an unsupported schema or version.' }
$verified = @{}
foreach ($entry in $manifest.files) {
    if (-not ($entry.path -is [string]) -or -not ($entry.sha256 -is [string]) -or $entry.sha256 -notmatch '^[0-9a-fA-F]{64}$') { throw 'The release manifest contains an invalid entry.' }
    if ($verified.ContainsKey($entry.path)) { throw 'The release manifest contains duplicate paths.' }
    $source = Assert-RegularFile $ReleaseRoot $entry.path
    if ((Get-Item -LiteralPath $source).Length -ne $entry.bytes -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ine $entry.sha256) { throw "Release integrity check failed: $($entry.path)" }
    $verified[$entry.path] = $source
}

$files = New-Object 'System.Collections.Generic.List[object]'
function Add-Payload([string]$SourceRelative, [string]$TargetRelative) {
    if (-not $verified.ContainsKey($SourceRelative)) { throw "Required payload is absent from the verified manifest: $SourceRelative" }
    $target = Get-SafeChild $GameRoot $TargetRelative
    Assert-NoLinks $GameRoot $target
    if (Test-Path -LiteralPath $target -PathType Container) { throw "A file destination is a directory: $target" }
    $files.Add([pscustomobject]@{ Source = $verified[$SourceRelative]; Relative = $TargetRelative; Target = $target })
}
Add-Payload 'BepInEx/plugins/DawnOfWarIV.McpBridge/DawnOfWarIV.McpBridge.dll' 'BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll'
foreach ($name in @('dow4-mcp.cjs', 'THIRD_PARTY_NOTICES.txt', 'bundle-manifest.json', 'SERVER-README.md')) { Add-Payload ('tools/dow4-mcp/' + $name) ('tools\dow4-mcp\' + $name) }
Add-Payload 'LICENSE' 'tools\dow4-mcp\LICENSE'
Add-Payload 'README.md' 'tools\dow4-mcp\README.md'
foreach ($relative in @($verified.Keys | Where-Object { $_.StartsWith('docs/', [StringComparison]::Ordinal) } | Sort-Object)) {
    Add-Payload $relative ('tools\dow4-mcp\' + $relative.Replace('/', '\'))
}

$toolRoot = Get-SafeChild $GameRoot 'tools\dow4-mcp'
$serverPath = Get-SafeChild $GameRoot 'tools\dow4-mcp\dow4-mcp.cjs'
$jsonPath = Get-SafeChild $GameRoot 'tools\dow4-mcp\mcp-config.example.json'
$tomlPath = Get-SafeChild $GameRoot 'tools\dow4-mcp\codex-mcp.example.toml'
$installedManifest = Get-SafeChild $GameRoot 'tools\dow4-mcp\installed-files.json'
foreach ($file in @($jsonPath, $tomlPath, $installedManifest)) { Assert-NoLinks $GameRoot $file; if (Test-Path -LiteralPath $file -PathType Container) { throw "A generated file destination is a directory: $file" } }
$backupRoot = Get-SafeChild $GameRoot ('tools\dow4-mcp\backups\' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
Assert-NoLinks $GameRoot $backupRoot

if (-not $PSCmdlet.ShouldProcess($GameRoot, ('Install Dawn of War IV MCP ' + $Version + ', back up overwritten owned files, and generate local configuration examples'))) {
    [pscustomobject]@{ Status = 'Planned'; Plugin = $files[0].Target; Server = $serverPath; ConfigurationExamples = @($jsonPath, $tomlPath) }
    return
}

# Back up every owned file that will be overwritten before writing any payload.
$hadBackup = $false
foreach ($target in @($files | ForEach-Object { $_.Target }) + @($jsonPath, $tomlPath, $installedManifest)) {
    if (Test-Path -LiteralPath $target -PathType Leaf) {
        $relative = $target.Substring($GameRoot.Length).TrimStart('\', '/')
        $backup = Get-SafeChild $backupRoot $relative
        Assert-NoLinks $GameRoot $backup
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backup))
        Copy-Item -LiteralPath $target -Destination $backup
        $hadBackup = $true
    }
}
foreach ($file in $files) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.Target))
    Copy-Item -LiteralPath $file.Source -Destination $file.Target -Force
}

$clientConfig = [ordered]@{ mcpServers = [ordered]@{ 'dawn-of-war-iv' = [ordered]@{ command = $node.Source; args = @($serverPath) } } }
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($jsonPath, (($clientConfig | ConvertTo-Json -Depth 6) + "`n"), $utf8)
$toml = "# Example only: add this section to your MCP client's configuration yourself.`n[mcp_servers.dawn_of_war_iv]`ncommand = " + ($node.Source | ConvertTo-Json -Compress) + "`nargs = [" + ($serverPath | ConvertTo-Json -Compress) + "]`n"
[IO.File]::WriteAllText($tomlPath, $toml, $utf8)
$installed = @()
foreach ($target in @($files | ForEach-Object { $_.Target }) + @($jsonPath, $tomlPath)) {
    $installed += [ordered]@{ path = $target.Substring($GameRoot.Length).TrimStart('\', '/').Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() }
}
[IO.File]::WriteAllText($installedManifest, (([ordered]@{ version = $Version; files = $installed } | ConvertTo-Json -Depth 5) + "`n"), $utf8)

[pscustomobject]@{ Status = 'Installed'; Version = $Version; Plugin = $files[0].Target; Server = $serverPath; ConfigurationExamples = @($jsonPath, $tomlPath); BackupDirectory = $(if ($hadBackup) { $backupRoot } else { $null }) }
Write-Host 'Installation complete. The game was not launched and no MCP client configuration was changed.'
