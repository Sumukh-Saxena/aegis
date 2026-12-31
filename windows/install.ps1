<#
.SYNOPSIS
    Installs or uninstalls Aegis for the current Windows user (no administrator rights required).
.DESCRIPTION
    Creates/removes a Start Menu shortcut and optional Windows startup entry under
    HKCU\Software\Microsoft\Windows\CurrentVersion\Run. Never touches %AppData%\Aegis user data
    unless -PurgeData is explicitly specified.
#>
param(
    [switch]$Uninstall,
    [switch]$AutoStart,
    [switch]$BackgroundStart,
    [switch]$PurgeData
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'bin\Aegis.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'AegisPersonalSecretary'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Aegis.lnk'

if ($Uninstall) {
    Remove-ItemProperty -Path $runKey -Name $runName -ErrorAction SilentlyContinue
    if (Test-Path $startMenu) { Remove-Item $startMenu -Force }
    Write-Output 'Removed Aegis Start Menu shortcut and auto-start entry.'
    if ($PurgeData) {
        $data = Join-Path $env:APPDATA 'Aegis'
        if (Test-Path $data) {
            Remove-Item $data -Recurse -Force
            Write-Output "Purged user data at $data."
        }
    } else {
        Write-Output 'User data in %APPDATA%\Aegis was preserved.'
    }
    exit 0
}

if (!(Test-Path $exe)) {
    throw "Aegis.exe not found at $exe. Run .\windows\build.ps1 first."
}

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($startMenu)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = (Split-Path $exe -Parent)
$shortcut.Description = 'Aegis — offline-first personal secretary'
$shortcut.Save()
Write-Output "Created Start Menu shortcut: $startMenu"

if ($AutoStart) {
    $cmd = if ($BackgroundStart) { "`"$exe`" --background" } else { "`"$exe`"" }
    Set-ItemProperty -Path $runKey -Name $runName -Value $cmd
    Write-Output "Enabled login auto-start: $cmd"
} else {
    Write-Output 'Auto-start not enabled (pass -AutoStart [-BackgroundStart] to enable).'
}
