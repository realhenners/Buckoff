# Finds and clicks things in Buckoff's window by name, the way a screen reader does. Used by the other tests.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Win {
    public struct Rect { public int L, T, R, B; }
    public struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr d, uint f);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    public static uint At(int x, int y) { uint o; GetWindowThreadProcessId(WindowFromPoint(new Point { X = x, Y = y }), out o); return o; }
    public static void Shot(IntPtr h, string file) {
        Rect r; GetWindowRect(h, out r);
        using (var b = new Bitmap(r.R - r.L, r.B - r.T)) {
            using (var g = Graphics.FromImage(b)) { var d = g.GetHdc(); PrintWindow(h, d, 2); g.ReleaseHdc(d); }
            b.Save(file);
        }
    }
}
'@
$ui = [Windows.Automation.AutomationElement]
$kinds = [Windows.Automation.ControlType]

function Check($what, $ok) { if (-not $ok) { throw "FAILED: $what. The bar says: $(Get-Bar)" }; "ok: $what" }
function Wait-For($test, $seconds = 30) {
    for ($i = 0; $i -lt $seconds * 5; $i++) { if (& $test) { return $true }; Start-Sleep -Milliseconds 200 }
    $false
}
function Where-Is($property, $value) { New-Object Windows.Automation.PropertyCondition($property, $value) }
function Get-Part($id) { $script:window.FindFirst('Descendants', (Where-Is $ui::AutomationIdProperty $id)) }
function Get-Text($id) { $part = Get-Part $id; if ($part) { $part.Current.Name } else { '' } }
function Get-Bar { if ($script:window) { "$(Get-Text PromptTitle) | $(Get-Text PromptText) | $(Get-Text PromptExtra) / $(Get-Text PromptDismiss) / $(Get-Text PromptGo)" } }

function Open-Buckoff($file) {
    if (Get-Process Buckoff -ErrorAction SilentlyContinue) { throw 'Close Buckoff first.' }
    $script:app = Start-Process $file -PassThru
    Watch-Buckoff $script:app
}
function Watch-Buckoff($process) {
    $script:app = $process
    if (-not (Wait-For { $process.Refresh(); $process.MainWindowHandle -ne 0 })) { throw 'Buckoff never opened a window.' }
    $script:window = $ui::FromHandle($process.MainWindowHandle)
    if (-not (Wait-For { (Get-Text Summary) -match '^\d' } 60)) { throw 'The list of apps never loaded.' }
}
function Close-Buckoff {
    if ($script:app -and -not $script:app.HasExited) {
        [void]$script:app.CloseMainWindow()
        if (-not $script:app.WaitForExit(5000)) { Stop-Process -Id $script:app.Id }
    }
    $script:window = $null
}

# GitHub keeps this picture when a test fails.
function Save-Failure {
    if ($script:window -and -not $script:app.HasExited) { [Win]::Shot($script:app.MainWindowHandle, "$(if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { $env:TEMP })\buckoff-test-failed.png") }
}

function Click($part) {
    if (-not $part) { throw "Nothing to click. The bar says: $(Get-Bar)" }
    if (-not (Wait-For { $part.Current.IsEnabled } 5)) { throw "$($part.Current.Name) is switched off." }
    $part.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 350
}
# Presses a button in the bar at the bottom, but only if it says what it should.
function Press($id, $name) {
    if (-not (Wait-For { (Get-Text $id) -eq $name } 10)) { throw "The button says '$(Get-Text $id)', not '$name'. The bar says: $(Get-Bar)" }
    Click (Get-Part $id)
}
function Wait-Bar($pattern, $seconds = 15) {
    if (-not (Wait-For { (Get-Text PromptTitle) -match $pattern } $seconds)) { throw "Waited for '$pattern'. The bar says: $(Get-Bar)" }
}
function Open-Menu($name) {
    Click (Get-Part MenuButton)
    $script:item = $null
    $found = Wait-For {
        foreach ($popup in $ui::RootElement.FindAll('Children', (Where-Is $ui::ProcessIdProperty $script:app.Id))) {
            foreach ($line in $popup.FindAll('Descendants', (Where-Is $ui::ControlTypeProperty $kinds::MenuItem))) {
                if (($line.Current.Name -replace '_') -like $name) { $script:item = $line }
            }
        }
        $script:item
    } 5
    if (-not $found) { throw "No '$name' in the menu." }
    Click $script:item
}
# Fills in Windows' own window for opening a file. It doesn't offer screen readers' clicks here, so it gets plain messages.
function Choose-File($path) {
    function Get-Piece($id, $class) { $script:window.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition((Where-Is $ui::AutomationIdProperty $id), (Where-Is $ui::ClassNameProperty $class)))) }
    if (-not (Wait-For { (Get-Piece '1148' 'Edit') -and (Get-Piece '1' 'Button') } 15)) { throw 'The window for choosing a file never opened.' }
    [void][Win]::SendMessage([IntPtr](Get-Piece '1148' 'Edit').Current.NativeWindowHandle, 0xC, [IntPtr]::Zero, $path) # WM_SETTEXT
    [void][Win]::PostMessage([IntPtr](Get-Piece '1' 'Button').Current.NativeWindowHandle, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) # BM_CLICK
}
function Find-Text($text) {
    (Get-Part Search).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text)
    Start-Sleep -Milliseconds 400
}
function Get-Rows($list) { @((Get-Part $list).FindAll('Children', (Where-Is $ui::ControlTypeProperty $kinds::DataItem))) }
function Get-Cells($row) { @($row.FindAll('Descendants', (Where-Is $ui::ControlTypeProperty $kinds::Text)) | ForEach-Object { $_.Current.Name }) -join ' ; ' }
# Scrolls to a row by its name, which may be off screen.
function Select-Row($list, $name, [switch]$Add) {
    $row = $null
    if (-not (Wait-For { $script:hit = (Get-Part $list).GetCurrentPattern([Windows.Automation.ItemContainerPattern]::Pattern).FindItemByProperty($null, $ui::NameProperty, $name); $script:hit } 10)) { throw "No row '$name' in $list." }
    $row = $script:hit
    try { $row.GetCurrentPattern([Windows.Automation.VirtualizedItemPattern]::Pattern).Realize() } catch { }
    $row.GetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
    $select = $row.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
    if ($Add) { $select.AddToSelection() } else { $select.Select() }
    Start-Sleep -Milliseconds 300
    $row
}
function Click-Row($list, $name, $button) { Click ((Select-Row $list $name).FindFirst('Descendants', (Where-Is $ui::NameProperty $button))) }
function Set-Tick($name) {
    $box = (Select-Row LeftoverList $name).FindFirst('Descendants', (Where-Is $ui::ControlTypeProperty $kinds::CheckBox))
    $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 200
}
