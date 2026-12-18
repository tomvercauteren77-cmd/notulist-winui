param([string]$Exe, [string]$Agenda, [string]$Shot)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]; $C = [System.Windows.Automation.TreeScope]
$TP = [System.Windows.Automation.TogglePattern]::Pattern
$Wd = "$env:TEMP\notulist-uilvl"; Remove-Item -Recurse -Force $Wd -ErrorAction SilentlyContinue; New-Item -ItemType Directory "$Wd\data" | Out-Null
'{"writer":"gemini","output":"verslag"}' | Set-Content -Encoding utf8 "$Wd\config.json"
$env:NOTULIST_FAKE = '1'; $env:NOTULIST_CONFIG = "$Wd\config.json"; $env:NOTULIST_DATA = "$Wd\data"; $env:NOTULIST_DEMO = $Agenda
$p = Start-Process $Exe -PassThru
function All { $w.FindAll($C::Descendants, [System.Windows.Automation.Condition]::TrueCondition) }
function Agenda { $list = All | Where-Object { $_.Current.AutomationId -eq 'AgendaList' } | Select-Object -First 1; ($list.FindAll($C::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' -and $_.Current.Name -notin '▶','✓','' } | ForEach-Object { $_.Current.Name }) -join ' | ' }
function Box { All | Where-Object { $_.Current.AutomationId -eq 'AgendaSubCheck' } | Select-Object -First 1 }
function State { (Box).GetCurrentPattern($TP).Current.ToggleState }
function Status { (All | Where-Object { $_.Current.AutomationId -eq 'StatusText' } | Select-Object -First 1).Current.Name }
function Notes { (All | Where-Object { $_.Current.AutomationId -eq 'NotesBox' } | Select-Object -First 1).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -replace "`r", ' / ' }
try {
    $w = $null; for ($i = 0; $i -lt 60 -and -not $w; $i++) { Start-Sleep -Milliseconds 500; $w = $A::RootElement.FindFirst($C::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id))) }
    Start-Sleep 6
    "vinkje: $(State) (actief: $((Box).Current.IsEnabled))"
    "lijst:  $(Agenda)"
    "status: $(Status)"
    "notities: $(Notes)"
    if ($Shot) { if (Test-Path "$PSScriptRoot\print_window.ps1") { & "$PSScriptRoot\print_window.ps1" $p.Id "$Shot-1.png" | Out-Null } }
    (Box).GetCurrentPattern($TP).Toggle(); Start-Sleep 2
    "na klik: vinkje $(State)"
    "lijst:  $(Agenda)"
    "status: $(Status)"
    if ($Shot) { if (Test-Path "$PSScriptRoot\print_window.ps1") { & "$PSScriptRoot\print_window.ps1" $p.Id "$Shot-2.png" | Out-Null } }
    "bewaard: " + ((Get-Content "$Wd\config.json" -Raw | ConvertFrom-Json).agenda_subpoints)
} finally { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Remove-Item -Recurse -Force $Wd -ErrorAction SilentlyContinue }
