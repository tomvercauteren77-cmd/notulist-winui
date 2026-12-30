# Notulist (WinUI 3)

Windows-app (C#, WinUI 3) die een vergadering opneemt, in een ruimte of online, en er met Google Gemini een
transcriptie met sprekernamen van maakt, en daarna een samenvatting of verslag (Gemini, Claude of ChatGPT) als Word-document.
De gebruikershandleiding staat in `Notulist\Assets\Help.md` (in de app: Help of F1); installatie en API-sleutels in
`installer\LEESMIJ.txt`. Waarom de transcriptie alleen met Gemini gebeurt en OpenAI (ChatGPT) geen kandidaat is:
[`docs/keuze-ai.md`](docs/keuze-ai.md).

## Online vergaderingen (vanaf 2.1)

Vink **Ook computergeluid (online vergadering)** aan naast de microfoon. Notulist neemt dan ook op wat de computer
afspeelt (de andere deelnemers in Teams, Zoom, Meet ...), ook als dat via een headset gaat, en mengt dat met de
microfoon. Het geluid wordt opgevangen op alle actieve afspeelapparaten (WASAPI-loopback); een headset die pas tijdens
het gesprek verbindt of omschakelt, wordt binnen enkele seconden mee opgenomen. Gebruik het met een headset: met
luidsprekers vangt de microfoon de anderen nog eens op (dubbel geluid). Laat de deelnemers weten dat je opneemt.

Vul ook **Jouw naam** in (verschijnt naast het vinkje). Notulist houdt per 100 ms bij welk kanaal spraak geeft (eigen
microfoon, computer, beide) en geeft die tijdlijn mee aan Gemini: wat via de microfoon komt, is altijd jij; wat via de
computer komt, nooit. Dat maakt de sprekernamen veel betrouwbaarder dan alleen stemvoorbeelden. De tijdlijn staat per
stuk in `stukken\<nr>.kanaal.txt`, de verdeling per stuk in het logboek (vanaf 2.2).

## Niet verwacht (vanaf 2.3)

Rechtsklik op een naam bij Aanwezigen > **Niet verwacht (niet in het verslag)**. De naam (en het stemvoorbeeld) blijft
in de lijst, maar staat niet bij aanwezig of afwezig in het verslag; handig als dezelfde lijst dient voor verschillende
vergaderingen. Bewaard in `not_expected` in de instellingen tot je het terug omdraait; iemand toch aanvinken als
aanwezig heft het ook op.

## 2.16.4: analysetekst van Gemini weren

- Gemini geeft soms eerst een Engelse uitleg ("The user wants a literal transcription…", "Audio segment analysis:"), soms met
  het gesprek nog eens erachter. Notulist herkent dat (`Util.HasAnalysis`) en vraagt dat stuk één keer opnieuw, met een
  uitdrukkelijke opdracht. Dat geldt voor de live-tekst en de eindtranscriptie.
- Blijft het zo, dan gaat er geen tekst weg: het deel staat als *(onzeker)* in de transcriptie, met een Let op-regel.
- Wat iemand in de vergadering zegt, telt niet als uitleg: alleen regels zonder sprekernaam worden nagekeken.
- `CoreTest` weigert te starten zonder `NOTULIST_FAKE=1`, `NOTULIST_CONFIG` en `NOTULIST_DATA`, zodat de tests nooit op de
  eigen instellingen en vergaderingen draaien.

## 2.16.3: ander model als Gemini weigert

- gemini-3.8-flash heeft strengere ingebouwde controles dan 3.6-flash. Die slaan soms aan bij gewone vergaderingen
  (SAFETY of OTHER, zonder categorie) en luisteren niet naar `safetySettings`. Dezelfde opdracht gaat dan naar
  `gemini-3.6-flash` en zo nodig naar `gemini-3.5-flash-lite` (`Gemini.FallbackModels`), zoals Google aanraadt.
- Dat vervangt de nieuwe pogingen met een hogere temperatuur uit 2.16.2: die gingen weer naar hetzelfde model.
- Weigeren alle modellen, dan blijft de aanpak van 2.16.2: stuk per stuk, en de live-tekst waar het niet lukt.

## 2.16.2: Gemini-veiligheidsfilter (finishReason SAFETY)

- Elke Gemini-aanvraag zet de instelbare veiligheidsfilters uit; vergaderingen over gevoelige zaken (geweld, misbruik,
  scheldwoorden, persoonsgegevens) worden gewoon uitgeschreven. De vaste filters van Google blijven gelden.
- Weigert Gemini toch een antwoord, dan volgen twee nieuwe pogingen met een hogere temperatuur.
- Eindtranscriptie: een geweigerd deel wordt stuk per stuk opnieuw uitgeschreven; alleen een stuk dat geweigerd blijft,
  krijgt de live-tekst, met een Let op-regel.
- Samenvatting of verslag geweigerd: de melding raadt Claude of ChatGPT als schrijver aan.

## 2.16.1: drie codereviewrondes (ChatGPT) op 2.16.0

- Zonder live-transcriptie blijft live ook echt uit: de keuze staat meteen in info.json (herstel na een crash zette
  live anders weer aan), en Opnieuw, geredde audio of herstel sturen niets live; de assistent gaat dan uit.
- De eindtranscriptie gaat altijd voor: een live-antwoord dat later terugkomt wordt niet gebruikt; sluiten of
  heropenen zet stukken niet terug in de wachtrij; ook oude vergaderingen tonen "staat in de eindtranscriptie".
- Live-tabblad: eigen meldingen zonder live-transcriptie, en "afgesloten" ook bij een heropende vergadering.
- Live-achterstand: een stuk wordt hoogstens 3 keer uitgesteld; het tijdstip van binnenkomst overleeft een crash.
- Verbruik telt elke echte Gemini-aanvraag (ook nieuwe pogingen), wordt tussendoor bewaard en ook bij een mislukte
  verwerking.

## Nieuw in 2.16.0: praktijktest online vergadering

Na een online vergadering van 40 minuten waarin Gemini traag antwoordde (503, 40-90 s per stuk):

- **Live-transcriptie facultatief** (`live_transcription`, standaard aan): uit = de audio blijft lokaal tot het stoppen
  en gaat dan één keer naar Gemini; geen live-tekst, geen assistent. Geldt voor losse vergaderingen; per reeks aan te
  passen in het reeksmenu (`Series.Bool`, reeks zonder eigen keuze volgt de instelling). Niets extra op het hoofdscherm.
- **Assistent meteen aan** (`assistant_on`, standaard aan, ook per reeks).
- **Eenduidige eindstatus**: na het stoppen gaat de eindvoortgang voor op live-meldingen ("de opname loopt gewoon door"
  alleen nog tijdens de opname); de voortgang toont delen klaar en mislukt; het Live-tabblad meldt dat de eindverwerking
  bezig of klaar is, en stukken die alleen in de eindtranscriptie staan heten zo (`vervangen` in de stuk-json).
- **Verbruik per fase**: aantal aanvragen en minuten audio, live en eind, in het logboek en in info.json (`verbruik`).
- **Live bij een trage Gemini**: bij achterstand eerst het nieuwste stuk (`live_max_lag`, 120 s), live-time-out past
  zich aan (45-120 s), een verlopen aanvraag heet "time-out", geen microfoonwaarschuwing terwijl de anderen online praten.
- **Gids "Eerste stappen"** (Assets\Starten.md): opent bij de eerste start (nog geen vergaderingen, `guide_shown`), en
  via de handleiding (knop *Eerste stappen*).

## 2.15.1: lange spraak zonder pauze, inlezen

Uit twee extra codereviewrondes (ChatGPT) na 2.15.0:

- **Lange spraak zonder pauze** gold na ongeveer twee minuten als stilte en viel dan weg uit de eindtranscriptie. De
  ruisvloer stijgt nu alleen nog bij stilte of gelijkmatig geluid (zoals een ventilator). Nagemeten met 3,7 minuten
  echte spraak, ook sterk gecomprimeerd zoals bij een speakerphone.
- **Inlezen van een audiobestand**: niet twee keer tegelijk; eerst het bestand lezen, pas dan de huidige vergadering
  verlaten; een andere vergadering openen tijdens het inlezen annuleert zonder foutmelding; bij een volle schijf wordt
  ook de laatste audio bewaard.
- Een nieuw stuk audio telt pas als bewaard als ook zijn gegevens op schijf staan; de lijst met gemaakte documenten is
  veilig bij gelijktijdig lezen en schrijven.

## Nieuw in 2.15.0: na een praktijktest

Aanleiding: een praktijktest met een USB-speakerphone, een afgespeeld fragment en een lange stilte aan het eind.

- **Modellen voor nieuwe Google-sleutels**: eindtranscriptie en verslag standaard met gemini-3.8-flash (gemini-2.5-pro
  geeft 404 voor nieuwe projecten). Weigert Google een model, dan stelt de controle bij het opstarten het nieuwste
  beschikbare voor (**Voorgesteld model gebruiken**), ook als het standaardmodel zelf geweigerd wordt.
- **Stilte en achtergrondgeluid**: een stuk telt pas als spraak bij minstens 0,3 s aanhoudende klank; losse klikken of
  kloppen niet. Per stuk wordt bewaard hoeveel seconden spraak er was.
- **Verzonnen tekst**: de transcriptie wordt nagekeken tegen de gemeten spraak. Leeg antwoord bij stilte = stilte (geen
  "onvolledig" meer voor een lange stilte aan het eind); veel tekst bij bijna geen spraak = weggelaten en gemeld; meer
  woorden dan bij de spraak past, of een zin in een lus = gemarkeerd als *(onzeker)*. De opdracht aan Gemini zegt
  uitdrukkelijk niets te verzinnen en ruis of muziek niet als spraak te zien.
- **Actiepunten alleen bij een concrete afspraak**: nieuwe instelling (standaard uit).
- **Duidelijke melding bij problemen met Gemini**: overbelast (503), te veel aanvragen (429), time-out, geen verbinding of
  tegoed op, met het aantal wachtende en verwerkte stukken.
- **Geen live-aanvragen meer na het stoppen** zolang de eindtranscriptie loopt (minder belasting en kosten); mislukt
  ze, dan worden de wachtende stukken alsnog verwerkt.
- **Teams-opname (mp4) en mp3/m4a/wma/flac zonder ffmpeg**: het geluid wordt met Windows zelf gelezen.
- Agenda: een leeg "Aanwezig:" met een lege regel ervoor verbergt de genummerde agenda niet meer.
- Codereview (ChatGPT): weggelaten tekst blijft als citaat in de transcriptie staan en wordt alleen weggelaten bij zo goed
  als geen spraak (stille sprekers blijven staan, als onzeker); twee korte antwoorden ("ja") gaan mee; een zin in een lus
  ook op één regel herkend (afkortingen als "bv." en uren als "17.30 u." breken een zin niet); live-stukken na de
  eindtranscriptie niet meer als fout; lange bestanden worden per seconde ingelezen, en een bestand dat halverwege
  stukloopt, laat geen halve vergadering achter.

## 2.14.1: bewaren als een bestand even bezet is

- Een bestand bewaren terwijl een ander het net leest (het archief, een virusscanner) liet Windows even weigeren
  ("Access to the path is denied"); in een achtergrondtaak kon dat de app doen vastlopen. Notulist probeert het nu
  kort opnieuw. Lukt het na een halve seconde nog niet, dan volgt de gewone foutmelding.

## Nieuw in 2.14.0: agendapunt hoofd- of subpunt maken

- **Rechtsklik** op een agendapunt: Nu bespreken, Hoofdpunt maken, Subpunt maken (onder het hoofdpunt erboven, met
  zijn subpunten). De indeling wordt bij de vergadering bewaard (document agenda_niveaus) en gaat mee naar de AI voor
  het verslag en de assistent. Een andere agenda kiezen of de agenda wissen begint opnieuw.
- Derde codereview: agenda na een kop "## Agenda" stopt bij de volgende kop "##"; "3.1" na een lege regel of tekst
  is geen subpunt; namenlijst na "Aanwezig:" ook met een lege regel ertussen; "Overzicht" als titel; PowerPoint: een
  tekstvak met één regel houdt zijn niveau, dubbele punten ("01 Status", "02 Status") krijgen geen geraden subpunten;
  eigen indeling die niet (meer) bij de agenda past wordt genegeerd; menu ook met de menutoets; geen dubbele wijziging
  tegelijk; het verslag maakt van subpunten geen eigen koppen.
- Vierde codereview: na een regel "Agenda" winnen losse regels van een lijstje elders; een kop van een hoger niveau
  sluit de agenda af (ook na een gewone regel Agenda); punten als kop van hetzelfde niveau als "## Agenda"; een
  namenlijst stopt bij de lege regel na de namen; PowerPoint-agenda in losse tekstvakken op niveau 2.
- Vijfde codereview: losse regels direct na "Agenda" blijven de agenda als er verderop een kop of "Bijlagen:"
  volgt; genummerde bijlagen en namen onder "Bijlagen:" of "Aanwezig:" tellen niet mee.
- Bevat ook de verbeteringen uit twee codereviews op de agenda (hieronder, 2.13.1 is niet apart uitgebracht).

## 2.13.1: codereview agenda

- Geen valse subpunten meer bij een agenda die volledig ingesprongen is, "1.1" zonder punt 1, een kop "Agenda" boven
  de punten, of opsommingen na gewone tekst; dia's zonder titel geven geen punten "Dia 1".
- PowerPoint: agendadia met alles op een lager niveau, secties ("Status: ..." alleen in de sectie Status),
  "01 Status" en "02 Status" apart. Word: lijst na een lege regel of tabel, lijstoverschrijvingen, beschadigde
  lijstopmaak, tabellen in tabellen.
- Notities: hetzelfde subpunt onder een ander hoofdpunt krijgt een eigen kopje.
- Tweede review: de agenda begint na een regel "Agenda" (wat erboven staat telt niet); lijsten worden per blok gelezen;
  "1.1" is alleen een subpunt van punt 1; namen na "Aanwezig:" zijn geen agendapunten; Word-agendatabel "01 | Status";
  PowerPoint: datumvak op de agendadia, niveaus per tekstvak, één dia "Status: ..." in de sectie volstaat,
  "02 Status: ..." is geen subpunt van "01 Status".

## Nieuw in 2.13.0: agenda met subpunten

- **Twee niveaus**: subpunten uit Word (opsomming onder genummerde punten, lijstniveaus), tekst ("3.1", ingesprongen,
  opsommingstekens) en PowerPoint (lager niveau op de agendadia). Heeft een agendadia maar een paar punten, dan worden
  dia's als "Status: werkgroep" subpunten van Status (datum achteraan valt weg).
- **Vinkje Subpunten** boven de agenda: aan = punten en subpunten (ingesprongen), uit = alleen hoofdpunten. Onthouden;
  een agenda van meer dan 16 punten begint met alleen de hoofdpunten.
- Een subpunt aanduiden zet "Hoofdpunt › subpunt" in de tijdlijn voor het verslag en een kopje "### subpunt" in de notities.

## 2.12.0: PowerPoint als agenda

- **Agenda uit PowerPoint (.pptx)**: heeft de presentatie een dia *Agenda* (of *Dagorde*, *Programma*), dan worden de
  hoofdpunten daarvan de agendapunten; anders is elke diatitel een punt (titeldia en verborgen dia's niet). Tabellen
  en de tekst van de dia's gaan mee als achtergrond voor het verslag. Een oud .ppt-bestand geeft een duidelijke melding.
- Bevat ook de fixes van 2.11.3 hieronder (die versie is niet apart uitgebracht).

## 2.11.3: acceptatievoorwaarden

- **Gemini**: ook een niet-leeg antwoord zonder geldige afsluitreden telt niet als volledig (R05).
- **Installatie**: werd een vorige installatie onderbroken (installatiemap al opzij gezet, of nieuwe versie nog niet
  bevestigd), dan blijft de laatst werkende versie bewaard en wordt ze teruggezet in plaats van gewist (R06).
- **Tests**: reeks maken en verwijderen terwijl audio niet op schijf kan en de reddingslocatie onbeschikbaar is (R01),
  op scherm en in de kerntests. Testverslag: `docs/testverslag-2.11.3.md`.

## Nieuw in 2.11.2: code-review door ChatGPT

- **Verslagen, documenten en instellingen** worden atomair geschreven: een crash of volle schijf laat nooit een half
  bestand achter, en de vorige .docx blijft staan tot de nieuwe volledig is.
- **Instellingen**: mislukt het bewaren, dan wordt dat gemeld en blijft de oude waarde (geen opnames verwijderen op basis
  van een termijn die niet bewaard is). Een onleesbare `config.json` wordt eerst apart gezet (`config.beschadigd-….json`)
  en gemeld, in plaats van bij de volgende wijziging overschreven.
- **Reeks hernoemen**: vergaderingen die niet aangepast konden worden, worden gemeld, met opnieuw proberen. Een instelling
  van een onbestaande reeks maakt die niet meer opnieuw aan.
- **Gemini**: een antwoord zonder afsluitreden telt niet als volledig; een leeg live-antwoord voor een stuk met spraak
  ook niet.
- **Quotumpauze**: alleen een aanvraag die na de quotumfout vertrok, kan de pauze opheffen.
- **Acties** worden door dezelfde gekozen schrijver uit het verslag gehaald (niet langer altijd door Gemini). De schrijver
  wordt bij de start vastgelegd, ook als je de keuze intussen wijzigt.
- **Tweede ronde (ChatGPT)**: elke mislukte bewaring van een instelling wordt gemeld; schrijverkeuze, nieuwe of
  verwijderde reeks en het terugzetten van de bewaartermijn reageren erop. Een reeks hernoemen past ook vergaderingen
  aan die nog in het geheugen zijn (bv. een verslag op de achtergrond). Afsluiten stelt audio veilig zoals wisselen
  dat doet. Een andere vergadering openen wijzigt ze pas nadat de huidige veilig verlaten is. `acties.md` atomair.
  Kan een onleesbare `config.json` niet apart gezet worden, dan bewaart Notulist tot een herstart niets.
- **Derde ronde (ChatGPT)**: notities en acties worden bewaard telkens je een vergadering verlaat (niet alleen om de
  ± 2 s); een reeks kiezen die niet bewaard kan worden, zet de lijst terug; een reeks hernoemen terwijl een vergadering
  net haar gegevens bewaart, laat de nieuwe naam staan.
- **Vierde ronde (ChatGPT)**: ook reeks wisselen en afsluiten bewaren eerst notities en acties (met opnieuw proberen);
  acties tellen pas als bewaard als dat lukte; een nieuwe reeks die niet als huidige bewaard kan worden, wordt gemeld.
- **Vijfde ronde (ChatGPT)**: notities bewaren gooit nooit meer een fout (ook niet bij Stoppen of het automatisch bewaren
  om de ± 2 s): één melding in de statusbalk, en na herstel worden ze alsnog bewaard. Een mislukte schrijfbeurt telt
  niet meer als bewaard (notities, documenten). Aanwezigen bewaren en opnieuw transcriberen melden een fout netjes.
- **Zesde ronde (ChatGPT)**: notities die (nog) niet geschreven kunnen worden, komen toch in het verslag of de samenvatting;
  het bestand wordt opnieuw geschreven tot het lukt. Een notitiefout wordt per vergadering opnieuw gemeld. Een document
  dat niet bij de vergadering bewaard kan worden, geeft een melding en er verandert niets.
- **Zevende ronde (ChatGPT)**: een document (agenda, vorig verslag, sjabloon) toevoegen of wissen bij een open vergadering
  wordt eerst bewaard; lukt dat niet, dan blijven scherm en vergadering ongewijzigd. Een sjabloon dat niet voor de reeks
  onthouden kan worden, wordt zo gemeld.
- **Achtste ronde (ChatGPT)**: een document wijzigen terwijl de verwerking op de achtergrond bewaart, kan niet meer botsen
  (gedeeld slot); een mislukt wissen zegt duidelijk dat de vergadering het document houdt.
- **Installatie**: ook als Windows de nieuwe versie weigert te starten, komt de vorige terug; hernoemen probeert enkele
  keren opnieuw (virusscanner).

## Nieuw in 2.11.1: tweede technische review

- **Reeks nieuw of verwijderen** bewaart eerst audio die nog niet op schijf staat (zoals bij wisselen); lukt dat niet,
  dan gebeurt er niets.
- **Reeks hernoemen** past `reeks` in `info.json` van de eerdere vergaderingen aan; een verwijderde reeks houdt haar
  opnames (de algemene termijn geldt er niet voor).
- **Bewaartermijn**: geen audio weg bij een onvolledige transcriptie.
- **Quotum**: een proefaanvraag die zonder uitsluitsel mislukt (netwerk, annuleren) blokkeert niet langer; na de
  wachttijd mag er vanzelf een nieuwe.
- **Volledigheid**: leeg Gemini-antwoord zonder afsluitreden, Claude- of ChatGPT-stream zonder afsluiting, leeg
  antwoord voor een deel met spraak, afgekapt of onvolledig actie-antwoord: geen van alle telt nog als gelukt.
- **Archiefvraag**: eerst bevestigen wat er naar welke dienst gaat; geen stille terugval op Gemini.
- **Installatie**: de vorige versie blijft staan tot de nieuwe goed start (anders wordt ze teruggezet en gestart);
  Notulist wordt nooit meer geforceerd afgesloten.

## Nieuw in 2.11: archief, spreektijd en bewaartermijn

- **Archief** (tabblad): zoeken in alle transcripties, verslagen, samenvattingen en notities (lokaal, zonder AI), met een
  sprong naar het juiste moment in de opname. **Vraag stellen** laat de gekozen schrijver een vraag over meerdere
  vergaderingen beantwoorden, met klikbare bronnen.
- **Spreektijd** per deelnemer (tabblad Transcriptie), geschat uit de transcriptie.
- **Bewaartermijn** per reeks (`series.<naam>.audio_dagen`) of zonder reeks (`audio_days`): de audio van afgewerkte
  vergaderingen gaat na die termijn naar de prullenbak; transcriptie en verslag blijven.

## Nieuw in 2.10: betrouwbaarheid (technische review)

- **Vergadering wisselen** (nieuw, openen, reeks, bestand inlezen): de live-verwerking van de vorige vergadering stopt
  echt (geen achtergrondtaken meer die blijven lopen). Audio die nog niet op schijf stond, wordt eerst bewaard of
  anders veiliggesteld in `%LOCALAPPDATA%\Notulist\gered\`; lukt geen van beide, dan blijft de vergadering open.
- **Volledigheid**: afgekapte, geweigerde of lege AI-antwoorden tellen niet meer als gelukt. Transcriptie en verslag
  krijgen bovenaan een **Let op:**-regel met de betrokken tijden, en de status is "Klaar, maar onvolledig".
- **Quotum of tegoed op**: één gedeelde pauze per dienst (Gemini, Claude, ChatGPT) met één proefaanvraag, en
  `Retry-After` wordt gerespecteerd. Claude-fouten worden per soort herkend (tegoed, sleutel, tijdelijk).
- **Acties**: een onbruikbaar antwoord laat de bestaande lijst staan en wordt gemeld.
- **Stukken zonder metagegevens** worden niet langer als "klaar" geopend, maar opnieuw verwerkt.
- **Update**: alleen met SHA-256-controle, in een eigen tijdelijke map, met nagekeken pakket; niet als er intussen
  een vergadering loopt. De installatie kopieert eerst naast de oude versie en zet die terug als iets mislukt.
- opname.wav wordt stap voor stap geschreven (niet meer volledig in het geheugen), het logboek verbergt
  sleutelachtige tekst, en Help beschrijft welke gegevens naar welke dienst gaan.

## Nieuw in 2.10: ChatGPT als alternatief voor Claude

- **Schrijver**: naast Gemini en Claude kan ook **ChatGPT** (OpenAI) de samenvatting of het verslag schrijven
  (`writer` = `openai`, `openai_model` standaard `gpt-6.3-astra`, `openai_effort` standaard `high`).
- **Assistent**: `assistant_model` mag een Claude- of een ChatGPT-model zijn (bv. `gpt-6.2-sol`); de dienst volgt uit
  de modelnaam. Met alleen een OpenAI-sleutel gebruikt de assistent vanzelf ChatGPT, met alleen een Anthropic-sleutel
  vanzelf Claude.
- **Sleutel**: `OPENAI_API_KEY` (omgevingsvariabele van de gebruiker), in te vullen en te testen bij Instellingen.
  Een ChatGPT-abonnement dekt API-gebruik niet.
- **Techniek**: `ChatGpt` in `Core\Ai.cs` gebruikt de Responses API rechtstreeks over HTTP (streaming,
  `store: false`, geen extra pakket). Tegoed op (429 *quota*) en weigeringen worden herkend zoals bij Gemini en Claude.
  De controle bij het opstarten kijkt ook na of de gekozen ChatGPT-modellen nog bestaan.
- De **transcriptie** blijft bij Gemini; zie [docs/keuze-ai.md](docs/keuze-ai.md).

## Nieuw in 2.6

- **Handleiding**: knop *Help* of **F1** opent `Notulist\Assets\Help.md` in een eigen venster (ook *Openen in Word*).
  Pas bij nieuwe functies ook die handleiding aan. Tabellen in markdown worden nu als raster getoond (ook in verslagen).
- **Microfoon testen** (knop *Testen* naast de microfoon): 3 s stilte, 7 s een zin voorlezen, en optioneel 2 s een toon
  (headset: wordt het computergeluid opgevangen, hoeveel lekt er in de microfoon). Oordeel met advies, terugluisteren.
  Per microfoon bewaard in `config.json` › `mic_calibration` en toegepast: digitale versterking (1-4x, doel RMS 0,08),
  spraakdrempel tussen ruis en stem (knippen, stiltewaarschuwing, kanaalherkenning) en de lekverhouding van de headset.
  Een mislukte test (geen spraak, gedempte microfoon) wordt niet bewaard. Bolletje bij *Testen*: groen = goed, oranje = aanpassen.
- **2.6.4**: de titelbalk volgt licht/donker van Windows. Na het verwerken kan je de *Vergaderreeks* (en ⋯) weer kiezen;
  een andere reeks begint dan meteen een nieuwe vergadering (de afgewerkte blijft bewaard, zie *Vergadering openen*).
- **2.7.0 Instellingen** (tandwiel rechtsboven of **Ctrl+,**; `MainWindow.Settings.cs`): API-sleutels (invullen, testen,
  verwijderen; bewaard als gebruikersomgevingsvariabele, nooit getoond), voorkeursmicrofoon, computergeluid, eigen naam,
  stiltewaarschuwing, **taal** van de vergadering (`language`: nl-BE, nl-NL, en, fr, de, multi) en van samenvatting/verslag
  (`output_language`, leeg = zelfde), schrijver, Claude-model en -denkniveau, Gemini-modellen, opslagmap en wachttijd zonder
  internet. Help en Instellingen zijn nu icoonknoppen die altijd rechts zichtbaar blijven.
- **2.8.0 AI-assistent** (tabblad *Assistent*, alleen met een Anthropic-sleutel; `Core\Assistant.cs`,
  `MainWindow.Assistant.cs`): aan/uit-schakelaar; actief vraagt hij bij nieuwe live-tekst, hoogstens om de
  `assistant_interval_seconds` (90), Claude (`assistant_model`, standaard `claude-sonnet-5-5`, denkniveau laag, gestreamd)
  om suggesties over het laatste gespreksonderwerp. Mee: live-transcriptie met tijden en agendapunten (de laatste 120.000
  tekens), agenda, notities, open acties en de vorige 4 suggesties. *Nu vragen* (F9) of een eigen vraag kan altijd.
  Bewaard in `assistent.md`; niet in het verslag.
- **2.8.1 Foutafhandeling** (`App.xaml.cs`, `Log.Crash`/`Log.Step` in `Core\Config.cs`, `MainWindow.Trace.cs`): een fout in de
  interface sluit Notulist niet meer af (`Handled`), maar komt volledig in het logboek (soort, HRESULT, stapelspoor,
  onderliggende fouten) met de laatste 40 handelingen (klikken, tabbladen; geen tekst). Ook fouten op achtergrondthreads en
  vergeten taken. Startregel met datum, versie en Windows-build; logboek roteert bij 5 MB. Crash bij acties weghalen: in WinUI
  2.6.5 op Windows 26300 geeft het eerste weghalen van een actierij nadat er ergens een keuzelijst open was (bv.
  *Vergaderreeks*) één `LayoutCycleException`, wat de rij ook bevat (tekstvakken, keuzelijst, tooltips, focus en
  `ScrollViewer` uitgesloten). Die werd niet opgevangen, dus Notulist sloot. Nu wordt ze gelogd en hersteld (geen melding);
  daarnaast haalt weghalen na de klik alleen die rij weg en herbouwt een statuswijziging de tabel niet meer terwijl de
  keuzelijst dichtklapt. Fouten in `DispatcherQueue`-callbacks (die niet bij `UnhandledException` komen) gaan via `OnUi`.
  Test: in testmodus werpt `NOTULIST_TEST_CRASH=<seconden>` na zoveel seconden een fout op in de interface.
- **2.8.2 Audio robuuster** (na een code-review): de microfoon geeft een duidelijke fout als hij niet binnen 10 s opent
  (vroeger ging de app na 3 s door alsof de opname liep). Faalt het openen halverwege, dan worden de buffers eerst
  teruggevraagd (`waveInReset`, `waveInUnprepareHeader`) en pas na een gelukte `waveInClose` vrijgegeven; geheugen dat
  Windows nog vasthoudt, wordt nooit vrijgegeven. Computergeluid: float of geheel getal volgt uit het subformaat van
  `WAVE_FORMAT_EXTENSIBLE` (niet uit "32 bit"); onbekende formaten worden overgeslagen met een logregel
  (`SystemAudio.KindOf`/`ToMono`, getest in CoreTest 11). De zoektimer voor nieuwe apparaten overlapt zichzelf niet meer,
  zodat een traag apparaat niet dubbel gemengd wordt.
- **2.8.3** (tweede review): weigert Windows een microfoonbuffer terug te nemen (`waveInAddBuffer`, bv. microfoon
  losgekoppeld), dan stopt de opnamethread met een logregel (`Recorder.Failure`). Vroeger bleef die buffer "klaar" en werd
  dezelfde audio telkens opnieuw doorgegeven, zodat de bewaking (3 s geen audio → opnieuw starten) niet reageerde. Na een
  time-out bij het openen wacht `Start()` nog tot 2 s op de opnamethread. Computergeluid: een opname die niet start of niet
  wordt toegevoegd, wordt altijd vrijgegeven, en buiten het slot (`Dispose` wacht op de opnamethread, die in `OnData` het
  slot nodig heeft).
- **CI** (`.github/workflows/ci.yml`): bij elke push naar `main` en elke pull request bouwt een Windows-runner de app met
  `installer\build.ps1` en draait CoreTest met `NOTULIST_NO_HARDWARE=1` (microfoon-, afspeel- en computergeluidtests
  overgeslagen; die draai je lokaal). Echte microfoons, headsets, loskoppelen en meerdere afspeelapparaten test je met
  de hand volgens [`docs/hardwaretests.md`](docs/hardwaretests.md), vóór een release.
- `Recorder` is eenmalig: één `Start` per object (een tweede geeft een fout); maak voor elke opname een nieuwe.
- **2.8.5 Vastlopen bij acties weghalen**: de echte oorzaak van de `LayoutCycleException` uit 2.8.1 was de `Padding` op de
  `ScrollViewer` rond `ActionsPanel` (de conclusie "ScrollViewer uitgesloten" hierboven klopte niet). Het eerste weghalen
  van een rij gaf een layoutlus, ook zonder keuzelijst; met twee acties kon Notulist daarna vastlopen. Nu een marge op de
  `StackPanel` in plaats van padding op de `ScrollViewer`: geen layoutlus meer (UI-test: telkens twee acties toevoegen en de
  eerste of laatste weghalen, drie rondes). Een `LayoutCycleException` wordt nu ook gemeld in de statusbalk.
- **2.8.6 Geen audio of transcriptie meer kwijt**: afsluiten tijdens de opname schrijft het lopende stuk (tot 30 s)
  nog weg, zodat herstel het terugvindt. Lukt het wegschrijven van een stuk niet (schijf vol, map onbereikbaar), dan
  blijft het in het geheugen (`Meeting.SaveUnsaved`), wordt het opnieuw geprobeerd en staat er een waarschuwing in beeld;
  de eindverwerking wacht tot alles op schijf staat en afsluiten vraagt eerst om opnieuw te proberen. De
  eindtranscriptie valt niet meer terug op live-tekst bij een fout in de instellingen (`AiException.Setup`: sleutel,
  toegang, model) of als geen enkel deel lukte: dan geen `transcriptie.md`, zodat ze later opnieuw gemaakt wordt.
  `transcriptie.md` en de stukken worden atomair geschreven.
- **2.8.7 Compacte agenda**: de agendapunten zijn even hoog als een regel in *Mijn notities* (de standaard
  minimumhoogte van 40 px per ListView-rij is weg), zodat je meer punten tegelijk ziet.
- **2.9.0 Controle bij opstart** (`Core/Health.cs`): op de achtergrond kijkt Notulist na of de Gemini-sleutel aanvaard
  wordt, of de gekozen Gemini-, Claude- en ChatGPT-modellen nog bestaan (lijst van Google, Anthropic en OpenAI), en doet een echte
  proeftranscriptie van een gesproken zinnetje (`Assets/proefzin.wav`, 7 s) met het live- en het eindmodel. Alles goed:
  een groene statusregel. Een probleem: een melding, met *Standaardmodel gebruiken* als een gekozen model verdwenen is.
  Alles staat in `notulist.log`. Handmatig: `CoreTest --controle <map met Assets>`. In de modellijst is het
  ingetrokken `gemini-3-pro-preview` vervangen door `gemini-3.1-pro-preview`.
- **2.9.0 Updates** (`Core/Updater.cs`): bij het opstarten vraagt Notulist de nieuwste release op bij GitHub
  (publieke repo, geen sleutel). Is die nieuwer en loopt er niets, dan de vraag *Installeren / Later / Deze versie
  overslaan* (`skip_version` in `config.json`). Installeren: de `-win-x64.zip` downloaden, grootte en SHA-256 (het
  `digest` van GitHub) nakijken, uitpakken in `%TEMP%\Notulist-update` en `install.ps1 -NoKey -WaitPid <pid> -Start`
  van de nieuwe versie starten; dat wacht tot Notulist dicht is, installeert in dezelfde map en start Notulist
  opnieuw. Alleen een geïnstalleerde Notulist (met `install.ps1` naast de exe) werkt zichzelf bij. Een release moet
  dus altijd de zip `Notulist-<versie>-win-x64.zip` als bijlage hebben. Tests: `NOTULIST_UPDATE_FEED` (alleen met
  eigen `NOTULIST_CONFIG`) wijst naar een nepserver.
- **2.9.0 Lessen uit het logboek van 16/12/2026** (vergadering van 2u40 op een tweede laptop met een nieuw
  Google-project):
  - `gemini-2.5-flash` gaf daar 404 *"no longer available to new users"*: het standaard-livemodel is nu
    `gemini-3.5-flash` (proef: zelfde kwaliteit, 1,4–2,8 s per stuk). Staat een model wel in de lijst van Google maar
    weigert het je sleutel, dan vangt de proeftranscriptie dat op en biedt *Standaardmodel gebruiken* aan (voor elke
    instelling met dat model). Het samenvattingsmodel krijgt een korte proefvraag als het een ander model is.
  - Tegoed op (429 *exceeded your current quota*, 402 *prepayment credits are depleted*): ~1.200 nutteloze pogingen
    in 20 minuten, en 83 live-stukken op "fout" (402 gold als blijvend). Nu: `AiException.Quota`, geen snelle
    herhalingen, live-stukken wachten (30 s tot 3 min) en worden na het opwaarderen vanzelf verwerkt, en de
    statusregel zegt *tegoed of quotum op* in plaats van *geen verbinding*.
  - Foutantwoorden staan als één regel in het logboek (`AiException.Describe`) in plaats van een JSON-blok van vijf
    regels; de live-regels noemen het model en de eindverwerking schrijft welke modellen ze gebruikt.

## Nieuw in 2.5

- **Vergaderreeksen**: keuzelijst *Vergaderreeks* bovenaan, met ⋯ voor nieuw/hernoemen/verwijderen. Per reeks
  (in `config.json` onder `series`): deelnemers, *niet verwacht*, woordenlijst, samenvatting/verslag, een **sjabloon**
  (Voorbereiding › Documenten › Sjabloon: opbouw en stijl van het verslag) en de laatste vergadering. Kies je de reeks,
  dan staan het vorig verslag en de open acties van de vorige keer klaar. Zonder reeks werkt alles zoals voorheen.
- **Acties en beslissingen** (tabblad *Acties*): na het verslag of de samenvatting haalt Gemini Flash ze eruit als
  JSON (`acties.json`, leesbaar in `acties.md`): wie, wat, tegen wanneer, status (open/lopend/afgerond). Aanpassen kan
  in de tabel; eigen aanpassingen blijven staan bij *Opnieuw ophalen*. Open acties gaan naar de volgende vergadering
  van de reeks; het verslag geeft er de stand van zaken van.
- **Bewaking van de opname**: niveaumeters *Mic* en *PC*; een waarschuwing (en knipperende taakbalk, geen geluid)
  als de microfoon `silence_warn_seconds` (30) geen signaal geeft, in de ruimte geen spraak opvangt, of als bij een
  online vergadering het computergeluid zwijgt terwijl jij ook niet spreekt. Komt er 3 s helemaal geen audio
  (slaapstand, losgekoppeld), dan start de opname vanzelf opnieuw.
- **Herstel**: elk stuk staat met zijn metagegevens (`stukken\<nr>.json`) op schijf en `info.json` heeft een
  `status` (*opname*/*gestopt*). Na een crash stelt Notulist voor om verder op te nemen of te verwerken.
  Netwerkfouten: live-stukken blijven in de wachtrij en worden opnieuw verstuurd; de eindverwerking wacht tot
  `network_wait_seconds` (900) op de verbinding voor ze de live-tekst gebruikt.
- **Vergadering openen**: recente vergaderingen of een andere map. Transcriptie *Bewerken*, *Sprekers hernoemen…*
  (bv. Onbekend → Bert), *Opnieuw transcriberen*, en het verslag opnieuw maken. De vorige transcriptie blijft als
  `transcriptie.vorige.md`.
- **Naluisteren**: ▶ voor elke regel in de transcriptie en het live-tabblad speelt de opname vanaf dat moment
  (2 s ervoor). De tijd per regel van de eindtranscriptie is een schatting (koppeling met de live-stukken van
  15-30 s). Tijdens de opname kan dat alleen in pauze.

## Installeren op een andere laptop

`dist\Notulist-<versie>-win-x64.zip` uitpakken en **`install.cmd`** dubbelklikken. Python of .NET zijn niet nodig:
.NET 9 en de Windows App SDK zitten in het pakket. Geen beheerdersrechten nodig. Zie `installer\LEESMIJ.txt`.

## Bouwen

Vereist: .NET 9 SDK (Windows).

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1          # x64-zip in dist\
powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Arm64   # ook een ARM64-zip
```

Versie: `<Version>` in `Notulist\Notulist.csproj`. Het build-script kopieert `Notulist.pri` en de `.xbf`-bestanden zelf
naar de publicatie: `dotnet publish` laat die bij een WinUI-app zonder MSIX weg, en dan start het venster niet.

Kerntest zonder venster (testmodus, geen echte AI-aanroepen; ook de Claude- en ChatGPT-aanvragen tegen een lokale nepserver):

```powershell
$env:NOTULIST_FAKE='1'; $env:NOTULIST_CONFIG="$env:TEMP\nt\config.json"; $env:NOTULIST_DATA="$env:TEMP\nt\data"
dotnet run --project CoreTest -- "$env:TEMP\nt"
```

## Opbouw

| Bestand | Inhoud |
|---|---|
| `Notulist\MainWindow.xaml(.cs)` | het venster: opnameband, voorbereiding (aanwezigen, woordenlijst, documenten, na afloop), agenda, notities, tabbladen Live/Transcriptie/Samenvatting/Verslag |
| `Notulist\Render.cs` | markdown en live-tekst tonen in een RichTextBlock |
| `Notulist\Core\Meeting.cs` | één vergadering: live stukken, eindtranscriptie, samenvatting/verslag, map en `info.json` |
| `Notulist\Core\Ai.cs` | Gemini (REST via HttpClient), Claude (officiële Anthropic C#-SDK, streaming, `fallbacks: default`) en ChatGPT (Responses API via HttpClient, streaming) |
| `Notulist\Core\Prompts.cs` | opdrachten, deelnemers en agendapunten uit documenten, stemvoorbeelden |
| `Notulist\Core\DocxIO.cs` | .docx lezen en markdown naar .docx schrijven (zonder extra pakketten) |
| `Notulist\Audio\WaveIn.cs` | microfoon via winmm (16 kHz mono) en het knippen op stiltes |
| `Notulist\Audio\SystemAudio.cs` | computergeluid via WASAPI-loopback (NAudio), naar 16 kHz mono, gemengd bij de microfoon |
| `Notulist\Core\Actions.cs` | acties en beslissingen: ophalen, samenvoegen, meenemen, `acties.json`/`acties.md` |
| `Notulist\Core\Series.cs` | vergaderreeksen en instellingen per reeks |
| `Notulist\Core\Timing.cs` | tijd per regel van de transcriptie schatten (naluisteren) |
| `Notulist\Audio\Monitor.cs` | kanaalbewaking (stilte, geen signaal) en afspelen |
| `Notulist\Core\Config.cs` | `%LOCALAPPDATA%\Notulist\config.json`, sleutels, logboek |
| `Notulist\Core\Language.cs` | taal van de vergadering en van samenvatting/verslag |
| `Notulist\MainWindow.Settings.cs` | instellingenvenster |
| `Notulist\MainWindow.Trace.cs` | spoor van handelingen voor het logboek, melding na een opgevangen fout |
| `Notulist\Core\Assistant.cs`, `Notulist\MainWindow.Assistant.cs` | AI-assistent tijdens de vergadering (Claude of ChatGPT) |

Pakketten: `Microsoft.WindowsAppSDK.WinUI`, `Microsoft.Windows.SDK.BuildTools`, `Anthropic`, `NAudio.Wasapi`.

## Instellingen en tests

- Instellingen in `%LOCALAPPDATA%\Notulist\config.json`, logboek in `%LOCALAPPDATA%\Notulist\notulist.log`.
- Omgevingsvariabelen voor tests: `NOTULIST_FAKE=1` (geen AI-aanroepen), `NOTULIST_CONFIG`, `NOTULIST_DATA`,
  `NOTULIST_DEMO="agenda.docx;vorig_verslag.docx"`. Met `NOTULIST_CONFIG` bewaart *Instellingen* sleutels alleen in
  het proces (en leest het geen sleutels uit de Windows-omgeving), zodat tests de echte sleutels nooit overschrijven.
