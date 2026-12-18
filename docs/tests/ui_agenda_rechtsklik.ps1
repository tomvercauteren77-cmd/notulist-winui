param([string]$Exe, [string]$Agenda, [string]$Shot)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class M {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint f, IntPtr e);
  public struct POINT { public int X; public int Y; }
}
"@
$A = [System.Windows.Automation.AutomationElement]; $C = [System.Windows.Automation.TreeScope]; $TC = [System.Windows.Automation.Condition]::TrueCondition
$Wd = "$env:TEMP\notulist-uictx"; Remove-Item -Recurse -Force $Wd -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$Wd\data" | Out-Null
'{"writer":"gemini","output":"verslag","agenda_subpoints":true}' | Set-Content -Encoding utf8 "$Wd\config.json"
$env:NOTULIST_FAKE = '1'; $env:NOTULIST_CONFIG = "$Wd\config.json"; $env:NOTULIST_DATA = "$Wd\data"; $env:NOTULIST_DEMO = $Agenda
$p = Start-Process $Exe -PassThru
$old = New-Object M+POINT; [M]::GetCursorPos([ref]$old) | Out-Null
function All { $w.FindAll($C::Descendants, $TC) }
function List { All | Where-Object { $_.Current.AutomationId -eq 'AgendaList' } | Select-Object -First 1 }
function Rows { (List).FindAll($C::Descendants, $TC) | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' -and $_.Current.Name -notin '▶','✓','' } }
function Agenda { (Rows | ForEach-Object { $r = $_.Current.BoundingRectangle; if (-not $_.Current.IsOffscreen -and $r.X - $script:x0 -gt 30) { '>' + $_.Current.Name } else { $_.Current.Name } }) -join ' | ' }
function Status { (All | Where-Object { $_.Current.AutomationId -eq 'StatusText' } | Select-Object -First 1).Current.Name }
function RightClick($name) {
    $t = Rows | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
    $r = $t.Current.BoundingRectangle
    [M]::SetForegroundWindow($p.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    [M]::SetCursorPos([int]($r.X + 10), [int]($r.Y + $r.Height / 2)) | Out-Null; Start-Sleep -Milliseconds 150
    [M]::mouse_event(0x0008, 0, 0, 0, [IntPtr]::Zero); [M]::mouse_event(0x0010, 0, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 800
}
function Menu { $A::RootElement.FindAll($C::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem))) | Where-Object { $_.Current.ProcessId -eq $p.Id } }
function Pick($prefix) { $m = Menu | Where-Object { $_.Current.Name -like "$prefix*" } | Select-Object -First 1; "  menu: " + ((Menu | ForEach-Object { $_.Current.Name + $(if ($_.Current.IsEnabled) { '' } else { ' (uit)' }) }) -join ' / '); if ($m.Current.IsEnabled) { $m.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } else { (New-Object -ComObject WScript.Shell).SendKeys("{ESC}") }; Start-Sleep 1 }
try {
    $w = $null; for ($i = 0; $i -lt 60 -and -not $w; $i++) { Start-Sleep -Milliseconds 500; $p.Refresh(); $w = $A::RootElement.FindFirst($C::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id))) }
    Start-Sleep 6; $p.Refresh()
    $script:x0 = ((Rows | Select-Object -First 1).Current.BoundingRectangle.X)
    "1 start:      $(Agenda)"
    RightClick 'werkgroep B'; Pick 'Hoofdpunt maken'
    "2 B hoofd:    $(Agenda)"; "  status: $(Status)"
    if ($Shot -and (Test-Path "$PSScriptRoot\print_window.ps1")) { & "$PSScriptRoot\print_window.ps1" $p.Id "$Shot-1.png" | Out-Null }
    RightClick '02 Beslissingen'; Pick 'Subpunt maken'
    "3 Besl. sub:  $(Agenda)"; "  status: $(Status)"
    RightClick '01 Status'; Pick 'Hoofdpunt'; "  (eerste punt: menu gesloten met Hoofdpunt uit)"
    RightClick 'werkgroep B'; Pick 'Subpunt maken'
    "4 B sub:      $(Agenda)"; "  status: $(Status)"
    $r = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent((Rows | Where-Object { $_.Current.Name -eq 'communicatie' } | Select-Object -First 1)); while ($r -and $r.Current.ControlType.ProgrammaticName -ne 'ControlType.ListItem') { $r = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($r) }; $r.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); [M]::SetForegroundWindow($p.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300; $r.SetFocus(); Start-Sleep -Milliseconds 300
    [M]::keybd_event(0x5D, 0, 0, [IntPtr]::Zero); [M]::keybd_event(0x5D, 0, 2, [IntPtr]::Zero); Start-Sleep -Milliseconds 800
    "5 toetsenbord: " + ((Menu | ForEach-Object { $_.Current.Name + $(if ($_.Current.IsEnabled) { '' } else { ' (uit)' }) }) -join ' / ')
    Pick 'Hoofdpunt maken'; "  status: $(Status)"
} finally { [M]::SetCursorPos($old.X, $old.Y) | Out-Null; Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Remove-Item -Recurse -Force $Wd -ErrorAction SilentlyContinue }
