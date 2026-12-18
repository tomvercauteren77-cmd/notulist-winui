param([string]$Exe, [string]$Work, [string]$Shots, [string]$From)
# R01: reeks maken en verwijderen terwijl audio niet op schijf kan en de reddingslocatie onbeschikbaar is (testmodus)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$ErrorActionPreference = 'Stop'
Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue
New-Item -ItemType Directory "$Work\data" | Out-Null
New-Item -ItemType Directory -Force $Shots | Out-Null
'{"writer":"gemini","output":"verslag","series":{"Alfa":{"people":["An"]},"Beta":{"people":["Ben"]}},"series_current":"Alfa"}' | Set-Content -Encoding utf8 "$Work\config.json"
$env:NOTULIST_FAKE = '1'; $env:NOTULIST_CONFIG = "$Work\config.json"; $env:NOTULIST_DATA = "$Work\data"
$env:ANTHROPIC_API_KEY = $null; $env:OPENAI_API_KEY = $null
function Find-Window { for ($i = 0; $i -lt 60; $i++) { $w = $A::RootElement.FindFirst($C::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id))); if ($w) { return $w }; Start-Sleep -Milliseconds 500 }; throw "venster niet gevonden" }
function All($root) { $root.FindAll($C::Descendants, [System.Windows.Automation.Condition]::TrueCondition) }
function Find-Id($root, $id) { for ($i = 0; $i -lt 10; $i++) { $e = All $root | Where-Object { $_.Current.AutomationId -eq $id } | Select-Object -First 1; if ($e) { return $e }; Start-Sleep -Milliseconds 500 }; $null }
function Find-Like($root, $pat) { All $root | Where-Object { $_.Current.Name -like $pat } | Select-Object -First 1 }
function Find-Btn($root, $pat) { All $root | Where-Object { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' -and $_.Current.Name -like $pat } | Select-Object -First 1 }
function Click($el) { if (-not $el) { throw "element niet gevonden" }; $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Shot($n) { if (Test-Path "$PSScriptRoot\print_window.ps1") { & "$PSScriptRoot\print_window.ps1" $p.Id "$Shots\$n.png" | Out-Null } }
function Status { (Find-Id $w 'StatusText').Current.Name }
$p = Start-Process $Exe -PassThru
$A = [System.Windows.Automation.AutomationElement]; $C = [System.Windows.Automation.TreeScope]
$VP = [System.Windows.Automation.ValuePattern]::Pattern
$EC = [System.Windows.Automation.ExpandCollapsePattern]::Pattern
function Cfg { Get-Content "$Work\config.json" -Raw | ConvertFrom-Json }
function Series { ((Cfg).series.PSObject.Properties.Name | Sort-Object) -join ',' }
function Menu($pat) {
    (Find-Id $w 'SeriesMenuBtn').GetCurrentPattern($EC).Expand(); Start-Sleep 1
    $it = All $A::RootElement | Where-Object { $_.Current.Name -like $pat } | Select-Object -First 1
    if (-not $it) { throw "menu-item niet gevonden: $pat" }
    if (-not $it.Current.IsEnabled) { throw "menu-item uitgeschakeld: $pat" }
    Click $it; Start-Sleep 2
}
function TypeName($n) { [System.Windows.Automation.AutomationElement]::FocusedElement.GetCurrentPattern($VP).SetValue($n); Click (Find-Btn $w 'OK'); Start-Sleep 2 }
function Disk { $d = Get-ChildItem "$Work\data" -Directory | Select-Object -First 1; "wav op schijf: {0}, gered: {1}" -f @(Get-ChildItem "$($d.FullName)\stukken" -Filter *.wav -ErrorAction SilentlyContinue).Count, (Test-Path "$Work\gered" -PathType Container) }
$ok = @{}
try {
    $w = Find-Window; Start-Sleep 4
    Click (Find-Btn $w 'Opname starten'); Start-Sleep 2
    $md = Get-ChildItem "$Work\data" -Directory | Select-Object -First 1
    0..9 | ForEach-Object { New-Item -ItemType Directory -Force ("{0}\stukken\{1:00000}.wav.tmp" -f $md.FullName, $_) | Out-Null }
    Set-Content "$Work\gered" 'geen map: reddingslocatie onbeschikbaar'
    "1 opname loopt in $($md.Name); schijf en reddingslocatie geblokkeerd"
    Start-Sleep 8
    Click (Find-Btn $w 'Stoppen en verwerken'); Start-Sleep 1
    $dlg = All $w | Where-Object { $_.Current.Name -eq 'Stoppen en verwerken' -and $_.Current.AutomationId -match 'Primary' } | Select-Object -First 1
    Click $dlg
    for ($i = 0; $i -lt 90; $i++) { Start-Sleep 1; $s = Status; if ($s -match '^(✓ Klaar|⚠ Verwerking)') { break } }
    "2 verwerkt: $s | $(Disk)"
    $before = Series; $cur = (Cfg).series_current

    Menu 'Nieuwe reeks*'; TypeName 'Proefreeks'
    $msg = Find-Like $w '*konden ook niet elders*'
    "3 nieuwe reeks, melding: " + [bool]$msg
    Shot 'r01-nieuw'
    Click (Find-Btn $w 'Annuleren'); Start-Sleep 2
    $ok.nieuw = $msg -and (Series) -eq $before -and (Cfg).series_current -eq $cur
    "  reeksen: $(Series) (voor: $before), huidig: $((Cfg).series_current) | $(Disk) | status: $(Status)"

    Menu "Reeks *verwijderen"
    Click (Find-Btn $w 'Verwijderen'); Start-Sleep 2
    $msg = Find-Like $w '*konden ook niet elders*'
    "4 reeks verwijderen, melding: " + [bool]$msg
    Shot 'r01-verwijderen'
    Click (Find-Btn $w 'Annuleren'); Start-Sleep 2
    $ok.verwijderen = $msg -and (Series) -eq $before -and (Cfg).series_current -eq $cur
    "  reeksen: $(Series), huidig: $((Cfg).series_current) | $(Disk)"
    $ok.open = (Status) -like '*Audio niet op schijf*' -and -not $p.HasExited
    "5 vergadering nog open (audio wacht nog, app draait): $($ok.open) | status: $(Status)"

    Get-ChildItem "$($md.FullName)\stukken" -Directory -Filter *.tmp | Remove-Item
    Remove-Item "$Work\gered"
    Menu 'Nieuwe reeks*'; TypeName 'Proefreeks'
    $ok.herstel = (Series) -match 'Proefreeks' -and @(Get-ChildItem "$($md.FullName)\stukken" -Filter *.wav).Count -gt 0
    "6 na vrijgeven: reeksen $(Series), huidig $((Cfg).series_current) | $(Disk) | status: $(Status)"
    "RESULTAAT nieuw={0} verwijderen={1} open={2} herstel={3}" -f $ok.nieuw, $ok.verwijderen, $ok.open, $ok.herstel
}
finally { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
