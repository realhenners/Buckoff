# Clicks through the real window with fake apps, and checks what really changed on the PC.
# Anything that needs admin rights, the mouse or the clipboard only runs on GitHub's throwaway computers.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\window.ps1"
$github = $env:GITHUB_ACTIONS -eq 'true'
[void][Win]::SetProcessDPIAware()

$local = $env:LOCALAPPDATA
$list = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
$run = 'Software\Microsoft\Windows\CurrentVersion\Run'
$marks = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
$types = 'HKCU:\Software\Classes'
$cmd = "$env:SystemRoot\System32\cmd.exe"
$settings = "$local\Buckoff\Settings.json"
$kept = "$env:TEMP\buckoff-test-settings.json"
$watched = "$local\Buckoff\Watched.json"
$keptWatched = "$env:TEMP\buckoff-test-watched.json"
$backups = "$local\Buckoff\Backups"
$chrome = "$local\Google\Chrome\User Data\Default\Extensions\$('b' * 32)"
$old = "$local\Buckoff Test Old"

function New-App($name, $values) {
    $key = "$list\Buckoff Test $name"
    [void](New-Item $key -Force)
    Set-ItemProperty $key DisplayName "Buckoff Test $name"
    foreach ($value in $values.GetEnumerator()) { Set-ItemProperty $key $value.Key $value.Value }
}
function New-Folder($path) { [void](New-Item $path -ItemType Directory -Force); Set-Content "$path\save.txt" 'my save' }
function New-Command($key, $command) { [void](New-Item $key -Force); Set-Item $key $command }
function Remove-Entry($name) { "$cmd /c reg delete `"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Buckoff Test $name`" /f" }
function Test-App($name) { Test-Path "$list\Buckoff Test $name" }
function Get-Mark($hive) { $value = (Get-Item "${hive}:\$marks" -ErrorAction SilentlyContinue); if ($value) { $state = $value.GetValue('Buckoff Test Start'); if ($state) { $state[0] } } }

function Clear-Fakes {
    foreach ($name in 'Normal', 'Stuck', 'Gone', 'One', 'Two', 'Window', 'Watched') { Remove-Item "$list\Buckoff Test $name" -Recurse -ErrorAction SilentlyContinue }
    foreach ($path in "$local\Buckoff Test Normal", "$local\Buckoff Test Stuck", $old, "$env:TEMP\Buckoff Test Window", "$local\Zebra Notes", "$local\Zebra Kept", 'HKCU:\Software\Zebra Notes', 'HKCU:\Software\Buckoff Test Normal', "$types\BuckoffTest.Old") { Remove-Item $path -Recurse -Force -ErrorAction SilentlyContinue }
    foreach ($key in "HKCU:\$run", "HKCU:\$marks") { Remove-ItemProperty $key 'Buckoff Test Start' -ErrorAction SilentlyContinue }
}

# What was here before is never touched.
$before = @(Get-ChildItem $backups -ErrorAction SilentlyContinue).Name
if (Test-Path $kept) { throw "An earlier run left your settings in $kept. Put that file back as $settings first." }
if (Test-Path $keptWatched) { throw "An earlier run left your watched installs in $keptWatched. Put that file back as $watched first." }
if (Test-Path $settings) { Copy-Item $settings $kept }
if (Test-Path $watched) { Copy-Item $watched $keptWatched }
[void](New-Item (Split-Path $settings) -ItemType Directory -Force)
Set-Content $settings '{}' # like a first start
try {
    New-Folder "$local\Buckoff Test Normal"
    New-App Normal @{ InstallLocation = "$local\Buckoff Test Normal"; UninstallString = (Remove-Entry Normal) }
    [void](New-Item 'HKCU:\Software\Buckoff Test Normal' -Force)
    Set-ItemProperty 'HKCU:\Software\Buckoff Test Normal' Setting 'mine'
    New-Folder "$local\Buckoff Test Stuck"
    New-App Stuck @{ InstallLocation = "$local\Buckoff Test Stuck"; UninstallString = "$cmd /c exit 0" }
    New-App Gone @{ InstallLocation = 'C:\Buckoff Test Gone'; UninstallString = 'C:\Buckoff Test Gone\remove.exe' }
    New-App One @{ UninstallString = (Remove-Entry One) }
    New-App Two @{ UninstallString = (Remove-Entry Two) }
    if (-not (Test-Path "HKCU:\$run")) { [void](New-Item "HKCU:\$run") } # a new PC has none
    Set-ItemProperty "HKCU:\$run" 'Buckoff Test Start' "$cmd /c rem"
    New-Folder $old
    [void](New-Item "$local\Programs" -ItemType Directory -Force) # a new PC has none, and Buckoff ignores places that aren't there
    New-Command "$types\BuckoffTest.Old\shell\open\command" "`"$local\Programs\Buckoff Test Old\old.exe`" `"%1`""
    $things = 2
    if ($github) {
        # One of each kind that needs admin rights.
        $things = 6
        [void](New-Item 'HKLM:\SOFTWARE\Buckoff Test Normal' -Force)
        New-NetFirewallRule -DisplayName 'Buckoff Test Rule' -Program "$local\Buckoff Test Normal\a.exe" | Out-Null
        sc.exe create BuckoffTest binPath= "$local\Buckoff Test Normal\service.exe" | Out-Null
        Register-ScheduledTask 'Buckoff Test Task' -Action (New-ScheduledTaskAction -Execute "$local\Buckoff Test Normal\task.exe") | Out-Null
        Set-ItemProperty "HKLM:\$run" 'Buckoff Test Start' "$cmd /c rem everyone"
        [void](New-Item "$chrome\1.0_0" -ItemType Directory -Force)
        Set-Content "$chrome\1.0_0\manifest.json" '{"name":"Buckoff Test Extension","version":"1.0","manifest_version":3}'
        Copy-Item (Split-Path $Exe) "$env:TEMP\Buckoff Test Window" -Recurse
        New-App Window @{ InstallLocation = "$env:TEMP\Buckoff Test Window"; UninstallString = "$cmd /c exit 0" }
    }
    function Get-AdminThings {
        if (-not $github) { return 0 }
        @((Test-Path 'HKLM:\SOFTWARE\Buckoff Test Normal'), [bool](Get-NetFirewallRule -DisplayName 'Buckoff Test Rule' -ErrorAction SilentlyContinue),
            (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\BuckoffTest'), [bool](Get-ScheduledTask 'Buckoff Test Task' -ErrorAction SilentlyContinue) | Where-Object { $_ }).Count
    }

    Open-Buckoff $Exe
    Wait-Bar '^Look for updates'
    Press PromptDismiss 'No thanks'
    Check 'remembers that updates were turned down' ((Get-Content $settings -Raw | ConvertFrom-Json).CheckUpdates -eq $false)
    Open-Menu 'About*'
    Check 'shows its version' ((Get-Text PromptTitle) -match '^Buckoff \d+\.\d+\.\d+$')
    Press PromptDismiss 'Close'
    Find-Text 'Buckoff Test'
    Check 'search finds the fake apps' ((Get-Text Summary) -match "^$(if ($github) { 6 } else { 5 }) of \d+ apps$")

    Click-Row List 'Buckoff Test Normal' 'Uninstall'
    Wait-Bar '^Uninstall Buckoff Test Normal\?$'
    Press PromptDismiss 'Keep it'
    Check 'keeps an app when told to' (Test-App Normal)
    Click-Row List 'Buckoff Test Normal' 'Uninstall'
    Press PromptGo 'Uninstall'
    Wait-Bar 'behind'
    Check 'runs an uninstaller and finds what it left' (-not (Test-App Normal) -and (Get-Text PromptTitle) -match "left $things things behind")
    Check 'ticks nothing by itself' ((Get-Text PromptGo) -eq 'Remove' -and -not (Get-Part PromptGo).Current.IsEnabled)
    Set-Tick "Folder $local\Buckoff Test Normal"
    Press PromptGo 'Remove 1'
    Wait-Bar '^Removed 1 thing$'
    Check 'removes only what was ticked' (-not (Test-Path "$local\Buckoff Test Normal") -and (Test-Path 'HKCU:\Software\Buckoff Test Normal') -and (Get-AdminThings) -eq $things - 2)
    Press PromptDismiss 'Back to apps'

    Open-Menu 'Backups'
    Click-Row BackupList "$((Get-Rows BackupList | Where-Object { $_.Current.Name -like 'Buckoff Test Normal*' })[0].Current.Name)" 'Open'
    Press PromptGo 'Restore'
    Wait-Bar '^Restored'
    Check 'puts a folder back' ((Get-Content "$local\Buckoff Test Normal\save.txt") -eq 'my save')
    Press PromptDismiss 'Back to apps'

    # Again from the start, taking everything this time.
    New-App Normal @{ InstallLocation = "$local\Buckoff Test Normal"; UninstallString = (Remove-Entry Normal) }
    Close-Buckoff
    Open-Buckoff $Exe
    Check 'does not ask about updates twice' (-not (Get-Text PromptTitle) -or (Get-Text PromptTitle) -notmatch 'updates')
    Find-Text 'Buckoff Test'
    Click-Row List 'Buckoff Test Normal' 'Uninstall'
    Press PromptGo 'Uninstall'
    Wait-Bar 'behind'
    Press PromptExtra 'Select all'
    Press PromptGo 'Select all'
    Press PromptGo "Remove $things"
    Wait-Bar '^Removed|^Couldn' 90
    Check 'removes every kind of leftover' ((Get-Text PromptTitle) -eq "Removed $things things" -and -not (Test-Path "$local\Buckoff Test Normal") -and -not (Test-Path 'HKCU:\Software\Buckoff Test Normal') -and (Get-AdminThings) -eq 0)
    Press PromptGo 'Backups'
    Click-Row BackupList "$((Get-Rows BackupList | Where-Object { $_.Current.Name -like 'Buckoff Test Normal*' })[0].Current.Name)" 'Open'
    Press PromptGo 'Restore'
    Wait-Bar '^Restored|^Couldn' 90
    Check 'puts every kind back' ((Get-Text PromptTitle) -like 'Restored*' -and (Test-Path "$local\Buckoff Test Normal\save.txt") -and (Get-ItemProperty 'HKCU:\Software\Buckoff Test Normal').Setting -eq 'mine' -and ($things -eq 2 -or (Get-AdminThings) -ge 3))
    Press PromptDismiss 'Back to apps'

    Click-Row List 'Buckoff Test Stuck' 'Uninstall'
    Press PromptGo 'Uninstall'
    Wait-Bar 'still installed$'
    Press PromptExtra 'Force uninstall'
    Press PromptGo 'Show me'
    Wait-Bar '^Found 2 things'
    Press PromptExtra 'Select all'
    Press PromptGo 'Select all'
    Press PromptGo 'Remove 2'
    Wait-Bar '^Removed 2 things$'
    Check 'force uninstalls an app whose uninstaller does nothing' (-not (Test-App Stuck) -and -not (Test-Path "$local\Buckoff Test Stuck"))
    Press PromptDismiss 'Close'

    Click-Row List 'Buckoff Test Gone' 'Clear entry'
    Press PromptGo 'Clear entry'
    Check 'clears a broken entry' (Wait-For { -not (Test-App Gone) })
    Wait-Bar 'is uninstalled$|behind'
    Press PromptDismiss 'Close'

    [void](Select-Row List 'Buckoff Test One')
    [void](Select-Row List 'Buckoff Test Two' -Add)
    Press PromptGo 'Uninstall 2'
    Press PromptGo 'Uninstall 2'
    Wait-Bar '^Uninstalled 2 of 2 apps$'
    Check 'uninstalls two apps in a row' (-not (Test-App One) -and -not (Test-App Two))
    Press PromptDismiss 'Close'

    # The "setup" only prints a name. What an install would add is added here, under names that have nothing to do with the app's.
    New-Folder "$local\Zebra Kept"
    Open-Menu 'Watch an install'
    Choose-File "$env:SystemRoot\System32\whoami.exe"
    Wait-Bar '^Watching whoami.exe$' 30
    Press PromptGo 'Done'
    Wait-Bar '^No new app yet$' 30
    New-Folder "$local\Zebra Notes"
    [void](New-Item 'HKCU:\Software\Zebra Notes\Inside' -Force)
    New-App Watched @{ UninstallString = (Remove-Entry Watched) }
    Press PromptGo 'Check again'
    Wait-Bar '^Recorded .*Buckoff Test Watched' 30
    Check 'records what an install adds' ((Get-Content $watched -Raw) -match 'Zebra Notes' -and (Get-Content $watched -Raw) -notmatch 'Zebra Kept')
    Press PromptDismiss 'Close'
    Click-Row List 'Buckoff Test Watched' 'Uninstall'
    Press PromptGo 'Uninstall'
    Wait-Bar 'behind'
    $rows = @(Get-Rows LeftoverList | ForEach-Object { $_.Current.Name })
    Check 'lists it after uninstalling, and nothing older' ($rows -contains "Folder $local\Zebra Notes" -and $rows -contains 'Registry key HKCU\Software\Zebra Notes' -and -not ($rows -match 'Inside|Zebra Kept'))
    Check 'still ticks nothing by itself' ((Get-Text PromptGo) -eq 'Remove')
    Set-Tick "Folder $local\Zebra Notes"
    Set-Tick 'Registry key HKCU\Software\Zebra Notes'
    Press PromptGo 'Remove 2'
    Wait-Bar '^Removed 2 things$'
    Check 'removes what the install added' (-not (Test-Path "$local\Zebra Notes") -and -not (Test-Path 'HKCU:\Software\Zebra Notes') -and (Test-Path "$local\Zebra Kept"))
    Press PromptDismiss ($(if ((Get-Text PromptDismiss) -eq 'Close') { 'Close' } else { 'Back to apps' }))

    Open-Menu 'Startup apps'
    Wait-Bar 'startup apps? (is|are) on$'
    foreach ($hive in @('HKCU') + @(if ($github) { 'HKLM' })) {
        # The two have the same name, so go by who it starts for.
        $who = @{ HKCU = 'Just you'; HKLM = 'Everyone' }[$hive]
        foreach ($step in @('Turn off', 3), @('Turn on', 2)) {
            $row = Get-Rows ToolList | Where-Object { (Get-Cells $_) -like "Buckoff Test Start*$who*" } | Select-Object -First 1
            if (-not $row) { [void](Select-Row ToolList "Buckoff Test Start, $(if ($step[0] -eq 'Turn off') { 'On' } else { 'Off' })"); $row = Get-Rows ToolList | Where-Object { (Get-Cells $_) -like "Buckoff Test Start*$who*" } | Select-Object -First 1 }
            $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 300
            Click ($row.FindFirst('Descendants', (Where-Is $ui::NameProperty $step[0])))
            Check "startup, $($who.ToLower()): $($step[0].ToLower())" (Wait-For { (Get-Mark $hive) -eq $step[1] })
            Start-Sleep 1
        }
    }
    Press PromptDismiss 'Back to apps'

    Open-Menu 'Old leftovers'
    Wait-Bar '^Old apps left' 90
    Set-Tick "Folder $old"
    Set-Tick 'File association HKCU\Software\Classes\BuckoffTest.Old'
    Press PromptGo 'Remove 2'
    Wait-Bar '^Removed 2 things$' 90
    Check 'finds and removes old leftovers' (-not (Test-Path $old) -and -not (Test-Path "$types\BuckoffTest.Old"))
    Press PromptDismiss ($(if ((Get-Text PromptDismiss) -eq 'Close') { 'Close' } else { 'Back to apps' }))

    if ($github) {
        Open-Menu 'Browser extensions'
        Wait-Bar '^\d+ browser extensions?$'
        Click-Row ToolList 'Buckoff Test Extension, 1.0' 'Remove'
        Press PromptGo 'Copy and open'
        Check 'copies the address of an extension''s page' (Wait-For { (Get-Clipboard) -eq "chrome://extensions/?id=$('b' * 32)" } 10)
        Get-Process chrome -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Press PromptDismiss 'Back to apps'

        Open-Menu 'Check for updates'
        Wait-Bar 'up to date$|is available$'
        'ok: checks for updates'
        Press PromptDismiss ($(if ((Get-Text PromptDismiss) -eq 'Close') { 'Close' } else { 'Later' }))

        $other = Start-Process "$env:TEMP\Buckoff Test Window\Buckoff.exe" -PassThru
        try {
            [void](Wait-For { $other.Refresh(); $other.MainWindowHandle -ne 0 })
            Start-Sleep 3
            # On top of everything, one above the other, because GitHub's screen is small.
            [void][Win]::SetWindowPos($app.MainWindowHandle, [IntPtr](-1), 0, 0, 900, 460, 0)
            [void][Win]::SetWindowPos($other.MainWindowHandle, [IntPtr](-1), 0, 465, 900, 460, 0)
            Start-Sleep 1
            $from = (Get-Part AimButton).Current.BoundingRectangle
            $x = [int]($from.X + $from.Width / 2); $y = [int]($from.Y + $from.Height / 2)
            if ([Win]::At($x, $y) -ne $app.Id -or [Win]::At(400, 560) -ne $other.Id) { throw 'The windows are not where the crosshair test needs them.' }
            [void][Win]::SetCursorPos($x, $y); Start-Sleep -Milliseconds 200
            [Win]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 200
            foreach ($i in 1..10) { [void][Win]::SetCursorPos([int]($x + (400 - $x) * $i / 10), [int]($y + (560 - $y) * $i / 10)); Start-Sleep -Milliseconds 50 }
            Wait-Bar '^Buckoff Test Window$' 5
            [Win]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
            Wait-Bar '^Uninstall Buckoff Test Window\?$' 5
            'ok: the crosshair finds the app behind a window'
        }
        finally { Stop-Process -Id $other.Id -ErrorAction SilentlyContinue }
    }
    'Every step passed.'
}
catch {
    Save-Failure
    throw
}
finally {
    Close-Buckoff
    Clear-Fakes
    Get-ChildItem $backups -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin $before -and $_.Name -match '^(Buckoff Test|Old apps) ' } | Remove-Item -Recurse
    if (Test-Path $kept) { Move-Item $kept $settings -Force } else { Remove-Item $settings -ErrorAction SilentlyContinue }
    if (Test-Path $keptWatched) { Move-Item $keptWatched $watched -Force } else { Remove-Item $watched -ErrorAction SilentlyContinue }
}
