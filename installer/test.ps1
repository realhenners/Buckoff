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

Check 'uninstalls' ((Run "$target\Uninstall.exe" '/S' $target) -eq 0)
Check 'leaves nothing behind' ((Wait-For { -not (Test-Path $target) }) -and (Test-Tidy) -and -not (Test-Path $link) -and -not (Test-Path $entry))
