# Testverslag Notulist 2.16.1

Vervolg op `testverslag-2.16.0.md`. 2.16.1 verwerkt drie codereviewrondes (ChatGPT) op 2.16.0: zonder
live-transcriptie blijft live ook na een crash, Opnieuw of geredde audio echt uit; de eindtranscriptie gaat in alle
paden voor op late live-antwoorden; heropenen en herstel bewaren de juiste stukstatus; de live-achterstand stelt een
stuk hoogstens 3 keer uit; het verbruik telt elke echte aanvraag en wordt tussendoor bewaard.

| | |
|---|---|
| Geteste versie | 2.16.1, commit `9ee9b86dfabcba179cc5fdf9c5fd9e176ffc5277` (plus de versieophoging) |
| Pakket | `Notulist-2.16.1-win-x64.zip`, sha256 `021c783c037e49c426c89dbe74ca42376dc2b9af9318f52c875947b4deeb4126` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`) |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.16.1+9ee9b86` start) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **310 geslaagd, 0 fouten** (CI geslaagd) |
| Zonder live: herstel na een crash en Opnieuw sturen niets live; wachtende stukken worden weer "opgenomen" (ook op schijf) | geslaagd |
| Heropenen met eindtranscriptie: herstelde stukstatus bewaard; oude stukken zonder gegevens staan in de eindtranscriptie | geslaagd |
| Verbruik tijdens de opname tussendoor bewaard | geslaagd |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtests notities bij wisselen, afsluiten en geblokkeerd; archief | geslaagd |
| Schermtest Subpunten (agenda in twee niveaus) | geslaagd |
| Schermtest rechtsklik en menutoets; R01 reeks maken en verwijderen | **niet uitvoerbaar**: het scherm was vergrendeld (contextmenu's en dialoogvensters krijgen dan geen toetsenbordfocus; 2.15.1 faalt zo op dezelfde plaats). De code van die menu's is sinds 2.16.0 niet gewijzigd; met 2.16.0 slaagden beide tests op een ontgrendeld scherm. |
| Testinstallatie van het pakket met `-Start` | geslaagd |

## Niet getest

- De twee schermtests hierboven op 2.16.1 zelf.
- Een live-antwoord dat precies tijdens het afronden van de eindtranscriptie terugkomt (tijdsafhankelijk; de code
  controleert het onder het slot).
- Een echte online vergadering zonder live-transcriptie (voorgestelde praktijkproef).
