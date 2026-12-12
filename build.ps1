param(
    [string]$OutputDirectory = $PSScriptRoot,
    [string]$Platform = ''
)

$ErrorActionPreference = 'Stop'

if (-not ('ManagerProcessPath' -as [type])) {
    Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class ManagerProcessPath {
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);
}
'@
}

function Get-ManagerProcessPath {
    param([System.Diagnostics.Process]$ManagerProcess)
    if ($ManagerProcess.Path) { return $ManagerProcess.Path }
    $handle = [ManagerProcessPath]::OpenProcess(0x1000, $false, [uint32]$ManagerProcess.Id)
    if ($handle -eq [IntPtr]::Zero) { return $null }
    try {
        $path = [Text.StringBuilder]::new(32768)
        $size = [uint32]$path.Capacity
        if ([ManagerProcessPath]::QueryFullProcessImageName($handle, 0, $path, [ref]$size)) {
            return $path.ToString()
        }
        return $null
    } finally {
        [void][ManagerProcessPath]::CloseHandle($handle)
    }
}

function Invoke-ManagerBuild {
    param(
        [string]$TargetExecutable,
        [scriptblock]$Build,
        [int]$ShutdownTimeoutSeconds = 60
    )
    $targetPath = [IO.Path]::GetFullPath($TargetExecutable)
    $processName = [IO.Path]::GetFileNameWithoutExtension($targetPath)
    $runningManagers = @(Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object {
        $imagePath = Get-ManagerProcessPath $_
        $imagePath -and [IO.Path]::GetFullPath($imagePath) -eq $targetPath
    })
    if ($runningManagers.Count -gt 0) {
        Write-Host 'Closing the running manager before rebuilding...'
        foreach ($managerProcess in $runningManagers) {
            if (-not $managerProcess.HasExited) {
                if (-not $managerProcess.CloseMainWindow() -and -not $managerProcess.HasExited) {
                    Write-Warning "CloseMainWindow returned false for PID $($managerProcess.Id); waiting up to ${ShutdownTimeoutSeconds}s."
                }
            }
        }
        $deadline = [DateTime]::UtcNow.AddSeconds($ShutdownTimeoutSeconds)
        foreach ($managerProcess in $runningManagers) {
            $remaining = [Math]::Max(0, [int][Math]::Ceiling(($deadline - [DateTime]::UtcNow).TotalMilliseconds))
            if (-not $managerProcess.WaitForExit($remaining)) {
                throw 'The manager is still finishing an operation. Build stopped without forcing it to exit.'
            }
        }
    }
    & $Build
    if (-not (Test-Path -LiteralPath $targetPath -PathType Leaf)) {
        throw 'Build did not produce the manager executable.'
    }
    if ($runningManagers.Count -gt 0) {
        Write-Host 'Build complete. Reopening the manager...'
        Start-Process -FilePath $targetPath -WorkingDirectory ([IO.Path]::GetDirectoryName($targetPath)) -WindowStyle Normal
    }
}

function Resolve-BuildVersion {
    param([string]$AppVersionCs)
    $raw = $env:RELEASE_TAG
    if (-not $raw -and $env:GITHUB_REF_TYPE -eq 'tag') {
        $raw = $env:GITHUB_REF_NAME
    }
    if (-not $raw) {
        $content = Get-Content -LiteralPath $AppVersionCs -Raw -Encoding UTF8
        if ($content -match 'SourceVersion\s*=\s*"([^"]+)"') {
            $raw = $Matches[1]
        }
    }
    if (-not $raw) { throw 'Failed to resolve application version.' }
    $clean = $raw.Trim().TrimStart('v', 'V')
    if ($clean -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
        throw "Invalid release version: $raw"
    }
    return $clean
}

function Find-CscPath {
    $candidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }
    throw 'Could not locate .NET Framework 4.x csc.exe on this Windows machine.'
}

$distRoot = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $PSScriptRoot $OutputDirectory }
$distRoot = [IO.Path]::GetFullPath($distRoot)
New-Item -ItemType Directory -Path $distRoot -Force | Out-Null

$buildRoot = Join-Path $PSScriptRoot '.build'
New-Item -ItemType Directory -Path $buildRoot -Force | Out-Null

$srcDir = Join-Path $PSScriptRoot 'src'
$icon = Join-Path $PSScriptRoot 'assets\app-icon.ico'
$manifest = Join-Path $srcDir 'app.manifest'
$csc = Find-CscPath
$fxDir = Split-Path -Parent $csc
$wpfDir = Join-Path $fxDir 'WPF'

if (-not $Platform) {
    $arch = ($env:PACKAGE_ARCH, $env:PROCESSOR_ARCHITEW6432, $env:PROCESSOR_ARCHITECTURE | Where-Object { $_ } | Select-Object -First 1).ToUpperInvariant()
    if ($arch -eq 'ARM64') {
        $Platform = 'anycpu'
    } elseif ($arch -eq 'AMD64' -or $arch -eq 'X64') {
        $Platform = 'x64'
    } else {
        $Platform = 'anycpu'
    }
}

$version = Resolve-BuildVersion -AppVersionCs (Join-Path $srcDir 'AppVersion.cs')
$numericVersion = ($version -split '[-+]')[0]
foreach ($seg in ($numericVersion -split '\.')) {
    $segInt = 0
    if (-not [int]::TryParse($seg, [ref]$segInt) -or $segInt -lt 0 -or $segInt -gt 65535) {
        throw "AssemblyVersion segment out of range (0..65535): $numericVersion"
    }
}
$asmInfoPath = Join-Path $buildRoot 'AssemblyInfo.g.cs'
$asmInfoContent = @"
using System.Reflection;
using System.Runtime.Versioning;
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("CPA Unified Manager")]
[assembly: AssemblyProduct("CPA Unified Manager")]
[assembly: AssemblyVersion("$numericVersion.0")]
[assembly: AssemblyFileVersion("$numericVersion.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@
Set-Content -LiteralPath $asmInfoPath -Value $asmInfoContent -Encoding UTF8

$sourceFiles = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.cs' | Sort-Object FullName | Select-Object -ExpandProperty FullName)
$sourceFiles += $asmInfoPath

$references = @(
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

$targetExe = Join-Path $distRoot 'CPA-Unified-Manager.exe'
$tempOut = Join-Path $buildRoot 'CPA-Unified-Manager.tmp.exe'
$cscArgs = @(
    '/nologo',
    '/utf8output',
    '/codepage:65001',
    '/optimize+',
    '/target:winexe',
    "/platform:$Platform",
    "/out:$tempOut",
    "/win32icon:$icon",
    "/win32manifest:$manifest",
    "/resource:$icon,CpaManager.app-icon.ico"
)
foreach ($ref in $references) {
    $cscArgs += "/r:$ref"
}
$cscArgs += $sourceFiles

try {
    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) {
        throw 'Build failed. See the csc.exe compiler output for details.'
    }

    Invoke-ManagerBuild -TargetExecutable $targetExe -Build {
        for ($attempt = 0; $attempt -lt 10; $attempt++) {
            try {
                Move-Item -LiteralPath $tempOut -Destination $targetExe -Force
                break
            } catch {
                if ($attempt -eq 9) { throw }
                Start-Sleep -Milliseconds 200
            }
        }
    }
    Write-Host "Built $targetExe (v$version, platform=$Platform)"
} finally {
    if (Test-Path -LiteralPath $tempOut -PathType Leaf) {
        Remove-Item -LiteralPath $tempOut -Force -ErrorAction SilentlyContinue
    }
}
