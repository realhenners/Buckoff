# Installs Buckoff for everyone on this PC, or removes it with -Uninstall.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$target   = Join-Path $env:ProgramFiles 'Buckoff'
$shortcut = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Buckoff.lnk'
$entry    = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Buckoff'
$exe      = Join-Path $target 'Buckoff.exe'
$shell    = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$user = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Uninstall) { $arguments += ' -Uninstall' }
    try { $admin = Start-Process $shell $arguments -Verb RunAs -Wait -PassThru }
    catch { Write-Host 'Nothing was changed: Windows needed permission, and it was declined.'; exit 1 }
    if ($admin.ExitCode -ne 0) { Write-Host 'Setup did not finish.'; exit 1 }
    if ($Uninstall) { Write-Host 'Buckoff is uninstalled.' } else { Write-Host 'Buckoff is installed. Find it in the Start menu.' }
    exit 0
}

try {
    # An open copy would lock its own files.
    $open = @(Get-Process Buckoff -ErrorAction SilentlyContinue | Where-Object Path -eq $exe)
    # Ask more than once: a copy that is still starting up misses the first request.
    for ($i = 0; $i -lt 20 -and ($open | Where-Object { -not $_.HasExited }); $i++) {
        $open | Where-Object { -not $_.HasExited } | ForEach-Object { $_.Refresh(); [void]$_.CloseMainWindow() }
        Start-Sleep -Milliseconds 500
    }
    if ($open | Where-Object { -not $_.HasExited }) { throw 'Close Buckoff, then try again.' }

    if ($Uninstall) {
        # Backups in the user's AppData are kept on purpose: they may still be needed.
        [Environment]::CurrentDirectory = $env:SystemRoot # a folder can't be deleted from inside
        if (Test-Path $shortcut) { Remove-Item $shortcut }
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        if (Test-Path $entry) { Remove-Item $entry }
        exit 0
    }

    if (-not (Test-Path (Join-Path $PSScriptRoot 'Buckoff.exe'))) { throw 'Buckoff.exe is not next to this script. Run "dotnet publish" first, then dist\setup.ps1.' }
    [void](New-Item $target -ItemType Directory -Force)
    Copy-Item (Join-Path $PSScriptRoot '*') $target -Recurse -Force

    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $target
    $link.Description = 'Uninstall apps and clear what they leave behind'
    $link.Save()

    [void](New-Item $entry -Force)
    $size = (Get-ChildItem $target -Recurse -File | Measure-Object Length -Sum).Sum / 1KB
    @{
        DisplayName     = 'Buckoff'
        Publisher       = 'Henners'
        DisplayVersion  = (Get-Item $exe).VersionInfo.FileVersion
        DisplayIcon     = $exe
        InstallLocation = $target
        InstallDate     = Get-Date -Format yyyyMMdd
        UninstallString = "`"$shell`" -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $target 'setup.ps1')`" -Uninstall"
    }.GetEnumerator() | ForEach-Object { Set-ItemProperty $entry $_.Key $_.Value }
    @{ EstimatedSize = [int][Math]::Ceiling($size); NoModify = 1; NoRepair = 1 }.GetEnumerator() |
        ForEach-Object { Set-ItemProperty $entry $_.Key $_.Value -Type DWord }
}
catch {
    Write-Host "Setup failed: $_"
    Start-Sleep 8 # this window closes by itself
    exit 1
}
