# Testverslag Notulist 2.13.0

Vervolg op `testverslag-2.12.0.md`. 2.13.0 voegt agendapunten op twee niveaus toe (subpunten uit Word, tekst en
PowerPoint) en het vinkje **Subpunten** boven de agenda. Alle tests hieronder zijn opnieuw uitgevoerd op deze versie.

| | |
|---|---|
| Geteste versie | 2.13.0, commit `0d21584c893abbc2d1df63b2e7d45a4928498fa6` |
| Pakket | `Notulist-2.13.0-win-x64.zip`, sha256 `19f4934660da85ec66d3b9cdfed14acde5989dc923edef8092498b2900083775` |
| Datum | 18 december 2026 |
| Omgeving | Windows 11 Pro (x64), .NET SDK 9.0.203; AI-diensten in testmodus (`NOTULIST_FAKE=1`, geen echte aanvragen) |
| Uitvoering | Kerntests uit de broncode van die commit; schermtests en installatietests op de exe en het installatiescript uit het zip-pakket (testinstallatie met `-Start`: versie `2.13.0+0d21584` start) |
| Testscripts | `docs/tests/ui_r01.ps1`, `docs/tests/r06_test.ps1`, `docs/tests/ui_agenda_niveaus.ps1`; testbestanden in `CoreTest/fixtures` |

## Resultaten

| Set | Resultaat |
|---|---|
| Kerntests (`CoreTest`, Release) | **212 geslaagd, 0 fouten** (lijst hieronder) |
| Kerntest Word: genummerde punten met opsomming eronder = hoofdpunten met subpunten | geslaagd |
| Kerntest PowerPoint: agendadia met 3 punten, dia's "Status: werkgroep 04/12/2026" worden subpunten van Status (datum weg) | geslaagd |
| Kerntest tekst: opsommingstekens onder genummerde punten en "3.1" zijn subpunten; alleen opsommingstekens = hoofdpunten | geslaagd |
| Schermtest Subpunten (`status-secties.pptx`): vinkje aan, subpunten ingesprongen; subpunt aanduiden geeft "Status › werkgroep A" en kopje "### werkgroep A"; vinkje uit = alleen hoofdpunten, huidig punt valt terug op het hoofdpunt; keuze bewaard | geslaagd |
| Schermtest lange agenda (30 punten): begint met alleen de 10 hoofdpunten, vinkje aan toont alles | geslaagd (debug-build) |
| Schermtest PowerPoint zonder subpunten (`titels.pptx`): vinkje uitgeschakeld | geslaagd |
| R01 Schermtest reeks maken en verwijderen zonder schijf en zonder reddingslocatie | geslaagd |
| R06 Installatietest onderbroken installatie (A1, A2, B1, B2) | geslaagd |
| Schermtest notities geblokkeerd | geslaagd |
| Schermtest notities bewaard bij een andere vergadering openen en bij afsluiten | geslaagd (zie opmerking) |
| Schermtest archief | geslaagd |
| Testinstallatie van het pakket met `-Start` | geslaagd |

Opmerking notities: bij een tussentijdse uitvoering op de debug-build sloot het venster één keer niet binnen 15 s na de
sluitopdracht van het testscript (geen dialoogvenster open, notitie wel bewaard). Bij de herhaling en op het pakket
slaagde de test. Het afsluiten is in 2.13.0 niet gewijzigd.

