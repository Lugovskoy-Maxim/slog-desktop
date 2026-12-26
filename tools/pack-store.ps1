[CmdletBinding(DefaultParameterSetName='Store')]
param(
    [Parameter(Mandatory, ParameterSetName='Check')][switch]$CheckOnly,
    [Parameter(Mandatory, ParameterSetName='Store')][string]$IdentityName,
    [Parameter(Mandatory, ParameterSetName='Store')][string]$Publisher,
    [Parameter(Mandatory, ParameterSetName='Store')][string]$PublisherDisplayName,
    [string]$MakeAppx = 'makeappx.exe'
)
$ErrorActionPreference = 'Stop'
Push-Location "$PSScriptRoot/.."
try {
    $stage = Join-Path $PWD "dist/store-$([guid]::NewGuid())"
    $package = Join-Path $stage 'package'
    $assets = New-Item -ItemType Directory -Path "$package/Assets" -Force
    $output = Join-Path $stage $(if ($CheckOnly) { 'Slog-check.msix' } else { 'Slog-store.msix' })
    dotnet publish src/KeyFlow -c Release -r win-x64 --self-contained true -p:SlogStore=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $package
    if ($LASTEXITCODE) { throw 'Store publish failed' }
    Copy-Item NOTICE.txt,licenses -Destination $package -Recurse
    [xml]$manifest = Get-Content installer/AppxManifest.xml -Raw -Encoding utf8
    if (!$CheckOnly) {
        $manifest.Package.Identity.Name = $IdentityName
        $manifest.Package.Identity.Publisher = $Publisher
        $manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
    }
    $manifest.Package.Identity.Version = (Get-Item "$package/Slog.exe").VersionInfo.FileVersion
    $manifest.Save("$package/AppxManifest.xml")
    Add-Type -AssemblyName System.Drawing
    $icon = [Drawing.Image]::FromFile("$PWD/src/Slog.Mac/Assets/Slog.png")
    try {
        foreach ($asset in @{ StoreLogo=50; Tile=150; Icon=44 }.GetEnumerator()) {
            $bitmap = [Drawing.Bitmap]::new($icon, [int]$asset.Value, [int]$asset.Value)
            try { $bitmap.Save((Join-Path $assets.FullName ($asset.Key+'.png')), [Drawing.Imaging.ImageFormat]::Png) }
            finally { $bitmap.Dispose() }
        }
    } finally { $icon.Dispose() }
    & $MakeAppx pack /d $package /p $output /o
    if ($LASTEXITCODE) { throw 'MakeAppx failed' }
    if ($CheckOnly) { Write-Warning 'Test identity only. Do not submit or install this file.' }
    Get-FileHash $output -Algorithm SHA256 | Format-List
} finally { Pop-Location }
