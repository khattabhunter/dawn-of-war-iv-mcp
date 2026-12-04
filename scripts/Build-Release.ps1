#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$OutputDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$Version = '0.2.0-alpha.1'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$RepositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $RepositoryRoot 'artifacts' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$ArchivePath = Join-Path $OutputDirectory ('DawnOfWarIV-MCP-' + $Version + '.zip')

function Assert-ChildPath([string]$Root, [string]$Candidate) {
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $fullCandidate = [IO.Path]::GetFullPath($Candidate)
    if (-not $fullCandidate.StartsWith($fullRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path escapes the intended directory: $Candidate"
    }
    return $fullCandidate
}

function Invoke-Checked([string]$Program, [string[]]$Arguments, [string]$WorkingDirectory) {
    Push-Location -LiteralPath $WorkingDirectory
    try {
        & $Program @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
    }
    finally { Pop-Location }
}

function Copy-ReleaseFile([string]$Source, [string]$RelativePath) {
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) { throw "Release input missing: $Source" }
    $sourceItem = Get-Item -LiteralPath $Source
    if (($sourceItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Release input cannot be a link: $Source" }
    $target = Assert-ChildPath $StageDirectory (Join-Path $StageDirectory $RelativePath)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    Copy-Item -LiteralPath $Source -Destination $target
}

foreach ($required in @('LICENSE', 'README.md', 'NuGet.Config', 'server\package-lock.json', 'plugin\packages.lock.json', 'scripts\Install.ps1', 'scripts\Test-Install.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $RepositoryRoot $required) -PathType Leaf)) { throw "Required source file missing: $required" }
}
if (Test-Path -LiteralPath $ArchivePath) {
    throw "Archive already exists: $ArchivePath. Choose a fresh OutputDirectory; this script does not delete or replace existing releases."
}
$npm = (Get-Command npm.cmd -ErrorAction Stop).Source
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$pythonCommand = Get-Command python -ErrorAction SilentlyContinue
$python = if ($pythonCommand) { $pythonCommand.Source } else { $null }
if (-not $python -or $python -like '*\Microsoft\WindowsApps\*') {
    # A Windows Store execution alias is not an installed interpreter. Resolve
    # the standard Windows launcher once; all checks then use the real binary.
    $pythonLauncher = (Get-Command py -ErrorAction Stop).Source
    $python = ((& $pythonLauncher -3 -c 'import sys; print(sys.executable)') | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $python -PathType Leaf)) {
        throw 'An installed Python 3.10+ interpreter is required for research checks.'
    }
}
if (-not $PSCmdlet.ShouldProcess($ArchivePath, 'Restore pinned source dependencies, run checks, and build the release archive')) { return }

$ServerDirectory = Join-Path $RepositoryRoot 'server'
$PluginProject = Join-Path $RepositoryRoot 'plugin\DawnOfWarIV.McpBridge.csproj'
Invoke-Checked $npm @('ci', '--ignore-scripts', '--no-fund') $ServerDirectory
Invoke-Checked $npm @('run', 'check') $ServerDirectory
Invoke-Checked $npm @('run', 'bundle') $ServerDirectory
Invoke-Checked $npm @('run', 'test:bundle') $ServerDirectory
Invoke-Checked $python @('-c', 'import sys; assert sys.version_info >= (3, 10), "Python 3.10+ is required for research checks"') $RepositoryRoot
Invoke-Checked $python @('-m', 'unittest', 'discover', '-s', 'research/tests', '-p', 'test_*.py', '-v') $RepositoryRoot
Invoke-Checked $dotnet @('restore', $PluginProject, '--locked-mode', '--configfile', (Join-Path $RepositoryRoot 'NuGet.Config')) $RepositoryRoot
Invoke-Checked $dotnet @('build', $PluginProject, '--configuration', 'Release', '--no-restore', ('-p:Version=' + $Version), '-p:ContinuousIntegrationBuild=true') $RepositoryRoot

$PluginTests = Join-Path $RepositoryRoot 'plugin-tests\PluginTests.csproj'
if (Test-Path -LiteralPath $PluginTests -PathType Leaf) {
    # The fixture projects contain no external package references; locked mode
    # also protects any committed fixture lock files added in a later release.
    Invoke-Checked $dotnet @('restore', $PluginTests, '--locked-mode', '--configfile', (Join-Path $RepositoryRoot 'NuGet.Config')) $RepositoryRoot
    Invoke-Checked $dotnet @('run', '--project', $PluginTests, '--configuration', 'Release', '--no-restore') (Join-Path $RepositoryRoot 'plugin-tests')
}

$InstallerTestDirectory = Join-Path $RepositoryRoot ('artifacts\installer-tests-' + [Guid]::NewGuid().ToString('N'))
& (Join-Path $PSScriptRoot 'Test-Install.ps1') -OutputDirectory $InstallerTestDirectory

$package = Get-Content -LiteralPath (Join-Path $ServerDirectory 'package.json') -Raw | ConvertFrom-Json
if ($package.version -ne $Version) { throw "Server package version $($package.version) does not match release version $Version." }
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$StageDirectory = Assert-ChildPath $OutputDirectory (Join-Path $OutputDirectory ('.staging\' + [Guid]::NewGuid().ToString('N')))
[void][IO.Directory]::CreateDirectory($StageDirectory)

# Whitelist our DLL explicitly. Never copy the plugin build output directory:
# it contains loader dependencies that must not be redistributed in this mod.
Copy-ReleaseFile (Join-Path $RepositoryRoot 'plugin\bin\Release\net6.0\DawnOfWarIV.McpBridge.dll') 'BepInEx\plugins\DawnOfWarIV.McpBridge\DawnOfWarIV.McpBridge.dll'
Copy-ReleaseFile (Join-Path $ServerDirectory 'bundle\dow4-mcp.cjs') 'tools\dow4-mcp\dow4-mcp.cjs'
Copy-ReleaseFile (Join-Path $ServerDirectory 'bundle\THIRD_PARTY_NOTICES.txt') 'tools\dow4-mcp\THIRD_PARTY_NOTICES.txt'
Copy-ReleaseFile (Join-Path $ServerDirectory 'bundle\bundle-manifest.json') 'tools\dow4-mcp\bundle-manifest.json'
Copy-ReleaseFile (Join-Path $ServerDirectory 'README.md') 'tools\dow4-mcp\SERVER-README.md'
Copy-ReleaseFile (Join-Path $RepositoryRoot 'LICENSE') 'LICENSE'
Copy-ReleaseFile (Join-Path $RepositoryRoot 'README.md') 'README.md'
Copy-ReleaseFile (Join-Path $PSScriptRoot 'Install.ps1') 'Install.ps1'

# Optional research client source only. Explicit paths exclude tests, collected
# trajectories, Python caches, model weights, and any local configuration.
foreach ($relative in @(
    'research\__init__.py',
    'research\README.md',
    'research\dow4_research\__init__.py',
    'research\dow4_research\__main__.py',
    'research\dow4_research\mcp_client.py',
    'research\dow4_research\recorder.py',
    'research\examples\read-state.jsonl',
    'research\examples\pause-resume.jsonl'
)) {
    Copy-ReleaseFile (Join-Path $RepositoryRoot $relative) $relative
}

$DocsDirectory = Join-Path $RepositoryRoot 'docs'
if (Test-Path -LiteralPath $DocsDirectory -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $DocsDirectory -File -Recurse | Sort-Object FullName) {
        if ($file.Name -eq 'NEXUS-DESCRIPTION.md') { continue }
        if ($file.Extension -notin @('.md', '.txt', '.json', '.toml', '.png', '.jpg', '.svg')) { throw "Unexpected documentation artifact: $($file.Name)" }
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Documentation links are not packaged: $($file.FullName)" }
        $relative = $file.FullName.Substring($DocsDirectory.Length).TrimStart('\', '/')
        Copy-ReleaseFile $file.FullName (Join-Path 'docs' $relative)
    }
}

$buildReport = [ordered]@{
    version = $Version
    nodeVersion = ((& node --version) | Out-String).Trim()
    dotnetSdkVersion = ((& $dotnet --version) | Out-String).Trim()
    pythonVersion = ((& $python --version) | Out-String).Trim()
    checks = @(
        [ordered]@{ command = 'npm ci --ignore-scripts --no-fund'; status = 'passed' },
        [ordered]@{ command = 'npm run check'; status = 'passed' },
        [ordered]@{ command = 'npm run bundle'; status = 'passed' },
        [ordered]@{ command = 'npm run test:bundle'; status = 'passed' },
        [ordered]@{ command = 'python -m unittest discover -s research/tests -p test_*.py -v'; status = 'passed' },
        [ordered]@{ command = 'dotnet restore plugin/DawnOfWarIV.McpBridge.csproj --locked-mode'; status = 'passed' },
        [ordered]@{ command = 'dotnet build plugin/DawnOfWarIV.McpBridge.csproj --configuration Release --no-restore'; status = 'passed' }
        [ordered]@{ command = 'scripts/Test-Install.ps1'; status = 'passed' }
    )
    gameValidation = 'not performed'
    testScope = 'Automated protocol and isolated fixtures; these checks do not establish live game behavior.'
}
if (Test-Path -LiteralPath $PluginTests -PathType Leaf) {
    $buildReport.checks += [ordered]@{ command = 'dotnet run --project plugin-tests/PluginTests.csproj --configuration Release --no-restore'; status = 'passed' }
    $pluginResult = Join-Path $RepositoryRoot 'plugin-tests\plugin-test-results.json'
    if (Test-Path -LiteralPath $pluginResult -PathType Leaf) {
        $resultText = Get-Content -LiteralPath $pluginResult -Raw
        if ($resultText -notmatch '(?i)([a-z]:[\\/]|\\\\[^\\]|/Users/|/home/)') { Copy-ReleaseFile $pluginResult 'validation\plugin-test-results.json' }
    }
}
Copy-ReleaseFile (Join-Path $InstallerTestDirectory 'installer-test-results.json') 'validation\installer-test-results.json'
[IO.File]::WriteAllText((Join-Path $StageDirectory 'build-report.json'), (($buildReport | ConvertTo-Json -Depth 7) + "`n"), (New-Object Text.UTF8Encoding($false)))

$manifestFiles = @()
foreach ($file in Get-ChildItem -LiteralPath $StageDirectory -File -Recurse | Sort-Object FullName) {
    $relative = $file.FullName.Substring($StageDirectory.Length).TrimStart('\', '/').Replace('\', '/')
    $manifestFiles += [ordered]@{ path = $relative; bytes = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$manifest = [ordered]@{ schemaVersion = 1; version = $Version; files = $manifestFiles }
[IO.File]::WriteAllText((Join-Path $StageDirectory 'release-manifest.json'), (($manifest | ConvertTo-Json -Depth 6) + "`n"), (New-Object Text.UTF8Encoding($false)))

# Stable ordering and fixed ZIP timestamps make the archive layout reproducible.
# Staging is retained for inspection; no existing output is deleted.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archiveStream = [IO.File]::Open($ArchivePath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    $archive = New-Object IO.Compression.ZipArchive($archiveStream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $StageDirectory -File -Recurse | Sort-Object FullName) {
            $relative = $file.FullName.Substring($StageDirectory.Length).TrimStart('\', '/').Replace('\', '/')
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::Parse('2026-01-01T00:00:00Z')
            $input = [IO.File]::OpenRead($file.FullName)
            $output = $entry.Open()
            try { $input.CopyTo($output) }
            finally { $output.Dispose(); $input.Dispose() }
        }
    }
    finally { $archive.Dispose() }
}
finally { $archiveStream.Dispose() }

$archiveHash = (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText(($ArchivePath + '.sha256'), ($archiveHash + '  ' + [IO.Path]::GetFileName($ArchivePath) + "`n"), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{ Archive = $ArchivePath; SHA256 = $archiveHash; StagingDirectory = $StageDirectory; Version = $Version }
