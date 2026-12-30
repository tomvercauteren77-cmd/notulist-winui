# Testverslag Notulist 2.16.4

Vervolg op `testverslag-2.16.3.md`. Een antwoord van Gemini met uitleg van het model in plaats van (of vóór) de transcriptie
wordt herkend en één keer opnieuw gevraagd. Blijft het zo, dan blijft de tekst staan als onzeker, met een Let op-regel.

| | |
|---|---|
| Geteste versie | 2.16.4, commit `40edef6` (daarna alleen dit verslag) |
| Pakket | `Notulist-2.16.4-win-x64.zip`, sha256 `81a1bb435d726a3726fc57c265951553c8e646dc79a6a93b6f305657836efd8a` |
| Datum | 30 december 2026 |
| Omgeving | Windows 11 Pro (x64); AI-diensten in testmodus (`NOTULIST_FAKE=1`) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release, zonder geluidshardware) | **317 geslaagd, 0 fouten** |
| Analysetekst: herkend, en een gesproken zin niet | geslaagd |
| Analysetekst: tweede antwoord goed, dan alleen de transcriptie | geslaagd |
| Analysetekst: blijft, dan bewaard en als onzeker gemarkeerd | geslaagd |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtest R01 reeks maken en verwijderen | geslaagd |

## Niet getest

- Een echt antwoord van Gemini met analysetekst: alleen in testmodus nagebootst.
- De schermtests voor de agenda (twee niveaus, rechtsklik): niet opnieuw gedraaid, de schermcode is niet gewijzigd.
- Of `CoreTest` echt weigert te starten zonder testmappen: die controle is nieuw en alleen gecompileerd.
