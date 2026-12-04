[CmdletBinding()]
param(
    [string]$Version,
    [ValidateSet('win-x86', 'win-x64')]
    [string[]]$Runtimes = @('win-x86', 'win-x64')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectPath = Join-Path $PSScriptRoot 'KK.SFPlayer\KK.SFPlayer.csproj'
$releaseDirectory = Join-Path $PSScriptRoot 'release'
$temporaryRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$temporaryDirectory = [System.IO.Path]::GetFullPath((Join-Path $temporaryRoot ('kk-sfplayer-release-' + [Guid]::NewGuid().ToString('N'))))

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $Version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
}
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Version must use major.minor.patch, optionally followed by a prerelease suffix.'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Install the .NET SDK before preparing a release.'
}

function Test-PublishDirectory {
    param([string]$Path, [string]$Runtime)

    $required = @(
        'KK.SFPlayer.exe',
        'KK.SFPlayer.dll',
        'KK.SFPlayer.deps.json',
        'KK.SFPlayer.runtimeconfig.json',
        'Microsoft.Web.WebView2.Core.dll',
        'WebView2Loader.dll',
        'coreclr.dll',
        'Assets\Playback\index.html',
        'Assets\Playback\player.js',
        'Assets\Fonts\Exo2-OFL.txt',
        'Assets\Brand\kk-brand.ico',
        'LICENSE-KK.SFPlayer.txt',
        'Licenses\WebView2.txt',
        'Licenses\WebView2.Notices.txt',
        'Licenses\Avalonia.txt',
        'Licenses\ANGLE.txt',
        'Licenses\SpotifyAPI.Web.txt',
        'Licenses\NAudio.txt',
        'Licenses\CommunityToolkit.Mvvm.txt',
        'Licenses\CommunityToolkit.Mvvm.Notices.txt',
        'Licenses\SkiaSharp.txt',
        'Licenses\SkiaSharp.Native.Notices.txt',
        'Licenses\HarfBuzzSharp.txt',
        'Licenses\HarfBuzzSharp.Native.Notices.txt',
        'Licenses\Newtonsoft.Json.txt',
        'Licenses\MicroCom.txt',
        'Licenses\Tmds.DBus.txt',
        'Licenses\DotNet.txt',
        'Licenses\DotNet.Notices.txt',
        'Licenses\System.Numerics.Tensors.txt',
        'Licenses\System.Numerics.Tensors.Notices.txt',
        'Licenses\ProtectedData.Notices.txt'
    )
    foreach ($relativePath in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Path $relativePath) -PathType Leaf)) {
            throw "Missing release file for ${Runtime}: $relativePath"
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $Path -Recurse -File) {
        $relativePath = $file.FullName.Substring($Path.Length).TrimStart('\', '/')
        if ($file.Extension -in @('.pdb', '.xml', '.md', '.cs', '.csproj', '.slnx', '.ps1') -or
            $file.Name -match '^(KK\.SFPlayer\.Tests|xunit|testhost|Microsoft\.TestPlatform|Avalonia\.Headless)' -or
            $relativePath -match '(^|[\\/])(docs|tests|obj|bin)([\\/]|$)') {
            throw "Development file found in release for ${Runtime}: $relativePath"
        }
    }
    $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead((Join-Path $Path 'KK.SFPlayer.exe')))
    try {
        $reader.BaseStream.Position = 0x3c
        $header = $reader.ReadInt32()
        $reader.BaseStream.Position = $header
        if ($reader.ReadUInt32() -ne 0x4550) {
            throw "Invalid executable for $Runtime."
        }
        $expected = if ($Runtime -eq 'win-x64') { 0x8664 } else { 0x14c }
        if ($reader.ReadUInt16() -ne $expected) {
            throw "Executable architecture does not match $Runtime."
        }
    }
    finally {
        $reader.Dispose()
    }
}

New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
try {
    $archives = @()
    foreach ($runtime in ($Runtimes | Select-Object -Unique)) {
        $publishDirectory = Join-Path $temporaryDirectory $runtime
        dotnet publish $projectPath -p:PublishProfile=$runtime -p:Version=$Version -o $publishDirectory --nologo
        if ($LASTEXITCODE -ne 0) {
            throw "Publish failed for $runtime."
        }
        Test-PublishDirectory -Path $publishDirectory -Runtime $runtime
        $archiveName = "KK.SFPlayer-$Version-$runtime.zip"
        $stagedArchive = Join-Path $temporaryDirectory $archiveName
        Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $stagedArchive -CompressionLevel Optimal
        $archives += $stagedArchive
    }

    New-Item -ItemType Directory -Path $releaseDirectory -Force | Out-Null
    $checksums = @()
    foreach ($archive in $archives) {
        $name = [System.IO.Path]::GetFileName($archive)
        $destination = Join-Path $releaseDirectory $name
        Move-Item -LiteralPath $archive -Destination $destination -Force
        $hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
        $checksums += "$hash  $name"
        Write-Output $destination
    }
    $checksumPath = Join-Path $releaseDirectory "KK.SFPlayer-$Version-SHA256SUMS.txt"
    [System.IO.File]::WriteAllLines($checksumPath, $checksums, [System.Text.Encoding]::ASCII)
    Write-Output $checksumPath
}
finally {
    $resolvedTemporary = [System.IO.Path]::GetFullPath($temporaryDirectory)
    if ($resolvedTemporary -eq $temporaryDirectory -and
        $resolvedTemporary.StartsWith($temporaryRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
        [System.IO.Path]::GetFileName($resolvedTemporary).StartsWith('kk-sfplayer-release-') -and
        (Test-Path -LiteralPath $resolvedTemporary -PathType Container)) {
        Remove-Item -LiteralPath $resolvedTemporary -Recurse -Force
    }
}
