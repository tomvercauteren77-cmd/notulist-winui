# Testverslag Notulist 2.16.3

Vervolg op `testverslag-2.16.2.md`. Weigert het gekozen Gemini-model een opdracht (SAFETY, OTHER, ...), dan gaat dezelfde
opdracht naar `gemini-3.6-flash` en zo nodig naar `gemini-3.5-flash-lite`. Dat vervangt de nieuwe pogingen met een hogere
temperatuur uit 2.16.2, die weer naar hetzelfde model gingen.

| | |
|---|---|
| Geteste versie | 2.16.3, commit `35bc7f7` (daarna alleen een aanpassing aan een kerntest en dit verslag) |
| Pakket | `Notulist-2.16.3-win-x64.zip`, sha256 `bd1c0d564b2a1eda01ddd7b6a967963b279e67453a7485adf85a24bc5f30853d` |
| Datum | 30 december 2026 |
| Omgeving | Windows 11 Pro (x64); AI-diensten in testmodus (`NOTULIST_FAKE=1`), behalve waar "echte API" staat |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **314 geslaagd, 0 fouten** |
| Weigering: volgorde van de modellen, alle modellen weigeren, een terugvalmodel als gekozen model | geslaagd |
| Echte API: proefzin met audio op beide terugvalmodellen, met thinkingBudget 1024 en 4096 | geslaagd |
| Echte API: thinkingBudget 0 (live-tekst) | 3.6-flash geslaagd; 3.5-flash-lite gaf HTTP 400 en krijgt nu 128, dat het wel aanvaardt |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtest agenda in twee niveaus | geslaagd |
| Schermtest rechtsklik en menutoets (niet uitvoerbaar bij 2.16.1 en 2.16.2) | geslaagd |
| Schermtest R01 reeks maken en verwijderen (niet uitvoerbaar bij 2.16.1 en 2.16.2) | geslaagd |

De kerntest "Live achter" mislukte één keer: de test las het logboek net voor de laatste regel geschreven werd. Alle
stukken waren wel verwerkt. De test wacht nu even; de app is daarvoor niet gewijzigd.

## Niet getest

- Een echte weigering van Gemini die door een ander model wordt opgevangen: het overschakelen is alleen in testmodus getest.
- De schermtests voor notities en archief: die scripts staan niet in `docs/tests`.
