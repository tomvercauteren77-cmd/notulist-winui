# Testverslag Notulist 2.16.0

Vervolg op `testverslag-2.15.1.md`. 2.16.0 verwerkt een praktijktest met een online vergadering van 40 minuten waarin
Gemini traag antwoordde: live-transcriptie is facultatief (instelling, per reeks aan te passen), de eindstatus is
eenduidig, het verbruik per fase wordt bijgehouden, live houdt bij een trage Gemini het nieuwste stuk bij met een
aanpasbare time-out, de microfoonwaarschuwing zwijgt terwijl de anderen online praten, en er is een gids
"Eerste stappen" voor wie begint.

| | |
|---|---|
| Geteste versie | 2.16.0, commit `fd705bf97f0e9a552985ee5589dfc98a7f908f20` (plus de versieophoging) |
| Pakket | `Notulist-2.16.0-win-x64.zip`, sha256 `09ad1b00de836f9e6b73721652cdf524cc64fe9cfad98a80da445d7bad35d03b` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`) |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.16.0+fd705bf` start) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **306 geslaagd, 0 fouten** (CI geslaagd) |
| Zonder live-transcriptie: geen live-aanvragen, stukken "opgenomen", na het stoppen één eindtranscriptie; keuze en verbruik bewaard bij heropenen | geslaagd |
| Instelling geldt voor losse vergaderingen; nieuwe reeks neemt ze over; per reeks aan te passen | geslaagd |
| Eindvoortgang in delen, met het aantal mislukte delen; verbruik per fase in het logboek | geslaagd |
| Live loopt achter: eerst het nieuwste stuk, de oudere daarna (volgorde 0,5,4,3,2,1) | geslaagd |
| Live-time-out tussen 45 en 120 s; verlopen aanvraag heet "time-out" | geslaagd |
| Microfoonwaarschuwing niet terwijl de anderen online praten | geslaagd (beslisregel; niet met een echte speakerphone) |
| Gids "Eerste stappen" opent bij de eerste start (nog geen vergaderingen), niet bij de tweede; knop naar de volledige handleiding | geslaagd (geïnstalleerd pakket, schermafdruk) |
| Schermtest rechtsklik en menutoets, schermtest Subpunten | geslaagd |
| R01 reeks maken en verwijderen zonder schijf | geslaagd (bij vergrendeld scherm faalt de test, ook met 2.15.1: geen toetsenbordfocus) |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtests notities bij wisselen, afsluiten en geblokkeerd; archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

## Niet getest

- Een echte online vergadering zonder live-transcriptie, en de vergelijking van kwaliteit, doorlooptijd en
  werkelijk verbruik met live aan (voorgesteld als volgende praktijkproef).
- Het Live-tabblad met de nieuwe meldingen (eindverwerking bezig/klaar) en de reekskeuzes in het menu op het scherm;
  de onderliggende toestanden zijn in de kerntests gedekt.
