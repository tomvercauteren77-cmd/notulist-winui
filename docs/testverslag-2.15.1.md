# Testverslag Notulist 2.15.1

Vervolg op `testverslag-2.15.0.md`. 2.15.1 verwerkt de zesde en zevende codereviewronde (ChatGPT): lange spraak
zonder pauze gold na ongeveer twee minuten als stilte (ruisvloer), het inlezen van een audiobestand is beter
afgeschermd, een nieuw stuk audio telt pas als bewaard met zijn gegevens, en de lijst met gemaakte documenten is
veilig bij gelijktijdig gebruik. De twee open punten uit `testverslag-2.15.0.md` zijn hiermee opgelost.

| | |
|---|---|
| Geteste versie | 2.15.1, commit `a20daa3cabf40229740e0099043c616644e06d1f` |
| Pakket | `Notulist-2.15.1-win-x64.zip`, sha256 `b0f9b76cfe62abf2173d612f0e8f431201674543576dbd62327e1b890f4872cb` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`) |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.15.1+a20daa3` start) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **294 geslaagd, 0 fouten** (CI geslaagd) |
| Monoloog van 3 minuten zonder pauze blijft spraak | geslaagd (faalt met de ruisvloer van 2.15.0: stilte na ± 2 minuten) |
| Echte spraak (proefzin, 40 keer na elkaar, 3,7 minuten), ook sterk gecomprimeerd: blijft spraak | geslaagd |
| Gelijkmatig geluid (ventilator) wordt na een tijd stilte | geslaagd |
| Schermtest rechtsklik en menutoets, schermtest Subpunten | geslaagd |
| R01 reeks maken en verwijderen zonder schijf | geslaagd bij de tweede uitvoering (eerste keer: menu-item niet op tijd gevonden; zelfde menucode als 2.15.0) |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtests notities bij wisselen, afsluiten en geblokkeerd; archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

## Niet getest

- Het gedrag van de echte Gemini bij stilte en ruis, en een echte Teams-opname met beeld (zoals bij 2.15.0).
- Het importscherm zelf (annuleren, andere vergadering openen tijdens het inlezen); de onderdelen ervan zijn in de
  kerntests gedekt.