Daarnaast is de agenda gecontroleerd met een echte statuspresentatie van een gebruiker (13 dia's, agendatabel
"01 | Status", zes statusdia's per werkgroep): resultaat Status met zes subpunten, Beslissingen, Varia. Die presentatie
is alleen lokaal gelezen en zit niet in de repository.

## Niet gedekt

- Geen echte AI-aanvragen (testmodus).
- Word-lijsten met een eigen lijststijl (bv. letters a, b, c op niveau 0) zijn niet apart getest.
- PowerPoint: alleen presentaties met titelvakken; dia's zonder titelvak worden geen (sub)punt.
- Een document kiezen via het Windows-bestandsvenster (bij de schermtest laadt Notulist de agenda rechtstreeks).
- De installatietests uit 2.11.2 voor "nieuwe versie sluit binnen 10 s", "huidige versie nog in gebruik" en "beschadigde
  config.json" zijn niet herhaald.

## Bijlage: geslaagde kerntests (212)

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
OK   Health.MissingModels: final_model: Het Gemini-model 'gemini-3-pro-preview' (eindtranscriptie) bestaat niet meer bij Google. Het standaardmodel is gemini-2.5-pro. | summary_model: Het Gemini-model
OK   Health.MissingModels: geen herstel als het standaardmodel ook weg is
OK   Health.TranscriptOk
OK   AiException.Describe: één regel
OK   AiException.QuotaBody
OK   AiException.ModelGone
OK   AiException.IsQuota: ook tijdelijk, ook ingepakt
OK   Docx heen en terug:
OK   PowerPoint met agendadia: hoofdpunten zijn de agendapunten, verborgen dia valt weg: Opening | Verslag vorige vergadering | Budget 2027 | Rondvraag
OK   PowerPoint zonder agendadia: diatitels (zonder titeldia) zijn de agendapunten, tabellen leesbaar: Welkom | Stand van zaken project | Planning
OK   PowerPoint: punt op een lager niveau van de agendadia is een subpunt
OK   Word: opsomming onder genummerde punten wordt subpunt: Gebed | Goedkeuring en opvolging verslag vorige vergadering | Project A | > Algemene stand van zaken | > Opvolging van de vorige actie | Pas
OK   PowerPoint: weinig agendapunten, subpunten uit de dia's "Status: werkgroep" (zonder datum): 01 Status | > werkgroep A | > werkgroep B | > communicatie | 02 Beslissingen | 03 Varia
OK   Tekst: opsommingstekens onder genummerde punten en 3.1 zijn subpunten: 1. Gebed | 2. Project | > Stand van zaken | > Opvolging | 3. Varia | > 3.1 Datum volgende vergadering
OK   Tekst: alleen opsommingstekens = hoofdpunten
OK   Oud .ppt-bestand: duidelijke melding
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
OK   Redding: audio veiliggesteld naast de instellingen, met uitleg: C:\Users\tomve\AppData\Local\Temp\claude\5c06d09ceac9878b\8204e7b1-5d72-4ce2-9493-70c93eea92d8\scratchpad\ctw\gered\2026-12-18 1005
OK   Redding: veiliggestelde audio is leesbaar
OK   R01 Reddingslocatie onbeschikbaar: veiligstellen faalt, beide stukken blijven in het geheugen
OK   R01 Na herstel: de audio staat alsnog volledig in de map van de vergadering
OK   Ontbrekende of kapotte metagegevens: stuk opnieuw te verwerken, lengte uit de wav: fout, fout
OK   Met herstel: die stukken worden opnieuw getranscribeerd
OK   Onvolledig is geen gewoon 'Klaar': ⚠ Klaar, maar onvolledig: de transcriptie is onvolledig: 1 van 2 delen zonder tekst (verwerking mislukt) (00:10–00:18); 1 van 2 delen afgekapt (00:00–00:1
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
OK   R05 Lege antwoorden voor alle delen met spraak: geen transcriptie die als volledig geldt: Eindtranscriptie niet gemaakt: geen enkel deel lukte (leeg antwoord voor een deel met spraak). De opname 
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
OK   Archief vraag: antwoord met bronnen, verwijzingen herkend: (testmodus) Antwoord op: Wat besloten we over het budget van de kerstmarkt? [M1] en [M2 00:05] | M1 2026-12-18 1006 Kerstmarkt ; M2 2026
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
OK   Instellingen: bewaren mislukt = false, waarde in het geheugen ongewijzigd: Access to the path 'C:\Users\tomve\AppData\Local\Temp\claude\5c06d09ceac9878b\8204e7b1-5d72-4ce2-9493-70c93eea92d8\scrat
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
