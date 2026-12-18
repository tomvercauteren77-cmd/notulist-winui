# Testverslag Notulist 2.14.1

Vervolg op `testverslag-2.14.0.md`. 2.14.1 laat `Util.WriteAtomic` kort opnieuw proberen als Windows het vervangen
van een bestand even weigert omdat een ander het leest (aanleiding: een toevallige CI-fout in de kerntest "reeks
hernoemen tijdens een lopende SaveInfo"). Verder geen wijzigingen.

| | |
|---|---|
| Geteste versie | 2.14.1, commit `e90b6142f65896bb9fc8b79e9b7efed75f9df72a` |
| Pakket | `Notulist-2.14.1-win-x64.zip`, sha256 `e18e651cb09513d2d256aa95279ac5258379c17ac0672ce328828ba0ef3d58f5` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`) |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.14.1+e90b614` start) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **264 geslaagd, 0 fouten** (lokaal drie keer; CI geslaagd) |
| Nieuwe kerntest: info.json open houden tijdens SaveInfo | geslaagd (faalt zonder de wijziging) |
| Schermtest notities geblokkeerd (bestand blijvend vergrendeld): melding, daarna weer bewaard | geslaagd |
| Schermtest rechtsklik en menutoets, schermtest Subpunten | geslaagd |
| R01 reeks maken en verwijderen zonder schijf | geslaagd |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtests notities bij wisselen en afsluiten, archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |
