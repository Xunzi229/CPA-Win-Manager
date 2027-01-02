$ErrorActionPreference = 'Stop'

$fxDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $fxDir 'csc.exe'))) {
    $fxDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$csc = Join-Path $fxDir 'csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) {
    throw 'Could not locate .NET Framework 4.x csc.exe.'
}
$wpfDir = Join-Path $fxDir 'WPF'
$buildDir = Join-Path $PSScriptRoot '.build\tests'
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null

Write-Host '1. Checking source layers and compiling C# test suite...'
$testExe = Join-Path $buildDir 'CpaManagerTests.exe'
$srcDir = Join-Path $PSScriptRoot 'src'
$entryPoint = Join-Path $srcDir 'Program.cs'
$srcFiles = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -ne $entryPoint } | Sort-Object FullName | Select-Object -ExpandProperty FullName)

$refs = @(
    (Join-Path $fxDir 'System.dll'),
    (Join-Path $fxDir 'System.Core.dll'),
    (Join-Path $fxDir 'System.IO.Compression.dll'),
    (Join-Path $fxDir 'System.IO.Compression.FileSystem.dll'),
    (Join-Path $fxDir 'System.Management.dll'),
    (Join-Path $fxDir 'System.Net.Http.dll'),
    (Join-Path $fxDir 'System.Windows.Forms.dll'),
    (Join-Path $fxDir 'System.Xaml.dll'),
    (Join-Path $wpfDir 'WindowsBase.dll'),
    (Join-Path $wpfDir 'PresentationCore.dll'),
    (Join-Path $wpfDir 'PresentationFramework.dll')
)

$cscArgs = @('/nologo', '/utf8output', '/codepage:65001', '/platform:anycpu')
foreach ($reference in $refs) { $cscArgs += "/r:$reference" }

$layerSources = @(Join-Path $srcDir 'AppVersion.cs')
$layerCheck = Join-Path $buildDir 'LayerCheck.dll'
foreach ($layer in @('Core', 'Infrastructure', 'Services', 'UI\ViewModels')) {
    $prefix = (Join-Path $srcDir $layer) + '\'
    $sources = @($srcFiles | Where-Object { $_.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) })
    if (!$sources.Count) { throw "Missing source layer: $layer" }
    $layerSources += $sources
    & $csc @cscArgs /target:library "/out:$layerCheck" @layerSources
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile through $layer without higher layers." }
    Write-Host "[PASS] Layer boundary: $layer"
}

$mainWindow = Join-Path $srcDir 'UI\MainWindow.cs'
$withoutShell = @($srcFiles | Where-Object { $_ -ne $mainWindow })
& $csc @cscArgs /target:library "/out:$layerCheck" @withoutShell
if ($LASTEXITCODE -ne 0) { throw 'UI must compile without MainWindow.' }
Write-Host '[PASS] Layer boundary: UI without MainWindow'

$srcFiles += (Join-Path $PSScriptRoot 'tests\CpaManagerTests.cs')
$srcFiles += (Join-Path $PSScriptRoot 'tests\ViewModelTests.cs')
$srcFiles += (Join-Path $PSScriptRoot 'tests\NavigationTests.cs')
& $csc @cscArgs /target:exe "/out:$testExe" @srcFiles
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile C# test suite.' }

Write-Host '2. Running C# unit & integration tests...'
& $testExe
if ($LASTEXITCODE -ne 0) { throw 'C# unit tests failed.' }

Write-Host '3. Running build.ps1 lifecycle regression tests...'
$buildScript = Join-Path $PSScriptRoot 'build.ps1'
foreach ($mode in @('running', 'other-directory', 'not-running', 'timeout', 'failure')) {
    $tempDir = Join-Path $env:TEMP ('cpa-lifecycle-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    try {
        $targetExe = Join-Path $tempDir 'CPA-Unified-Manager.exe'
        $runner = @'
param([string]$Source, [string]$Target, [string]$Mode)
$ErrorActionPreference = 'Stop'
# .NET Framework expands 8.3 TEMP paths; compare the same canonical target as the build.
$Target = [IO.Path]::GetFullPath($Target)
$parseErrors = $null
$tokens = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($Source, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw 'PowerShell syntax error' }
$definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-ManagerBuild' }, $true)
Invoke-Expression $definition.Extent.Text
$script:events = [Collections.Generic.List[string]]::new()
$script:allowShutdown = $Mode -ne 'timeout'
function Get-ManagerProcessPath { param($ManagerProcess) return $ManagerProcess.Path }
function Get-Process {
    [CmdletBinding()] param([string]$Name)
    if ($Mode -eq 'not-running') { return }
    $path = if ($Mode -eq 'other-directory') { Join-Path (Split-Path $Target) 'other/CPA-Unified-Manager.exe' } else { $Target }
    $process = [pscustomobject]@{ Path = $path; HasExited = $false }
    $process | Add-Member ScriptMethod CloseMainWindow { $script:events.Add('close'); return $true }
    $process | Add-Member ScriptMethod WaitForExit { param($ms) $script:events.Add('wait'); return $script:allowShutdown }
    return $process
}
function Start-Process {
    param([string]$FilePath, [string]$WorkingDirectory, [string]$WindowStyle)
    if ($FilePath -ne $Target -or $WorkingDirectory -ne (Split-Path $Target) -or $WindowStyle -ne 'Normal') { throw 'Wrong restart target' }
    $script:events.Add('start')
}
$errorMessage = ''
try {
    Invoke-ManagerBuild -TargetExecutable $Target -ShutdownTimeoutSeconds 0 -Build {
        $script:events.Add('build')
        if ($Mode -eq 'failure') { throw 'Build failed' }
        Set-Content -LiteralPath $Target -Value 'new executable'
    }
} catch { $errorMessage = $_.Exception.Message }
@{ events = @($script:events.ToArray()); error = $errorMessage } | ConvertTo-Json -Compress
'@
        $runnerPath = Join-Path $tempDir 'lifecycle.ps1'
        Set-Content -LiteralPath $runnerPath -Value $runner -Encoding UTF8
        $jsonOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $runnerPath $buildScript $targetExe $mode
        if ($LASTEXITCODE -ne 0) { throw "Lifecycle script failed for mode $mode" }
        $parsed = ($jsonOut | Select-Object -Last 1) | ConvertFrom-Json
        $ev = @($parsed.events)
        switch ($mode) {
            'running' { if (($ev -join ',') -ne 'close,wait,build,start' -or $parsed.error) { throw "Unexpected lifecycle for running: $jsonOut" } }
            'other-directory' { if (($ev -join ',') -ne 'build') { throw "Unexpected lifecycle for other-directory: $jsonOut" } }
            'not-running' { if (($ev -join ',') -ne 'build') { throw "Unexpected lifecycle for not-running: $jsonOut" } }
            'timeout' { if (($ev -join ',') -ne 'close,wait' -or $parsed.error -notmatch 'without forcing') { throw "Unexpected lifecycle for timeout: $jsonOut" } }
            'failure' { if (($ev -join ',') -ne 'close,wait,build' -or $parsed.error -ne 'Build failed') { throw "Unexpected lifecycle for failure: $jsonOut" } }
        }
    } finally {
        Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Write-Host '[PASS] BuildLifecycleTests (5 modes)'

Write-Host '4. Running release version rule tests...'
$versionScript = Join-Path $PSScriptRoot 'release-version.ps1'
$versionCases = [ordered]@{ '1.0.0' = '1.0.1'; '1.5.8' = '1.5.9'; '1.5.9' = '1.6.0'; 'v1.5.26' = '1.6.0'; '1.9.9' = '1.10.0' }
foreach ($case in $versionCases.GetEnumerator()) {
    $actual = & $versionScript -Current $case.Key
    if ($actual -ne $case.Value) { throw "Next version of $($case.Key) is $actual, expected $($case.Value)" }
}
& $versionScript -Validate 'v1.6.9'
foreach ($badTag in @('v1.5.26', 'v1.6', '1.6.0', 'v1.6.0-preview.1', 'v1.06.0')) {
    $rejected = $false
    try { & $versionScript -Validate $badTag } catch { $rejected = $true }
    if (-not $rejected) { throw "Release tag should be rejected: $badTag" }
}
$versionRoot = Join-Path $env:TEMP ('cpa-version-' + [Guid]::NewGuid().ToString('N'))
try {
    $versionFiles = @('src/AppVersion.cs', 'src/app.manifest', 'mac/build_mac.sh', 'mac/cpa_mac/config.py',
        'mac/cpa_mac/ui/web/index.html', 'mac/cpa_mac/ui/web/panels.js', 'mac/tauri/package.json', 'mac/tauri/package-lock.json',
        'mac/tauri/src-tauri/Cargo.toml', 'mac/tauri/src-tauri/Cargo.lock', 'mac/tauri/src-tauri/tauri.conf.json')
    foreach ($file in $versionFiles) {
        $copy = Join-Path $versionRoot $file
        New-Item -ItemType Directory -Path (Split-Path $copy) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $copy
    }
    [void](& $versionScript -Current '97.98.9' -Apply -Root $versionRoot)
    foreach ($file in $versionFiles) {
        $before = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot $file))
        $after = [IO.File]::ReadAllLines((Join-Path $versionRoot $file))
        $changed = @(for ($i = 0; $i -lt $before.Count; $i++) { if ($before[$i] -cne $after[$i]) { $after[$i] } })
        if ($before.Count -ne $after.Count -or !$changed.Count -or @($changed | Where-Object { $_ -notmatch '97\.99\.0' }).Count) {
            throw "Unexpected version update in $file"
        }
    }
} finally {
    Remove-Item $versionRoot -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host '[PASS] ReleaseVersionTests'

Write-Host '5. Running smoke test against built CPA-Unified-Manager.exe...'
$exeToTest = if ($env:CPA_TEST_FROZEN_EXE) { $env:CPA_TEST_FROZEN_EXE } else { Join-Path $PSScriptRoot 'CPA-Unified-Manager.exe' }
if (-not (Test-Path -LiteralPath $exeToTest -PathType Leaf)) { throw "Executable not found: $exeToTest" }
if (-not $env:CPA_TEST_FROZEN_EXE) {
    $exeTime = (Get-Item -LiteralPath $exeToTest).LastWriteTimeUtc
    $newerSrc = Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.cs' | Where-Object { $_.LastWriteTimeUtc -gt $exeTime } | Select-Object -First 1
    if ($newerSrc) {
        Write-Warning "Executable $exeToTest is older than $($newerSrc.Name); run build.ps1 before trusting smoke results."
    }
}

$smokeDir = Join-Path $env:TEMP ('cpa-smoke-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $smokeDir -Force | Out-Null
try {
    $smokeExe = Join-Path $smokeDir 'CPA-Unified-Manager.exe'
    Copy-Item -LiteralPath $exeToTest -Destination $smokeExe
    # Exercise all pages without inheriting the user's hidden tabs, paths or credentials.
    $smokeSettings = '{"visible_tabs":["cli","plus","portable","package"]}'
    Set-Content -LiteralPath (Join-Path $smokeDir 'manager-settings.json') -Value $smokeSettings -Encoding UTF8
    $reportPath = Join-Path $smokeDir 'smoke.json'
    $proc = Start-Process -FilePath $smokeExe -ArgumentList @('--smoke-report', $reportPath) -PassThru
    if (-not $proc.WaitForExit(30000)) {
        try { $proc.Kill() } catch {}
        throw 'Smoke test timed out after 30s.'
    }
    if ($proc.ExitCode -ne 0) { throw "Smoke process exited with code $($proc.ExitCode)" }
    $report = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $report.frozen) { throw 'Smoke report frozen != true' }
    if (-not $report.https_ready) { throw "HTTPS not ready: $($report.https_error)" }
    $expectedTabs = @('免安装软件', '安装向导软件', 'CLIProxyAPI', 'CPA-Manager-Plus')
    if (($report.tabs -join ',') -ne ($expectedTabs -join ',')) {
        throw "Unexpected smoke tabs: $($report.tabs -join ',')"
    }
    Write-Host "[PASS] ExecutableSmokeTest (v$($report.manager_version), tabs=$($report.tabs.Count))"
} finally {
    Remove-Item $smokeDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'ALL TESTS PASSED.'
