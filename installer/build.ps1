<#
  Bouwt dist\Notulist-<versie>-win-x64.zip (en -win-arm64.zip met -Arm64):
  self-contained publicatie (.NET en Windows App SDK mee ingepakt) + install.cmd/install.ps1.
  Versie: <Version> in Notulist\Notulist.csproj.
#>
param([switch]$Arm64)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $root 'Notulist\Notulist.csproj'
$ver = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$archs = @('x64') + $(if ($Arm64) { 'arm64' } else { @() })
New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null

foreach ($arch in $archs) {
    $stage = Join-Path $env:TEMP "notulist_build\Notulist-$ver"
    Remove-Item -Recurse -Force (Split-Path $stage) -ErrorAction SilentlyContinue
    $app = Join-Path $stage 'app'
    Write-Host "> publiceren ($arch)" -ForegroundColor Cyan
    dotnet publish $proj -c Release -r "win-$arch" -p:Platform=$arch -o $app -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish mislukt" }
    # publish laat bij een WinUI-app zonder MSIX de eigen Notulist.pri en .xbf-bestanden weg: uit de build-map halen
    $bin = Get-ChildItem (Join-Path $root "Notulist\bin\$arch\Release") -Recurse -Filter Notulist.pri |
           Where-Object { $_.DirectoryName -like "*win-$arch" } | Select-Object -First 1
    if (-not $bin) { throw "Notulist.pri niet gevonden in de build-map" }
    Get-ChildItem $bin.DirectoryName -File | Where-Object { $_.Name -eq 'Notulist.pri' -or $_.Extension -eq '.xbf' } |
        Copy-Item -Destination $app -Force
    if (-not (Test-Path (Join-Path $app 'MainWindow.xbf'))) { throw "MainWindow.xbf ontbreekt" }
    # alleen Nederlandse en Engelse vertalingen van de WinUI-bedieningselementen houden
    Get-ChildItem $app -Directory | Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z]+)+$' -and $_.Name -notin 'nl-NL', 'en-us', 'en-GB' } |
        Remove-Item -Recurse -Force
    Get-ChildItem $app -Filter *.pdb -Recurse | Remove-Item -Force
    # installatiebestanden; install.ps1 met BOM en CRLF (Windows PowerShell 5.1 leest anders é/ë verkeerd)
    $inst = Join-Path $root 'installer'
    $ps = [IO.File]::ReadAllText((Join-Path $inst 'install.ps1')) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText((Join-Path $stage 'install.ps1'), $ps, (New-Object Text.UTF8Encoding $true))
    foreach ($f in 'install.cmd', 'uninstall.cmd') { Copy-Item (Join-Path $inst $f) $stage }
    $txt = [IO.File]::ReadAllText((Join-Path $inst 'LEESMIJ.txt')) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText((Join-Path $stage 'LEESMIJ.txt'), $txt, (New-Object Text.UTF8Encoding $true))
    $zip = Join-Path $root "dist\Notulist-$ver-win-$arch.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
    "{0}  ({1:N1} MB gezipt, {2:N0} MB uitgepakt)" -f $zip, ((Get-Item $zip).Length / 1MB),
        ((Get-ChildItem $stage -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
}
