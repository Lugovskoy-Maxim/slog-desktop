[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [string]$SignTool = 'signtool.exe'
)
$ErrorActionPreference = 'Stop'
$certificate = Get-Item "Cert:\CurrentUser\My\$Thumbprint"
if (!$certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date)) {
    throw 'A valid code signing certificate with a private key is required.'
}
function Invoke-BuildStep($Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed ($LASTEXITCODE)" }
}
function Set-ReleaseSignature($File) {
    Invoke-BuildStep $SignTool @('sign','/sha1',$Thumbprint,'/fd','SHA256','/tr','http://timestamp.digicert.com','/td','SHA256',$File)
    Invoke-BuildStep $SignTool @('verify','/pa','/all','/v',$File)
    $signature = Get-AuthenticodeSignature -LiteralPath $File
    if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint) {
        throw "Unexpected signature on $File"
    }
}
Push-Location "$PSScriptRoot/.."
try {
    $stage = Join-Path $PWD "dist/release-$([guid]::NewGuid())"
    $publish = Join-Path $stage 'publish'
    $msi = Join-Path $stage 'Slog-Setup-x64.msi'
    Invoke-BuildStep dotnet @('publish','src/KeyFlow','-c','Release','-r','win-x64','--self-contained','true',
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:DebugType=None','-o',$publish)
    Set-ReleaseSignature "$publish/Slog.exe"
    Invoke-BuildStep wix @('build','installer/Slog.wxs','-arch','x64','-d',"ProjectRoot=$PWD",'-d',"PublishDir=$publish",'-o',$msi)
    Set-ReleaseSignature $msi
    & "$PSScriptRoot/check-windows-package.ps1" -Msi $msi -Exe "$publish/Slog.exe"
    Get-FileHash $msi -Algorithm SHA256 | Format-List
} finally {
    Pop-Location
}
