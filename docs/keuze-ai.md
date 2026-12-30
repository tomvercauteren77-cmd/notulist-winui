# Keuze van de AI-diensten

*Beslist op 7 december 2026; aangepast op 17 december 2026 (ChatGPT als alternatief voor Claude).*

## Wat Notulist gebruikt

| Taak | Dienst | Instelling (standaard) |
|---|---|---|
| Live-tekst tijdens de opname | Google Gemini | `live_model` (gemini-3.5-flash; 2.5-flash is sinds december 2026 dicht voor nieuwe Google-projecten) |
| Eindtranscriptie met sprekernamen | Google Gemini | `final_model` (gemini-3.8-flash) |
| Samenvatting of verslag | Gemini, Claude of ChatGPT | `writer`, `summary_model`, `claude_model`, `openai_model` |
| Assistent tijdens de vergadering | Claude of ChatGPT | `assistant_model` |

De **transcriptie gebeurt alleen met Gemini**. Voor het schrijven en de assistent kun je kiezen tussen Gemini, Claude en
ChatGPT (de assistent: Claude of ChatGPT).

## Waarom alleen Gemini voor de transcriptie

Gemini doet in **één opdracht** alles wat Notulist van een transcriptie verwacht. Het krijgt het geluid samen met:

- de namen van de aanwezigen en hun stemvoorbeelden (`stemmen\*.wav`, zoveel als er deelnemers zijn);
- de woordenlijst met namen en vaktermen (bv. KLIKT, LPG, Vredeslicht);
- de taal (nl-BE), de tekst van het vorige fragment als context;
- bij online vergaderingen: een tijdlijn van wie via de eigen microfoon en wie via de computer sprak.

(Zie `Prompts.TranscribeParts`.)

Daarmee schrijft het Vlaamse spraak uit, wijst het de sprekers bij naam aan en spelt het de vaktermen juist. Een tweede
dienst voor dezelfde taak brengt een extra sleutel, een extra factuur en extra code mee, zonder aantoonbare winst.

## ChatGPT: wel voor het schrijven, niet voor de transcriptie

Op 17 december 2026 is ChatGPT toegevoegd als **alternatief voor Claude**: voor de samenvatting, het verslag en de
assistent. Wie al een OpenAI-account heeft, hoeft zo geen Anthropic-account aan te maken. Punt 4 hieronder ("geen
meerwaarde voor het schrijven") geldt daarmee niet meer; de keuze ligt nu bij de gebruiker. Notulist praat met de
Responses API over HTTP, zonder extra pakket, en vraagt OpenAI het antwoord niet te bewaren (`store: false`).

Voor de **transcriptie** blijft OpenAI geen kandidaat, om de redenen hieronder.

### Waarom OpenAI niet voor de transcriptie

Onderzocht op 7 december 2026, volgens de documentatie van OpenAI (*Speech to text* en de modelpagina's):

1. **Context of sprekers, niet allebei.**
   - `gpt-transcribe` is het aanbevolen model. Het neemt een prompt en trefwoorden aan, maar geeft **geen sprekers**.
   - `gpt-4o-transcribe-diarize` is het enige model met sprekers (tot 4 stemvoorbeelden). Het neemt **geen prompt**
     aan, dus ook geen woordenlijst of namen.

   Notulist heeft beide tegelijk nodig. Met OpenAI wordt dat twee stappen: eerst transcriberen, daarna met een
   tekstmodel sprekers en namen toewijzen. Dat is meer code en meer kans op fouten dan Gemini nu in één keer doet.
2. **Het model met sprekers verdwijnt.** `gpt-4o-transcribe-diarize` wordt uitgeschakeld op **26 februari 2027**,
   samen met `whisper-1`, `gpt-4o-transcribe` en `gpt-4o-mini-transcribe`. Er is geen opvolger met sprekerherkenning
   aangekondigd. Erop bouwen zou over enkele maanden opnieuw werk betekenen.
3. **Maximaal 4 stemvoorbeelden.** Vergaderingen hebben vaak meer deelnemers; Notulist geeft Gemini er zoveel als er
   zijn. De kanaaltijdlijn van online vergaderingen kan OpenAI evenmin meekrijgen.
4. ~~**Geen meerwaarde voor het schrijven.**~~ Herzien op 17 december 2026: ChatGPT is nu een keuze voor verslag en
   assistent (zie hierboven).
5. **Extra sleutel en betaalaccount.** Een ChatGPT-abonnement geeft geen toegang tot de API. Je hebt een aparte
   OpenAI-API-sleutel nodig, met een eigen betaalaccount.

Er is geen vergelijkingstest met echte opnames gedaan: de punten hierboven volstonden om af te zien van OpenAI.

## Opnieuw bekijken als

- Gemini Vlaamse spraak, namen of sprekers merkbaar slechter herkent; of
- OpenAI (of een andere dienst) een transcriptiemodel uitbrengt dat context **en** sprekers in één opdracht aanneemt.

Doe dan eerst een vergelijking op een bestaande opname (een fragment van ongeveer 10 minuten, naast `transcriptie.md`)
voordat er iets in Notulist verandert.

Bronnen: [Speech to text](https://developers.openai.com/api/docs/guides/speech-to-text),
[gpt-transcribe](https://developers.openai.com/api/docs/models/gpt-transcribe),
[gpt-4o-transcribe-diarize](https://developers.openai.com/api/docs/models/gpt-4o-transcribe-diarize).
Voor het schrijven: [Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create/),
[modellen](https://developers.openai.com/api/docs/models).

## Terugvalmodellen als Gemini weigert (30 december 2026)

`gemini-3.8-flash` blijft het standaardmodel, maar weigert soms gewone vergaderaudio (`SAFETY` of `OTHER`, zonder
categorie). Volgens Google komt dat door ingebouwde controles die strenger zijn dan bij 3.6-flash en die niet met
`safetySettings` uit te zetten zijn ([forum van Google](https://discuss.ai.google.dev/t/197487)). Notulist stuurt een
geweigerde opdracht daarom naar `gemini-3.6-flash` en daarna naar `gemini-3.5-flash-lite`, met dezelfde sleutel en
dezelfde dienst. Let op: 3.5-flash-lite aanvaardt `thinkingBudget: 0` niet (HTTP 400).
