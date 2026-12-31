# Installs, updates and uninstalls the real thing, so it only runs on GitHub's throwaway computers.
param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test changes the whole PC. It only runs on GitHub.' }
$target = "$env:ProgramFiles\Buckoff"
$exe = "$target\Buckoff.exe"
$link = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Buckoff.lnk"
$entry = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Buckoff'

function Check($what, $ok) { if (-not $ok) { throw "FAILED: $what" }; "ok: $what" }
function Run($file, $arguments, $from = $PWD) {
    $p = Start-Process $file $arguments -WorkingDirectory $from -PassThru
    if (-not $p.WaitForExit(120000)) { $p.Kill(); throw "$file $arguments never finished." }
    $p.ExitCode
}
function Wait-For($test) { for ($i = 0; $i -lt 60 -and -not (& $test); $i++) { Start-Sleep -Milliseconds 500 }; [bool](& $test) }
function Get-Open { Get-Process Buckoff -ErrorAction SilentlyContinue | Where-Object Path -eq $exe }
function Test-Tidy { -not (Test-Path "$target.new") -and -not (Test-Path "$target.old") }

Check 'installs' ((Run $Setup '/S') -eq 0)
Check 'adds the app, shortcut and list entry' ((Test-Path $exe) -and (Test-Path $link) -and (Test-Path $entry))
Check 'lists the right version' ((Get-ItemProperty $entry).DisplayVersion -like "$((Get-Item $exe).VersionInfo.FileVersion)*")
$files = @(Get-ChildItem $target -Recurse -File).Count

# The admin half of a removal. Three rules share a name, and only the two chosen ones may go.
$rules = '{B0C0FF00-0000-0000-0000-000000000001}', "TCP Query User{B0C0FF00-0000-0000-0000-000000000002}C:\it's gone\a.exe", "UDP Query User{B0C0FF00-0000-0000-0000-000000000003}C:\it's gone\a.exe"
$rules | ForEach-Object { New-NetFirewallRule -Name $_ -DisplayName 'Buckoff test' -Program 'C:\gone\a.exe' | Out-Null }
$run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
Set-ItemProperty $run 'Buckoff test' 'C:\gone\a.exe'
function Get-Rules { @(Get-NetFirewallRule -DisplayName 'Buckoff test' -ErrorAction SilentlyContinue).Name }
function Remove-Items($items) {
    ConvertTo-Json @($items) -Compress | Set-Content "$env:TEMP\job.json" -Encoding Unicode
    Run $exe "--remove `"$env:TEMP\job.json`""
}
Check 'removes two firewall rules and a startup entry' ((Remove-Items @(@('Firewall rule', $rules[1]), @('Firewall rule', $rules[2]), @('Startup entry', 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Buckoff test'))) -eq 0)
Check 'left the rule with the same name' ((Get-Rules) -eq $rules[0] -and @(Get-Rules).Count -eq 1)
Check 'startup entry is gone' ((Get-Item $run).GetValueNames() -notcontains 'Buckoff test')
Check 'says when a rule was not there' ((Remove-Items @(, @('Firewall rule', $rules[1]))) -eq 1)
Remove-NetFirewallRule -Name $rules[0]

$app = Start-Process $exe -PassThru
Check 'opens a window' (Wait-For { $app.Refresh(); $app.MainWindowHandle -ne 0 })
Set-Content "$target\stale.txt" 'from an older version'
# From the installed folder, because that's where Buckoff starts it.
Check 'updates over an open copy' ((Run $Setup '/S /open' $target) -eq 0)
Check 'closed the old copy' $app.HasExited
Check 'removed files the new version does not have' (-not (Test-Path "$target\stale.txt"))
Check 'opens again after updating' (Wait-For { Get-Open })
Get-Open | Stop-Process -Force
Start-Sleep 2

$held = [IO.File]::Open("$target\Buckoff.dll", 'Open', 'Read', 'None')
try { Check 'reports an update that was blocked' ((Run $Setup '/S') -eq 1) } finally { $held.Close() }
Check 'kept the old copy whole' ((@(Get-ChildItem $target -Recurse -File).Count -eq $files) -and (Test-Tidy))

# Windows PowerShell, because it comes with what's needed to click things.
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File "$PSScriptRoot\..\tests\update.ps1"
if ($LASTEXITCODE) { throw 'FAILED: updating from inside Buckoff' }

Check 'uninstalls' ((Run "$target\Uninstall.exe" '/S' $target) -eq 0)
Check 'leaves nothing behind' ((Wait-For { -not (Test-Path $target) }) -and (Test-Tidy) -and -not (Test-Path $link) -and -not (Test-Path $entry))
