[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][string]$Exe
)
$ErrorActionPreference = 'Stop'
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase((Resolve-Path -LiteralPath $Msi).Path, 0)
$binary = Get-Item -LiteralPath $Exe

function Assert-MsiRow([string]$Query, [string[]]$Expected) {
    $view = $database.OpenView($Query)
    try {
        $view.Execute()
        $row = $view.Fetch()
        if (!$row) { throw "Missing MSI row for $Query" }
        for ($i = 0; $i -lt $Expected.Count; $i++) {
            $value = $row.StringData($i + 1)
            if ($value -cne $Expected[$i]) {
                throw "MSI column $($i + 1) expected '$($Expected[$i])', found '$value' for $Query"
            }
        }
        if ($view.Fetch()) { throw "Ambiguous MSI rows for $Query" }
    } finally { $view.Close() }
}

# Check the actual MSI tables. Checking the WiX source alone misses packaging errors.
Assert-MsiRow "SELECT Directory_Parent, DefaultDir FROM Directory WHERE Directory='UserPrograms'" @('LocalAppDataFolder','Programs')
Assert-MsiRow "SELECT Directory_Parent, DefaultDir FROM Directory WHERE Directory='InstallFolder'" @('UserPrograms','Slog')
Assert-MsiRow "SELECT Directory_ FROM Component WHERE Component='Application'" @('InstallFolder')
Assert-MsiRow "SELECT Component_, FileName, FileSize, Version FROM File WHERE File='SlogExe'" @(
    'Application','Slog.exe',"$($binary.Length)",$binary.VersionInfo.FileVersion)
Assert-MsiRow "SELECT Value FROM Property WHERE Property='ProductVersion'" @(([version]$binary.VersionInfo.FileVersion).ToString(3))
Assert-MsiRow "SELECT Value FROM Property WHERE Property='UpgradeCode'" @('{4FA99D57-7CF8-4B44-9C54-6A7037DF3701}')
Assert-MsiRow "SELECT Target, WkDir FROM Shortcut WHERE Shortcut='SlogShortcut'" @('[#SlogExe]','InstallFolder')
Assert-MsiRow 'SELECT Root, `Key`, Value FROM Registry WHERE Component_=''Startup'' AND Name=''Slog''' @(
    '1','Software\Microsoft\Windows\CurrentVersion\Run','"[#SlogExe]" --background')
Write-Host "Verified MSI $($binary.VersionInfo.FileVersion), per-user path, shortcut and autostart."
