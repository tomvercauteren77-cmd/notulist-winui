<#
  Notulist (WinUI) installeren op deze laptop. Geen Python of .NET nodig: alles zit in de map app\.
    install.cmd                  dubbelklik (installeren of bijwerken)
    install.ps1 -Uninstall       verwijderen (vergaderingen in Documenten\Notulist blijven staan)
  Opties voor tests: -InstallDir <map>  -NoShortcuts  -NoKey
  Update vanuit Notulist zelf: -WaitPid <proces> (wachten tot Notulist gesloten is)  -Start (daarna Notulist starten)
#>
param(
    [switch]$Uninstall,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Notulist WinUI'),
    [switch]$NoShortcuts,
    [switch]$NoKey,
    [int]$WaitPid = 0,
    [switch]$Start
)
$ErrorActionPreference = 'Stop'
if ($WaitPid) {
    # bij een update vanuit Notulist: een fout niet laten wegflitsen
    trap {
        Write-Host "`nInstalleren mislukt: $_" -ForegroundColor Red
        Read-Host 'Druk Enter om te sluiten'
        exit 1
    }
}
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$shortcutDirs = @([Environment]::GetFolderPath('Desktop'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'))

function Write-Step($t) { Write-Host "`n> $t" -ForegroundColor Cyan }

# Hernoemen met enkele nieuwe pogingen: een virusscanner of de indexering houdt net gekopieerde bestanden soms even vast.
function Rename-Retry($path, $leaf) {
    for ($i = 1; ; $i++) {
        try { Rename-Item $path $leaf -ErrorAction Stop; return }
        catch { if ($i -ge 10) { throw }; Start-Sleep -Milliseconds 700 }
    }
}

function Ask-Key($var, $what, $url, $extra) {
    if ([Environment]::GetEnvironmentVariable($var, 'User')) { Write-Host "Er is al een sleutel ingesteld ($var)."; return }
    Write-Host "Maak een sleutel op $url"
    if ($extra) { Write-Host $extra }
    $sec = Read-Host "Plak hier je $what-sleutel (of druk Enter om over te slaan)" -AsSecureString
    $key = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
    if ($key.Trim()) {
        [Environment]::SetEnvironmentVariable($var, $key.Trim(), 'User')
        Write-Host 'Sleutel opgeslagen voor deze Windows-gebruiker.'
    } else {
        Write-Host "Overgeslagen. Later instellen met:  setx $var `"jouw-sleutel`"" -ForegroundColor Yellow
    }
}

if ($Uninstall) {
    Write-Step 'Notulist verwijderen'
    while (Get-Process Notulist -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" }) {
        Read-Host 'Notulist is nog open. Sluit Notulist en druk dan Enter (Ctrl+C breekt af)'
    }
    if (-not $NoShortcuts) {
        foreach ($d in $shortcutDirs) {
            $l = Join-Path $d 'Notulist.lnk'
            if ((Test-Path $l) -and ((New-Object -ComObject WScript.Shell).CreateShortcut($l).TargetPath -like "$InstallDir*")) { Remove-Item $l }
        }
    }
    if (Test-Path $InstallDir) {
        Set-Location $env:TEMP
        Remove-Item -Recurse -Force $InstallDir
        Write-Host "Verwijderd: $InstallDir"
    }
    Write-Host 'Je vergaderingen in Documenten\Notulist en je instellingen (%LOCALAPPDATA%\Notulist) zijn NIET verwijderd.'
    if (-not $NoKey) {
        foreach ($v in 'GEMINI_API_KEY', 'ANTHROPIC_API_KEY', 'OPENAI_API_KEY') {
            if ([Environment]::GetEnvironmentVariable($v, 'User')) {
                $a = Read-Host "Ook de opgeslagen sleutel $v verwijderen? (j/N)"
                if ($a -match '^[jJyY]') { [Environment]::SetEnvironmentVariable($v, $null, 'User'); Write-Host 'Sleutel verwijderd.' }
            }
        }
    }
    Write-Host "`nNotulist is verwijderd." -ForegroundColor Green
    exit 0
}

$ver = (Get-Item (Join-Path $here 'app\Notulist.exe')).VersionInfo.ProductVersion
Write-Host "Notulist $ver installeren" -ForegroundColor Green
if ([Environment]::OSVersion.Version.Build -lt 19041) {
    Write-Host 'Notulist vraagt Windows 10 versie 2004 of nieuwer.' -ForegroundColor Red
    exit 1
}

# 1. Bestanden kopiëren (een draaiende Notulist eerst sluiten)
Write-Step "Bestanden kopiëren naar $InstallDir"
if ($WaitPid) {
    $p = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($p) {
        Write-Host 'Wachten tot Notulist gesloten is...'
        # niet geforceerd afsluiten: dan kan lopend werk verloren gaan; de gebruiker beslist
        while (-not $p.WaitForExit(120000)) {
            Read-Host 'Notulist is na 2 minuten nog open. Rond je werk af, sluit Notulist en druk Enter (Ctrl+C breekt de update af)'
        }
        Start-Sleep 1
    }
}
# nooit geforceerd afsluiten: lopend werk (een opname, audio die nog niet op schijf staat) zou verloren gaan
while (Get-Process Notulist -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallDir*" }) {
    Read-Host 'Notulist is nog open. Rond je werk af, sluit Notulist en druk dan Enter (Ctrl+C breekt de installatie af)'
    Start-Sleep 1
}
# Eerst volledig naast de oude versie kopiëren en nakijken; pas dan wisselen. Mislukt er iets, dan blijft (of komt)
# de vorige versie terug, zodat Notulist altijd startbaar blijft.
$new = "$InstallDir.nieuw"
$old = "$InstallDir.vorige"
# Staat er nog een ".vorige" met Notulist.exe, dan is dat de laatst werkende versie: Notulist ruimt ze pas op na een
# geslaagde start van de nieuwe. Een onderbroken installatie (installatiemap weg, of nieuwe versie nooit bevestigd) mag ze
# dus niet wissen.
$keepOld = Test-Path (Join-Path $old 'Notulist.exe')
if ($keepOld -and -not (Test-Path $InstallDir)) {
    Write-Host '> Onderbroken vorige installatie gevonden: de laatst werkende versie wordt eerst teruggezet'
    Rename-Retry $old (Split-Path -Leaf $InstallDir)
    $keepOld = $false
}
foreach ($d in @($new) + @(if (-not $keepOld) { $old })) { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }
New-Item -ItemType Directory -Force $new | Out-Null
Copy-Item (Join-Path $here 'app\*') $new -Recurse -Force
foreach ($f in 'install.ps1', 'uninstall.cmd', 'LEESMIJ.txt') { Copy-Item (Join-Path $here $f) $new -Force }
$want = (Get-ChildItem (Join-Path $here 'app') -Recurse -File).Count
$got = (Get-ChildItem $new -Recurse -File | Where-Object { $_.DirectoryName -ne $new -or $_.Name -notin 'install.ps1', 'uninstall.cmd', 'LEESMIJ.txt' }).Count
if (-not (Test-Path (Join-Path $new 'Notulist.exe')) -or $got -lt $want) {
    Remove-Item -Recurse -Force $new -ErrorAction SilentlyContinue
    throw "Kopiëren onvolledig ($got van $want bestanden); de vorige versie blijft staan."
}
if (Test-Path $InstallDir) {
    # nog niet bevestigde versie (de laatst werkende staat al als .vorige): opzij als .mislukt, .vorige blijft de terugval
    $aside = if ($keepOld) { "$InstallDir.mislukt" } else { $old }
    if ($keepOld -and (Test-Path $aside)) { Remove-Item -Recurse -Force $aside }
    try { Rename-Retry $InstallDir (Split-Path -Leaf $aside) }
    catch {
        Remove-Item -Recurse -Force $new -ErrorAction SilentlyContinue
        throw "De huidige versie is nog in gebruik ($($_.Exception.Message)). Sluit Notulist en probeer opnieuw; er is niets gewijzigd."
    }
}
try { Rename-Retry $new (Split-Path -Leaf $InstallDir) }
catch {
    if (Test-Path $old) { Rename-Retry $old (Split-Path -Leaf $InstallDir) }
    throw "Vervangen mislukt ($_); de vorige versie is teruggezet."
}
# De vorige versie blijft als ".vorige" staan tot de nieuwe goed opgestart is (Notulist ruimt ze dan zelf op).
Write-Host ("{0} bestanden" -f (Get-ChildItem $InstallDir -Recurse -File).Count)

# 2. Snelkoppelingen
if (-not $NoShortcuts) {
    Write-Step 'Snelkoppelingen maken'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($dir in $shortcutDirs) {
        $lnk = $shell.CreateShortcut((Join-Path $dir 'Notulist.lnk'))
        $lnk.TargetPath = Join-Path $InstallDir 'Notulist.exe'
        $lnk.WorkingDirectory = $InstallDir
        $lnk.IconLocation = (Join-Path $InstallDir 'Notulist.exe') + ',0'
        $lnk.Description = 'Notulist: vergadering transcriberen, samenvatting en verslag'
        $lnk.Save()
        Write-Host "  $dir\Notulist.lnk"
    }
}

# 3. API-sleutels
if (-not $NoKey) {
    Write-Step 'Gemini API-sleutel (nodig voor de transcriptie)'
    Ask-Key 'GEMINI_API_KEY' 'Gemini' 'https://aistudio.google.com/apikey' 'Zet facturering aan op dat project: in het gratis abonnement gebruikt Google je audio om zijn producten te verbeteren.'
    Write-Step 'Anthropic API-sleutel (optioneel: alleen als Claude de samenvatting of het verslag schrijft)'
    Ask-Key 'ANTHROPIC_API_KEY' 'Anthropic' 'https://console.anthropic.com' 'Een Claude Pro/Max-abonnement dekt API-gebruik niet; je laadt daar apart tegoed op.'
}

if ($Start) {
    Write-Host "`nKlaar! Notulist $ver start opnieuw." -ForegroundColor Green
    # De vorige versie terugzetten en starten. Mislukt het terugzetten halverwege, dan komt de nieuwe versie terug op
    # haar plaats, zodat er altijd een Notulist in de installatiemap staat, en zeggen we waar de vorige staat.
    function Restore-Previous([string]$why) {
        Write-Host "$why; de vorige versie wordt teruggezet." -ForegroundColor Yellow
        $bad = "$InstallDir.mislukt"
        try {
            if (Test-Path $bad) { Remove-Item -Recurse -Force $bad }
            if (Test-Path $InstallDir) { Rename-Retry $InstallDir (Split-Path -Leaf $bad) }
            Rename-Retry $old (Split-Path -Leaf $InstallDir)
        } catch {
            $msg = $_.Exception.Message
            if (-not (Test-Path $InstallDir) -and (Test-Path $bad)) {
                try { Rename-Retry $bad (Split-Path -Leaf $InstallDir) } catch { }
            }
            Read-Host "Terugzetten mislukt ($msg). De vorige versie staat nog in $old. Druk Enter om te sluiten"
            exit 1
        }
        try { Start-Process (Join-Path $InstallDir 'Notulist.exe') -WorkingDirectory $InstallDir } catch { }
        Read-Host 'De update is niet gelukt; je werkt verder met de vorige versie. Druk Enter om te sluiten'
        exit 1
    }
    # start de nieuwe versie niet (Windows weigert ze, of ze sluit binnen 10 s af), dan de vorige terugzetten
    $np = $null
    try { $np = Start-Process (Join-Path $InstallDir 'Notulist.exe') -WorkingDirectory $InstallDir -PassThru }
    catch {
        if (Test-Path $old) { Restore-Previous "De nieuwe versie kan niet gestart worden ($($_.Exception.Message))" }
        throw
    }
    if ($np.WaitForExit(10000) -and (Test-Path $old)) {
        Restore-Previous "De nieuwe versie start niet (code $($np.ExitCode))"
    }
} else {
    Write-Host "`nKlaar! Start Notulist via de snelkoppeling op het bureaublad of in het Startmenu." -ForegroundColor Green
}
