# Testverslag Notulist 2.14.0

Vervolg op `testverslag-2.13.0.md`. 2.14.0 voegt een rechtsklikmenu toe op de agendapunten (nu bespreken, hoofdpunt
maken, subpunt maken; ook met de menutoets) en bevat de verbeteringen uit vijf codereviews op het lezen van de agenda.
Alle tests hieronder zijn opnieuw uitgevoerd op deze versie.

| | |
|---|---|
| Geteste versie | 2.14.0, commit `08e6128b0040c0e6ebc52a1c0a664f73e625ae04` |
| Pakket | `Notulist-2.14.0-win-x64.zip`, sha256 `0d41e70ec6eb2ac645ef4c5a89e67ea0ea79fcb94a4afe41decf341a08dff6df` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`, geen echte aanvragen) |
| Uitvoering | Kerntests uit de broncode van die commit; schermtests en installatietests op de exe en het installatiescript uit het zip-pakket (testinstallatie met `-Start`: versie `2.14.0+08e6128` start) |
| Testscripts | `docs/tests/ui_r01.ps1`, `docs/tests/r06_test.ps1`, `docs/tests/ui_agenda_niveaus.ps1`, `docs/tests/ui_agenda_rechtsklik.ps1`; testbestanden in `CoreTest/fixtures` |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **263 geslaagd, 0 fouten** |
| Kerntests hoofd-/subpunt maken, eigen indeling bewaren en terugzetten, indeling die niet bij de agenda past wordt genegeerd, verslagprompt volgt de indeling | geslaagd |
| Kerntests codereviews 3 tot 5 (koppen, losse regels na "Agenda", namen- en bijlagenlijsten, PowerPoint met losse tekstvakken en dubbele punten) | geslaagd |
| Schermtest rechtsklik (`status-secties.pptx`): subpunt wordt hoofdpunt, hoofdpunt wordt subpunt (met zijn subpunten mee), eerste punt kan geen subpunt worden, menutoets op het geselecteerde punt | geslaagd |
| Schermtest Subpunten: vinkje aan/uit, keuze bewaard | geslaagd |
| R01 Schermtest reeks maken en verwijderen zonder schijf en zonder reddingslocatie | geslaagd |
| R06 Installatietest onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtest notities geblokkeerd | geslaagd |
| Schermtest notities bewaard bij een andere vergadering openen en bij afsluiten | geslaagd |
| Schermtest archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

De agenda is opnieuw gecontroleerd met de echte statuspresentatie van een gebruiker: resultaat ongewijzigd (Status met
zes subpunten, Beslissingen, Varia). Die presentatie is alleen lokaal gelezen en zit niet in de repository.

Bekende beperking: een leeg label "Aanwezig:" met daarna een lege regel en meteen de genummerde agenda verbergt die
agenda (zeldzaam; niet opgelost).
