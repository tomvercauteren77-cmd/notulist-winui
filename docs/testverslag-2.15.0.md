# Testverslag Notulist 2.15.0

Vervolg op `testverslag-2.14.1.md`. 2.15.0 verwerkt de bevindingen van een praktijktest (stilte en achtergrondgeluid,
verzonnen tekst in stiltes, modellen voor nieuwe Google-sleutels, meldingen bij problemen met Gemini, geen
live-aanvragen na het stoppen, mp4-import, leeg "Aanwezig:" in de agenda), een nieuwe instelling voor actiepunten
(standaard uit) en vijf codereviewrondes door ChatGPT. Zie de README voor de volledige lijst.

| | |
|---|---|
| Geteste versie | 2.15.0, commit `c38c786b0d97c6519b4eeaaeeb00278b0c036c6a` |
| Pakket | `Notulist-2.15.0-win-x64.zip`, sha256 `8e1ec8151082fd8f389340797bc992db6aaea07b3f997376b2900742ecdce3c7` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`) |
| Uitvoering | Kerntests uit de broncode (lokaal en in GitHub Actions); schermtests en installatietests op het zip-pakket (testinstallatie met `-Start`: versie `2.15.0+c38c786` start) |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **291 geslaagd, 0 fouten** (CI geslaagd) |
| Regressietest spraak + lange stilte met klikken en kloppen: alleen het spraakstuk telt als spraak | geslaagd |
| Verzonnen tekst in een stilte: weggelaten, gemeld, als citaat bewaard, niet in de opdracht voor het verslag | geslaagd |
| Lange stilte na de laatste spreker: geen "onvolledig" meer; opnieuw transcriberen zonder oude waarschuwing | geslaagd |
| Na het stoppen alleen aanvragen van de eindtranscriptie | geslaagd |
| Controle van de transcriptie: lus op één regel, afkortingen en uren, korte antwoorden, "[stilte]" bij geluid | geslaagd |
| Import: mp4 zonder ffmpeg, wav 48 kHz stereo, kapot bestand (fout, niets half ingelezen), wav-terugval en vreemde wav-koppen | geslaagd |
| Instelling actiepunten (standaard uit; aan = regel in verslag en samenvatting), modelvoorstel, foutoorzaken, agenda met leeg "Aanwezig:" | geslaagd |
| Echte spraak (proefzin) telt nog als spraak: 4,9 s spraak in 6,3 s | geslaagd |
| Schermtest rechtsklik en menutoets, schermtest Subpunten | geslaagd |
| R01 reeks maken en verwijderen zonder schijf | geslaagd |
| R06 onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtests notities bij wisselen, afsluiten en geblokkeerd; archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

## Niet getest

- Het gedrag van de echte Gemini bij stilte en ruis (alle tests gebruiken de testmodus); dat moet een volgende
  praktijktest uitwijzen.
- Een echte Teams-opname met beeld (getest met een mp4 met alleen geluid).
- Het importscherm zelf (bestand kiezen, gedeeltelijk inlezen bij een volle schijf); de onderdelen ervan zijn in de
  kerntests gedekt.

## Nog open uit de vijfde codereview

- De ruisvloer van de chunker kan bij een opname die meteen met stille spraak begint, de eerste seconden als stilte
  zien; in de praktijk zakt hij bij de eerste pauze. Een aanpassing vraagt eerst metingen met echte opnames.
- Mislukt het bewaren van de metagegevens (json) van een stuk terwijl de audio wel bewaard is, dan wordt dat alleen
  gelogd; bij heropenen wordt het stuk hersteld als "opnieuw te verwerken". Bestond al voor 2.15.0.
