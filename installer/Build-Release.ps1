[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+$')]
    [string] $Repository,
    [string] $InnoCompiler
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'CopyManager.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw "CopyManager.csproj must define a numeric MAJOR.MINOR.PATCH version."
}

if (!$InnoCompiler) {
    $InnoCompiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (!$InnoCompiler) {
        $InnoCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    }
}
$InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).Path

$stagingRoot = Join-Path $root 'artifacts/release-build'
$staging = (New-Item -ItemType Directory -Force (Join-Path $stagingRoot ([guid]::NewGuid().ToString('N')))).FullName
$publish = Join-Path $staging 'app'
$output = Join-Path $root "artifacts/releases/v$version"
New-Item -ItemType Directory -Force $output | Out-Null
$utf8 = [System.Text.UTF8Encoding]::new($false)

try {
    dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

    $manifest = @{ version = $version }
    if ($Repository) {
        $releases = "https://github.com/$Repository/releases"
        $manifest.releasePage = "$releases/tag/v$version"
        [IO.File]::WriteAllText((Join-Path $publish 'update-source.txt'), "$releases/latest/download/release.json", $utf8)
    }
    $manifestPath = Join-Path $publish 'release.json'
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Compress), $utf8)

    $installerBaseName = if ($Repository) { 'CopyManager-win-x64-Setup' } else { "CopyManager-$version-win-x64-Setup" }
    & $InnoCompiler "/DAppVersion=$version" "/DPublishDir=$publish" "/O$staging" "/F$installerBaseName" (Join-Path $PSScriptRoot 'CopyManager.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

    $installerName = "$installerBaseName.exe"
    $installer = Join-Path $staging $installerName
    $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksum = Join-Path $staging 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($checksum, "$hash  $installerName`n", $utf8)
    Copy-Item -LiteralPath $installer,$manifestPath,$checksum -Destination $output -Force
    Get-ChildItem -LiteralPath $output -File
}
finally {
    $absoluteStaging = (Resolve-Path -LiteralPath $staging).Path
    $absoluteRoot = (Resolve-Path -LiteralPath $stagingRoot).Path.TrimEnd('\') + '\'
    if ($absoluteStaging.StartsWith($absoluteRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $absoluteStaging -Recurse -Force
    }
}
