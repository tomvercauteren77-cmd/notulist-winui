# Keuze van de AI-diensten

*Beslist op 7 december 2026.*

## Wat Notulist gebruikt

| Taak | Dienst | Instelling (standaard) |
|---|---|---|
| Live-tekst tijdens de opname | Google Gemini | `live_model` (gemini-2.5-flash) |
| Eindtranscriptie met sprekernamen | Google Gemini | `final_model` (gemini-2.5-pro) |
| Samenvatting of verslag | Gemini of Claude | `writer`, `summary_model`, `claude_model` |
| Assistent tijdens de vergadering | Claude | `assistant_model` |

De **transcriptie gebeurt alleen met Gemini**. Voor het schrijven kun je kiezen tussen Gemini en Claude.

## Waarom alleen Gemini voor de transcriptie

Gemini doet in **één opdracht** alles wat Notulist van een transcriptie verwacht. Het krijgt het geluid samen met:

- de namen van de aanwezigen en hun stemvoorbeelden (`stemmen\*.wav`, zoveel als er deelnemers zijn);
- de woordenlijst met namen en vaktermen (bv. KLIKT, LPG, Vredeslicht);
- de taal (nl-BE), de tekst van het vorige fragment als context;
- bij online vergaderingen: een tijdlijn van wie via de eigen microfoon en wie via de computer sprak.

(Zie `Prompts.TranscribeParts`.)

Daarmee schrijft het Vlaamse spraak uit, wijst het de sprekers bij naam aan en spelt het de vaktermen juist. Een tweede
dienst voor dezelfde taak brengt een extra sleutel, een extra factuur en extra code mee, zonder aantoonbare winst.

## Waarom OpenAI (ChatGPT) geen kandidaat is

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
4. **Geen meerwaarde voor het schrijven.** Voor verslag en assistent is Claude er al, naast Gemini. Een GPT-model als
   derde schrijver voegt weinig toe.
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
