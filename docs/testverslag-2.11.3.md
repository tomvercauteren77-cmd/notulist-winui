# Testverslag Notulist 2.11.3 (releasekandidaat)

Antwoord op het vrijgavestatement van 18 december 2026 (technische herbeoordeling van 2.11.2, commit 0391ec0f).

| | |
|---|---|
| Geteste versie | 2.11.3, commit `549b8c7e779ec2db8de16d1a099b992983ed6d38` |
| Pakket | `Notulist-2.11.3-win-x64.zip`, sha256 `5d56e7c668371d389fd22645ade02f01a60920346bcff1e6a8cebf966108b197` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`, geen echte aanvragen) |
| Uitvoering | Kerntests uit de broncode van die commit; schermtests en installatietests op de exe en het installatiescript uit het zip-pakket hierboven (eerst testinstallatie met `-Start`: versie `2.11.3+549b8c7` start) |
| Testscripts | `docs/tests/ui_r01.ps1`, `docs/tests/r06_test.ps1` (de andere schermtests gebruiken dezelfde aanpak) |

2.11.3 verschilt van 2.11.2 alleen door de fixes die de drie controles hieronder opleverden (R05 en R06), de nieuwe tests
en het versienummer.

## Resultaat van de drie acceptatievoorwaarden

### R01 – Gegevensbehoud bij reeksbeheer: GESLAAGD

Schermtest (UI Automation, `ui_r01.ps1`) op het pakket:

1. Opname gestart in reeks Alfa. Daarna de map `stukken` van de vergadering geblokkeerd (een map met de naam van het
   tijdelijke bestand) en de reddingslocatie onbeschikbaar gemaakt (een bestand `gered` waar de map moet komen).
2. Stoppen en verwerken: status "⚠ Audio niet op schijf". Er wordt geen verslag gemaakt en de audio blijft in het geheugen.
3. **Nieuwe reeks**: de melding "…konden ook niet elders veiliggesteld worden" verschijnt (met Opnieuw proberen / Annuleren).
   Na Annuleren: reeksen ongewijzigd (Alfa, Beta), huidige reeks Alfa, geen audio verloren.
4. **Reeks verwijderen**: zelfde melding. Na Annuleren: reeksen ongewijzigd, huidige reeks Alfa.
5. De vergadering blijft open (status ongewijzigd, app draait).
6. Blokkades weg, opnieuw Nieuwe reeks: de audio komt in de map van de vergadering, en pas daarna wordt de reeks gemaakt.

Kerntest: `RescueUnsaved` met een onbeschikbare reddingslocatie gooit een fout, beide stukken blijven in het geheugen;
na herstel staat de audio volledig en leesbaar in de map van de vergadering.

### R05 – Volledigheid AI-antwoorden: GESLAAGD na fix

De beoordeling klopte: een **niet-leeg** Gemini-antwoord zonder afsluitreden werd in 2.11.2 als volledig aanvaard (alleen
een leeg antwoord werd geweigerd). Fix in `Core/Ai.cs` (`Finish`): zonder geldige afsluitreden (`""` of
`FINISH_REASON_UNSPECIFIED`) is elk antwoord onvolledig (tijdelijke fout); alleen `STOP` en `MAX_TOKENS` gelden.

Regressietest: `"" → fout (tijdelijk)`, `FINISH_REASON_UNSPECIFIED → fout (tijdelijk)`, `SAFETY → fout`, `STOP → aanvaard`.
De bestaande tests voor een leeg antwoord, voor afgekapte antwoorden en voor onderbroken streams (Claude, ChatGPT)
blijven geslaagd.

### R06 – Herstel na onderbroken installatie: GESLAAGD na fix

De beoordeling klopte. Werd een installatie onderbroken nadat de oude versie naar `.vorige` hernoemd was, dan wiste de
volgende poging die `.vorige`. Dat is nagespeeld met het installatiescript van 2.11.2: na de nieuwe poging was de
laatst werkende versie weg.

Fix in `installer/install.ps1`: een `.vorige` met `Notulist.exe` geldt als de laatst werkende versie. Notulist ruimt ze
pas op na een geslaagde start van de nieuwe versie.

- Ontbreekt de installatiemap (installatie onderbroken na het opzij zetten), dan wordt `.vorige` eerst teruggezet.
- Staat er een nog niet bevestigde versie, dan gaat die opzij als `.mislukt` en blijft `.vorige` de terugval.

Installatietest (`r06_test.ps1`) met het pakket:

| Scenario | Voor | Na | |
|---|---|---|---|
| A1 Onderbroken na hernoemen, nieuwe poging lukt | map weg, `.vorige` = werkend | map = nieuw, `.vorige` = werkend | OK |
| A2 Zelfde onderbreking, nieuwe poging mislukt (bestand vergrendeld tijdens kopiëren) | map weg, `.vorige` = werkend | map = werkend | OK |
| B1 Nieuwe versie nooit bevestigd, opnieuw installeren | map = onbevestigd, `.vorige` = werkend | map = nieuw, `.vorige` = werkend | OK |
| B2 Daarna een versie die Windows weigert te starten (`-Start`) | map = nieuw, `.vorige` = werkend | map = werkend, gestart | OK |

## Volledige regressietestset

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **204 geslaagd, 0 fouten** (lijst hieronder) |
| Schermtest R01 reeksbeheer zonder schijf en zonder reddingslocatie | geslaagd |
| Schermtest notities geblokkeerd (één melding, app blijft draaien, daarna alsnog bewaard) | geslaagd |
| Schermtest notities bewaard bij een andere vergadering openen en bij afsluiten | geslaagd |
| Schermtest archief (zoeken, vraag met bevestiging, bron openen, spreektijd, audio, bewaartermijn) | geslaagd |
| Installatietest R06 (A1, A2, B1, B2) | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

## Niet gedekt

- Geen echte AI-aanvragen (testmodus): het gedrag van de diensten zelf is niet opnieuw getest. De R05-test levert de
  antwoorden zonder afsluitreden via de testmodus aan.
- De installatietests uit 2.11.2 voor "nieuwe versie sluit binnen 10 s", "huidige versie nog in gebruik" en "beschadigde
  config.json" zijn niet herhaald. B2 dekt het terugzetten na een geweigerde start.
- Een document toevoegen of wissen via het scherm (vraagt het Windows-bestandsvenster) is alleen in de kerntests gedekt.
- De schermtest voor R01 neemt een paar seconden op met de microfoon van de testcomputer. Die opname blijft lokaal en wordt
  na de test gewist.

## Bijlage: geslaagde kerntests (204)

```
OK   FmtT
OK   Dedupe
OK   Parse.Attendees: An Peeters|Ben|Carla / Dirk
OK   Parse.Agenda: 1. Opening|2. Budget 2027|Varia
OK   CleanTranscript:
OK   ChannelTimeline:
OK   Prompt met kanalen
OK   Kanaal herkennen (stil/mic/computer/lek/beide): mssb
OK   Chunker geeft het kanaal per 100 ms door: mmmmmmssssss
OK   Woordenlijst met \r (WinUI-tekstvak) wordt gesplitst
OK   Woordenlijst toegepast:
OK   Woordenlijst met meerdere woorden: We gaan naar Park Ter Beuken.
OK   Health.MissingModels: final_model: Het Gemini-model 'gemini-3-pro-preview' (eindtranscriptie) bestaat niet meer bij Google. Het standaardmodel is gemini-2.5-pro. | summary_model: Het Gemini-model 'weg-model' (samenvatting/verslag) bestaat niet meer bij Google. Het standaardmodel is gemini-2.5-pro.
OK   Health.MissingModels: geen herstel als het standaardmodel ook weg is
OK   Health.TranscriptOk
OK   AiException.Describe: één regel
OK   AiException.QuotaBody
OK   AiException.ModelGone
OK   AiException.IsQuota: ook tijdelijk, ook ingepakt
OK   Docx heen en terug:
OK   WAV heen en terug
OK   Normalize versterkt stille opname
OK   Microfoons: Standaardmicrofoon (Windows), Microphone (Insta360 Link 2), Headset Microphone (EPOS BTD 80, Microphone Array (Intel® Smart 
OK   Onbestaande microfoon geeft meteen een fout (0,0 s): InvalidOperationException: Microfoon openen: A device ID has been used that is out of range for your system.
OK   Recorder is eenmalig: tweede Start geweigerd
OK   gemini: 3 live-stukken: 19s klaar, 15s stil, 6s stil
OK   gemini: eindverwerking klaar Klaar  na 1,1 s
OK   gemini: verslag.docx bestaat
OK   gemini: info.json geschreven_door = Gemini (gemini-2.5-pro)
OK   gemini: opname.wav en transcriptie.md
OK   claude: 3 live-stukken: 19s klaar, 15s stil, 6s stil
OK   claude: eindverwerking klaar Klaar  na 1,4 s
OK   claude: verslag.docx bestaat
OK   claude: info.json geschreven_door = Claude (claude-opus-5-5)
OK   claude: opname.wav en transcriptie.md
OK   Verslagprompt compleet
OK   Niet-bewaarde notities komen toch in het verslag
OK   Volgende poging schrijft de notities alsnog
OK   Mislukt document bewaren of wissen laat de vergadering ongewijzigd
OK   Document wijzigen tijdens bewaren op de achtergrond
OK   Bewaking: stil 40 s, dood 40 s
OK   Netwerk weg: stukken wachten (klaar, wachtrij, stil)
OK   Netwerk terug: alle stukken verwerkt (klaar, klaar, stil)
OK   Onafgeronde vergadering gevonden (20,0 s)
OK   Hersteld: 3 stukken, verder vanaf #3 op 00:20
OK   Verder opnemen na herstel: stuk #3 begint op 00:20
OK   Terugluisteren: 2 s audio rond de overgang (64000 bytes)
OK   Tegoed op: stukken wachten op tegoed (klaar, klaar, stil, wachtrij, wachtrij)
OK   Tegoed terug: alle stukken verwerkt (klaar, klaar, stil, klaar, klaar)
OK   Eindverwerking wacht op het netwerk: Transcriptie: geen verbinding met de AI; nieuwe poging over 0 s…
OK   Eindverwerking na netwerkherstel: klaar
OK   Na het verwerken niet meer als onafgerond gemeld
OK   Vergadering openen: uitvoer gevonden
OK   Sprekers tellen: Onbekend=2, An=1, Anneke=1
OK   Sprekers hernoemen
OK   Verbeterde transcriptie bewaard (vorige versie apart)
OK   Schijf weigert: 2 stukken in het geheugen, fout gemeld
OK   Geen eindverwerking zolang audio niet op schijf staat
OK   Schijf terug: alle stukken bewaard, in volgorde
OK   Ongeldige sleutel: eindverwerking stopt zonder live-tekst als transcriptie
OK   Geen enkel deel gelukt: geen transcriptie.md
OK   Daarna opnieuw: transcriptie wel gemaakt
OK   Tijd per regel: 0, 20, 50
OK   Reeks begint met de huidige deelnemers en woordenlijst
OK   Instellingen per reeks, los van de algemene
OK   Acties uit het verslag gehaald: actie An (testmodus) offerte maken; beslissing  (testmodus) budget goedgekeurd
OK   Reeks onthoudt de laatste vergadering en haar verslag
OK   Open acties gaan mee naar de volgende vergadering
OK   Verslagprompt met open acties en sjabloon
OK   Opvolging bijgewerkt en nieuwe actie toegevoegd
OK   Opnieuw ophalen laat eigen aanpassingen staan, zonder dubbels
OK   Reeks hernoemen
OK   Reeks verwijderen: terug naar de algemene instellingen
OK   Kalibratie normale microfoon: ruis 0,0020, spraak 0,060, 30 dB, versterking 1,3x, drempel 0,0109: Goed
OK   Stille microfoon: Bruikbaar, maar stil, versterking 4,0x, drempel 0,0018 (standaard 0,004)
OK   Te luide microfoon: Te luid: het geluid wordt afgekapt
OK   Geen spraak: Geen spraak gehoord
OK   Lawaaierige ruimte: 9 dB, Veel achtergrondgeluid
OK   Gedempte microfoon herkend en niet bewaard: Geen signaal: de microfoon geeft alleen stilte
OK   Kalibratie bewaard per microfoon
OK   Kalibratie wissen
OK   Versterking begrenst zonder overloop
OK   Lek headset berekenen
OK   Testtoon: 0,105
OK   Gekalibreerde drempels in knippen en kanaalherkenning: ms
OK   Logboek: sleutelachtige tekst verborgen
OK   Levenscyclus: 30 keer openen en verlaten, workers opgeruimd (18 lopen nog, was 18)
OK   Verlaten vergadering stuurt na Close geen aanvragen meer (0 na het sluiten)
OK   Heropend met herstel: de wachtende stukken worden alsnog verwerkt
OK   Redding: 2 stukken alleen in het geheugen
OK   Redding: audio veiliggesteld naast de instellingen, met uitleg: <testmap>\ctw\gered\2026-12-18 0924 Redding
OK   Redding: veiliggestelde audio is leesbaar
OK   R01 Reddingslocatie onbeschikbaar: veiligstellen faalt, beide stukken blijven in het geheugen
OK   R01 Na herstel: de audio staat alsnog volledig in de map van de vergadering
OK   Ontbrekende of kapotte metagegevens: stuk opnieuw te verwerken, lengte uit de wav: fout, fout
OK   Met herstel: die stukken worden opnieuw getranscribeerd
OK   Onvolledig is geen gewoon 'Klaar': ⚠ Klaar, maar onvolledig: de transcriptie is onvolledig: 1 van 2 delen zonder tekst (verwerking mislukt) (00:10–00:18); 1 van 2 delen afgekapt (00:00–00:10). Kies Opnieuw transcriberen om het nog eens te proberen.
OK   Transcriptie toont afgekapte en ontbrekende delen
OK   De waarschuwing gaat mee naar het verslag (TranscriptText)
OK   Samenvatting meldt bovenaan dat de transcriptie onvolledig was
OK   Gemini: geweigerd antwoord is een fout, leeg met STOP mag (stilte)
OK   Quotum op: 2 aanvragen in 4 s voor 100 wachtende stukken (gedeelde pauze, één verkenner)
OK   Quotum op: gemeld en gepauzeerd
OK   Na herstel: alle 100 stukken verwerkt (102 aanvragen in totaal)
OK   R02 Quotum: na een mislukte proefaanvraag volgt vanzelf een nieuwe, daarna herstel
OK   Quotum: een succes van vóór de quotumfout heft de pauze niet op
OK   Live: leeg antwoord voor een stuk met spraak telt niet als klaar: fout,fout
OK   Acties: met ChatGPT als schrijver gaat het verslag niet naar Gemini
OK   R05 Lege antwoorden voor alle delen met spraak: geen transcriptie die als volledig geldt: Eindtranscriptie niet gemaakt: geen enkel deel lukte (leeg antwoord voor een deel met spraak). De opname is bewaard; probeer later opnieuw.
OK   R05 Gemini: leeg antwoord zonder afsluitreden is een fout
OK   R05 Gemini: niet-leeg antwoord zonder geldige afsluitreden is niet volledig: =fout:True FINISH_REASON_UNSPECIFIED=fout:True SAFETY=fout:False STOP=ok:STOP
OK   R05 Acties: afgekapt antwoord of ontbrekende opvolging laat de lijst staan
OK   Acties: antwoord zonder (bruikbare) JSON is een fout, geen lege lijst
OK   Acties: dubbele id's en vreemde items: overgenomen/afgerond, nieuw/open
OK   Acties ophalen mislukt: melding en de vorige lijst blijft
OK   opname.wav: kop en lengte kloppen (384000 bytes audio)
OK   Archief zoeken: verslag en transcriptieregel met spreker en tijd (2 treffers, 0 s)
OK   Archief zoeken: zonder accenten, exacte zin, alle woorden
OK   Archief zoeken: beperkt tot een reeks of tot vergaderingen zonder reeks
OK   Archief vraag: relevantste vergadering eerst (M1), met verslag en tijdgestempelde regels
OK   Archief vraag: past niet alles, dan de relevantste vergadering
OK   Archief vraag: antwoord met bronnen, verwijzingen herkend: (testmodus) Antwoord op: Wat besloten we over het budget van de kerstmarkt? [M1] en [M2 00:05] | M1 2026-12-18 0924 Kerstmarkt ; M2 2026-12-18 0924 Parking 5; M2 2026-12-18 0924 Parking 180
OK   Spreektijd: An 02:24, Ben 03:36 (per deel naar woorden)
OK   Spreektijd zonder opname: alleen het aandeel
OK   Bewaartermijn: standaard altijd bewaren
OK   Bewaartermijn: alleen na de termijn, alleen die reeks, niet de open vergadering
OK   Bewaartermijn: audio weg, transcriptie en verslag blijven, vergadering weet het
OK   Zonder audio: niet opnieuw transcriberen, markering blijft, zoeken met tijd werkt nog
OK   Bewaartermijn: niets dubbel, andere vergaderingen onaangeroerd
OK   R03 Bewaartermijn: audio van een onvolledige transcriptie blijft
OK   R04 Reeks hernoemen: vergaderingen, archief en bewaartermijn volgen
OK   R04 Verwijderde reeks: haar opnames blijven, ook met een kortere algemene termijn
OK   Instellingen: bewaren mislukt = false, waarde in het geheugen ongewijzigd: Access to the path '<testmap>\ctw\config.json.tmp' is denied.
OK   Reeks maken of verwijderen: mislukt bewaren = false, gemeld, niets gewijzigd
OK   Reeks kiezen: mislukt bewaren = false, huidige reeks ongewijzigd
OK   Instellingen: daarna weer bewaard
OK   Reeks: instelling van een onbekende reeks maakt die niet opnieuw aan
OK   Verslag (.docx): mislukte schrijfbeurt laat het vorige bestand staan
OK   Reeks hernoemen: niet aangepaste vergadering gemeld, opnieuw proberen lukt
OK   Reeks hernoemen: een vergadering in het geheugen schrijft de oude naam niet terug
OK   Reeks hernoemen tijdens een lopende SaveInfo: de nieuwe naam blijft staan
OK   Acties: gaan naar de dienst die het verslag schreef, niet naar de intussen gekozen
OK   R07 Archiefvraag: niet beschikbaar = fout, niets verstuurd (Geen OpenAI API-sleutel (OPENAI_API_KEY). Vul hem in bij Instellingen.); plan toont 13 vergaderingen, 13 verslagen, 4 passages
OK   Claude: gestreamde tekst samengevoegd
OK   Claude: aanvraag heeft de juiste vorm
OK   R05 Claude: onderbroken stream niet als volledig aanvaard: Claude: het antwoord werd onderbroken (geen bevestiging dat het volledig is).
OK   Taal: standaard Vlaams, zonder vertaalregel
OK   Taal: standaard schrijftaal Nederlands
OK   Taal: Engelse vergadering, niet vertalen, vaste markeringen
OK   Taal: schrijftaal volgt de vergadering
OK   Taal: Engelse vergadering, Nederlands verslag
OK   Taal: meertalig
OK   Sleutels: testmodus schrijft alleen in dit proces
OK   Sleutels: bewaren (bijgesneden)
OK   Sleutels: verwijderen
OK   Sleutels: Windows-omgeving niet aangeraakt
OK   Sleutels: testen in testmodus
OK   Config: standaardwaarden
OK   Assistent: transcriptie in volgorde, met tijden en agendapunten:
OK   Assistent: zonder tekst leeg
OK   Assistent: lange vergadering, begin valt weg
OK   Assistent: opdracht met transcriptie, notities, agenda, eerdere suggesties en schrijftaal
OK   Assistent: eigen vraag
OK   Assistent: beschikbaar met Anthropic-sleutel
OK   Assistent: tekst komt gestreamd binnen
OK   Assistent: snel model, laag denkniveau, kort antwoord
OK   Assistent: bewaard in assistent.md
OK   Assistent: niet beschikbaar zonder Anthropic-sleutel
OK   ChatGPT: modellen herkennen
OK   ChatGPT: gekozen als schrijver: ChatGPT (gpt-6.3-astra)
OK   ChatGPT: gestreamde tekst samengevoegd
OK   ChatGPT: aanvraag heeft de juiste vorm: {"model":"gpt-6.3-astra","input":"Schrijf het verslag.","max_output_tokens":64000,"reasoning":{"effort":"high"},"stream":true,"store":false}
OK   ChatGPT: sleutel testen
OK   ChatGPT: lijst van modellen
OK   ChatGPT: tegoed op wordt herkend: ChatGPT: HTTP 429: You exceeded your current quota, please check your plan and billing details.
OK   ChatGPT: na tegoed op gaat er even geen aanvraag meer weg (gedeelde pauze)
OK   ChatGPT: weigering gemeld: ChatGPT weigerde dit document te schrijven. Daar kan ik niet bij helpen.
OK   R05 ChatGPT: onderbroken stream niet als volledig aanvaard: ChatGPT: het antwoord werd onderbroken (geen bevestiging dat het volledig is).
OK   Assistent: alleen OpenAI-sleutel -> gpt-6.2-sol
OK   Assistent via ChatGPT: snel model, laag denkniveau, kort antwoord
OK   Assistent: gekozen ChatGPT-model blijft
OK   Assistent: ChatGPT-model zonder OpenAI-sleutel -> Claude
OK   ChatGPT: zonder sleutel niet beschikbaar
OK   Formaat: IEEE float
OK   Formaat: 16-bit PCM
OK   Formaat: extensible 32-bit float
OK   Formaat: extensible 32-bit geheel getal is PCM, geen float
OK   Formaat: extensible 24-bit PCM
OK   Formaat: onbekend subformaat geweigerd
OK   Formaat: 8-bit geweigerd
OK   Omzetten: 32-bit float stereo naar mono
OK   Omzetten: 32-bit geheel getal (niet als float gelezen)
OK   Omzetten: bitpatroon van 1.0f als geheel getal blijft ~0,496
OK   Omzetten: 16-bit PCM
OK   Omzetten: 24-bit PCM
OK   Omzetten: onvolledig frame genegeerd
OK   Omzetten: niet-ondersteund formaat geeft niets
OK   Updater.ParseTag
OK   Updater.Parse: Windows-zip en SHA-256 gekozen
OK   Updater.Parse: voorlopige release genegeerd
OK   Updater.DownloadAsync: nagekeken en uitgepakt
OK   Updater.DownloadAsync: verkeerde SHA-256 geweigerd
OK   Updater.DownloadAsync: release zonder SHA-256 niet automatisch geïnstalleerd
OK   Updater.DownloadAsync: vreemd downloadadres geweigerd
```
