# Release versions are X.Y.Z with Z limited to 0..9: 1.5.8 -> 1.5.9 -> 1.6.0.
# Prints the next version. -Current overrides the latest release tag, -Apply also writes it to the sources,
# -Validate only checks that a tag follows the rule.
param(
    [string]$Current = '',
    [string]$Validate = '',
    [switch]$Apply,
    [string]$Root = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'

if ($Validate) {
    if ($Validate -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.[0-9]$') {
        throw "Release tag must be vX.Y.Z with Z between 0 and 9: $Validate"
    }
    return
}

if (-not $Current) {
    $tags = @(git -C $Root tag --list 'v*')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to read git tags.' }
    $latest = $tags | Where-Object { $_ -match '^v[0-9]+\.[0-9]+\.[0-9]+$' } |
        ForEach-Object { [version]$_.Substring(1) } | Sort-Object | Select-Object -Last 1
    if (-not $latest) { throw 'No release tag found. Fetch tags first.' }
    $Current = $latest.ToString()
}
if ($Current -notmatch '^v?([0-9]+)\.([0-9]+)\.([0-9]+)$') { throw "Invalid release version: $Current" }
$major = [int]$Matches[1]
$minor = [int]$Matches[2]
$patch = [int]$Matches[3] + 1
# Also rolls over tags published before this rule, such as 1.5.26.
if ($patch -gt 9) {
    $minor++
    $patch = 0
}
$next = "$major.$minor.$patch"

if ($Apply) {
    # Anchored to this project's own entries: lock files also list dependencies with similar versions.
    $targets = @(
        @('src/AppVersion.cs', 1, '(SourceVersion = ")', '(")'),
        @('src/app.manifest', 1, '(<assemblyIdentity version=")', '(\.0" name="CPAUnifiedManager)'),
        @('mac/build_mac.sh', 2, '(GITHUB_REF_NAME:-v|TAG="v)', '([}"])'),
        @('mac/cpa_mac/config.py', 2, '((?:or|_raw_version =) ")', '(")'),
        @('mac/cpa_mac/ui/web/index.html', 2, '(id="(?:header-version-text|manager-current-ver)">[^<]*v)', '(<)'),
        @('mac/cpa_mac/ui/web/panels.js', 2, '(state\.version \|\| '')', '('')'),
        @('mac/tauri/package.json', 1, '("name": "cpa-mac-manager",\s+"version": ")', '(")'),
        @('mac/tauri/package-lock.json', 2, '("name": "cpa-mac-manager",\s+"version": ")', '(")'),
        @('mac/tauri/src-tauri/Cargo.toml', 1, '(name = "cpa-mac-manager"\r?\nversion = ")', '(")'),
        @('mac/tauri/src-tauri/Cargo.lock', 1, '(name = "cpa-mac-manager"\r?\nversion = ")', '(")'),
        @('mac/tauri/src-tauri/tauri.conf.json', 1, '("productName": "CPA Mac Manager",\s+"version": ")', '(")')
    )
    $updates = foreach ($target in $targets) {
        $path = Join-Path $Root $target[0]
        $bytes = [IO.File]::ReadAllBytes($path)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $text = [IO.File]::ReadAllText($path)
        $regex = [regex]($target[2] + '[0-9]+\.[0-9]+\.[0-9]+' + $target[3])
        $found = $regex.Matches($text).Count
        if ($found -ne $target[1]) { throw "Expected $($target[1]) version entries in $($target[0]), found $found." }
        [pscustomobject]@{ Path = $path; Bom = $bom; Text = $regex.Replace($text, '${1}' + $next + '${2}') }
    }
    # Written only after every file matched, so a failure leaves no partial bump.
    foreach ($update in $updates) {
        [IO.File]::WriteAllText($update.Path, $update.Text, [Text.UTF8Encoding]::new($update.Bom))
    }
}

$next
