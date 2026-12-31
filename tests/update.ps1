# Makes the installed copy think it is old, then updates it by clicking Update, as a user would.
# It downloads the newest public release, so this checks that the version being built can still move on from here.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This test changes the whole PC. It only runs on GitHub.' }
. "$PSScriptRoot\window.ps1"
$target = "$env:ProgramFiles\Buckoff"
$old = "$env:TEMP\buckoff-old"

dotnet build "$PSScriptRoot\..\Buckoff.csproj" -c Release -r win-x64 -p:Version=1.0.0 -o $old -v q --nologo
if ($LASTEXITCODE) { throw 'Building the old version failed.' }
Copy-Item "$old\Buckoff.dll" $target -Force
[void](New-Item "$env:LOCALAPPDATA\Buckoff" -ItemType Directory -Force)
Set-Content "$env:LOCALAPPDATA\Buckoff\Settings.json" '{"CheckUpdates":false}'

try {
    Open-Buckoff "$target\Buckoff.exe"
    $first = $app.Id
    Open-Menu 'Check for updates'
    Wait-Bar '^Buckoff \d+\.\d+\.\d+ is available$' 30
    $newest = (Get-Text PromptTitle).Split(' ')[1]
    Press PromptGo 'Update'
    Check 'closes to update' ($app.WaitForExit(120000))
    $window = $null
    $script:next = $null
    Check 'opens again by itself' (Wait-For { $script:next = Get-Process Buckoff -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $first -and $_.Path -eq "$target\Buckoff.exe" } | Select-Object -First 1; $script:next } 90)
    Watch-Buckoff $script:next
    Open-Menu 'About*'
    Check "updates from inside Buckoff, to $newest" ((Get-Text PromptTitle) -eq "Buckoff $newest")
}
catch {
    Save-Failure
    throw
}
finally { Close-Buckoff }
