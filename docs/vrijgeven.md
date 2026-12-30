# Vrijgeven

Een nieuwe versie is pas uitgebracht als **alle stappen** hieronder gelukt zijn, de laatste inbegrepen.

1. Versie verhogen in `Notulist/Notulist.csproj`, README bijwerken, committen en pushen.
2. Kerntests: `dotnet run --project CoreTest -c Release` met `NOTULIST_FAKE=1`, `NOTULIST_NO_HARDWARE=1` en eigen testmappen in
   `NOTULIST_CONFIG` en `NOTULIST_DATA` (zonder die drie weigert de test te starten) → `ALLES OK`.
3. Pakket bouwen: `installer\build.ps1` → `dist\Notulist-<versie>-win-x64.zip`.
4. Pakket testen: uitpakken, testinstallatie met `install.ps1 -InstallDir <map> -NoShortcuts -NoKey -Start`,
   `docs/tests/r06_test.ps1` en de schermtests in `docs/tests` op de geïnstalleerde exe.
5. Testverslag `docs/testverslag-<versie>.md` schrijven, committen en pushen.
6. GitHub-release maken met het zip-bestand (`gh release create v<versie> ... --target <volledige commit>`);
   controleren dat de sha256 van het bestand op GitHub klopt en dat de download werkt.
7. **GitHub Actions:** `installer\check-actions.ps1 -Tag v<versie>` moet `ALLE ACTIONS GESLAAGD` melden
   (exitcode 0). Het script wacht tot geen enkele run meer loopt, en eist dat elke run op de vrijgegeven commit en de
   laatste run van elke workflow op `main` geslaagd zijn. Mislukt een run, dan is de vrijgave **niet af**: oorzaak
   zoeken, oplossen, en zo nodig een nieuwe patchversie uitbrengen.
