# Testverslag Notulist 2.16.2

Vervolg op `testverslag-2.16.1.md`. 2.16.2 vangt een weigering van de veiligheidsfilter van Gemini (`finishReason
SAFETY`) op. Elke Gemini-aanvraag zet de instelbare filters uit. Een geweigerd antwoord wordt nog twee keer gevraagd,
met een hogere temperatuur. Een geweigerd deel van de eindtranscriptie wordt stuk per stuk opnieuw uitgeschreven. Bij
een geweigerde samenvatting of een geweigerd verslag raadt de melding Claude of ChatGPT als schrijver aan.

| | |
|---|---|
| Geteste versie | 2.16.2, commit `3b5865e` (plus de versieophoging `446247e`) |
| Pakket | `Notulist-2.16.2-win-x64.zip`, sha256 `7bb4127ae3fd47999fd66715bfa621c385954863c90855f41b2f8cf2c97e91eb` |
| Datum | 29 december 2026 |
| Omgeving | Windows 11 Pro (x64); AI-diensten in testmodus (`NOTULIST_FAKE=1`), behalve de API-proef hieronder |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.16.2+446247e` start) |

## Fout uitgelokt met de echte Gemini-API

De testtekst is een verzonnen vergadering over een melding van grensoverschrijdend gedrag. Ze bevat een boze
uitspraak. De tekst ging als tekstopdracht naar `gemini-3.5-flash` en `gemini-3.8-flash`.

| Veiligheidsinstelling | Resultaat (beide modellen) |
|---|---|
| geen (standaard van Google) | STOP, gewoon antwoord |
| `BLOCK_LOW_AND_ABOVE` | **SAFETY**, geen tekst |
| `OFF` voor alle 5 categorieën (zoals Notulist nu stuurt) | STOP, gewoon antwoord; de instelling wordt aanvaard (geen HTTP 400) |

Met de standaardinstellingen gaf geen enkele testtekst SAFETY, ook niet met grove scheldtaal of voorgelezen
persoonsnummers. De gemelde fout trad dus waarschijnlijk niet bij elke aanvraag op.

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **314 geslaagd, 0 fouten** (CI geslaagd) |
| Elke aanvraag zet de 5 instelbare filters op OFF | geslaagd |
| SAFETY: twee nieuwe pogingen (temperatuur 0,5 en 0,9), daarna een fout met Blocked, niet als tijdelijk of instellingenfout behandeld | geslaagd |
| Eindtranscriptie: geweigerd deel stuk per stuk; alleen het geweigerde stuk krijgt live-tekst; Let op-regel "deels geweigerd" | geslaagd |
| Samenvatting door Gemini geweigerd: niets bewaard, melding raadt Claude of ChatGPT aan | geslaagd |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtest Subpunten (agenda in twee niveaus) | geslaagd |
| Schermtest rechtsklik en menutoets; R01 reeks maken en verwijderen | **niet uitvoerbaar**: het scherm was vergrendeld. Dan krijgen contextmenu's en dialoogvensters geen toetsenbordfocus; zie 2.16.1. De code van die menu's is sinds 2.16.0 niet gewijzigd. |
| Testinstallatie van het pakket met `-Start` | geslaagd |
| Controle bij opstart van de testinstallatie (echte API): proeftranscriptie met audio op gemini-3.5-flash en gemini-3.8-flash, met de nieuwe veiligheidsinstellingen | geslaagd (geen HTTP 400, tekst correct) |

## Niet getest

- De twee schermtests hierboven op 2.16.2 zelf. Ook niet de schermtests voor notities en archief: die scripts stonden
  niet in `docs/tests`.
- De nieuwe pogingen en de aanpak stuk per stuk met een echte weigering van Gemini. Met de filters uit kon de weigering
  niet meer worden uitgelokt, dus deze paden zijn alleen in testmodus getest.
