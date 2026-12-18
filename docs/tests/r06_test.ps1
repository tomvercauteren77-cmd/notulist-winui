param([string]$Pkg, [string]$Installer, [string]$Work)
# R06: onderbroken installatie. Pakket = uitgepakte zip; het installatiescript wordt vervangen door de te testen versie.
$ErrorActionPreference = 'Stop'
if (Test-Path $Work) { Remove-Item -Recurse -Force $Work }
New-Item -ItemType Directory $Work | Out-Null
$good = "$Work\pkg"; Copy-Item $Pkg $good -Recurse; Copy-Item $Installer "$good\install.ps1" -Force
$bad = "$Work\pkgbad"; Copy-Item $good $bad -Recurse
[IO.File]::WriteAllBytes("$bad\app\Notulist.exe", [byte[]](1..64))          # Windows weigert dit te starten
$broken = "$Work\pkgbroken"; Copy-Item $good $broken -Recurse
$lockFile = Get-ChildItem "$broken\app" -Filter *.dll | Select-Object -First 1   # vergrendeld bestand: kopiëren faalt
$dir = "$Work\Notulist"
$env:NOTULIST_CONFIG = "$Work\config.json"; $env:NOTULIST_DATA = "$Work\data"
function Install($p, [switch]$Start) {
    $ErrorActionPreference = 'Continue'
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$p\install.ps1", '-InstallDir', $dir, '-NoShortcuts', '-NoKey')
    if ($Start) { $a += '-Start' }
    $out = "`n`n`n" | & powershell.exe @a 2>&1 | Out-String
    ($out -split "`r?`n" | Where-Object { $_ -match 'Onderbroken|Kopi|gebruik|Exception|fout|teruggezet|onvolledig|mislukt|Klaar|start niet|kan niet' } | Select-Object -First 3) -join ' / '
}
function Mark($d, $t) { Set-Content -Encoding utf8 "$d\merk.txt" $t }
function MarkOf($d) { if (Test-Path "$d\merk.txt") { (Get-Content "$d\merk.txt").Trim() } elseif (Test-Path "$d\Notulist.exe") { 'nieuw' } elseif (Test-Path $d) { 'zonder exe' } else { 'weg' } }
function State { "map={0} | vorige={1} | mislukt={2}" -f (MarkOf $dir), (MarkOf "$dir.vorige"), (MarkOf "$dir.mislukt") }

"== A1: onderbroken na hernoemen naar .vorige, nieuwe installatie lukt"
Install $good | Out-Null; Mark $dir 'werkend'
Rename-Item $dir (Split-Path -Leaf "$dir.vorige"); New-Item -ItemType Directory "$dir.nieuw" | Out-Null
"voor:  " + (State)
"inst:  " + (Install $good)
"na:    " + (State)
$a1 = (MarkOf $dir) -eq 'nieuw' -and (MarkOf "$dir.vorige") -eq 'werkend'

"== A2: zelfde onderbreking, volgende poging mislukt (onvolledig pakket)"
Remove-Item -Recurse -Force $dir; Rename-Item "$dir.vorige" (Split-Path -Leaf $dir)   # terug naar: map=werkend
Rename-Item $dir (Split-Path -Leaf "$dir.vorige")
"voor:  " + (State)
$lk = [IO.File]::Open($lockFile.FullName, 'Open', 'Read', 'None')
"inst:  " + (Install $broken)
$lk.Close()
"na:    " + (State)
$a2 = (MarkOf $dir) -eq 'werkend'

"== B1: nieuwe versie nooit bevestigd (.vorige staat nog), opnieuw installeren"
Mark $dir 'onbevestigd'; Copy-Item $dir "$dir.vorige" -Recurse; Mark "$dir.vorige" 'werkend'
"voor:  " + (State)
"inst:  " + (Install $good)
"na:    " + (State)
$b1 = (MarkOf $dir) -eq 'nieuw' -and (MarkOf "$dir.vorige") -eq 'werkend'

"== B2: daarna een versie die niet start (-Start): terug naar de laatst werkende"
"voor:  " + (State)
"inst:  " + (Install $bad -Start)
"na:    " + (State)
Start-Sleep 2
Get-Process Notulist -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir\*" } | ForEach-Object { "gestart na terugzetten: $($_.Id)"; Stop-Process $_ }
$b2 = (MarkOf $dir) -eq 'werkend'

"RESULTAAT A1={0} A2={1} B1={2} B2={3}" -f $a1, $a2, $b1, $b2
