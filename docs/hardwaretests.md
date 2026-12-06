# Hardwaretests (met de hand, vóór een release)

CI (`.github/workflows/ci.yml`) draait CoreTest **zonder** geluidsapparaten (`NOTULIST_NO_HARDWARE=1`). Wat echte
microfoons, headsets en afspeelapparaten doen, test je hier met de hand. Doe het met de nieuwe versie geïnstalleerd en
houd het logboek open:

```powershell
Get-Content "$env:LOCALAPPDATA\Notulist\notulist.log" -Wait -Tail 20
```

Gebruik een testvergadering (titel bv. "Hardwaretest") en gooi die achteraf weg. Laat telkens 30 s of meer opnemen en
spreek af en toe, zodat er live-tekst komt.

## 0. Automatisch, op deze laptop

- [ ] `CoreTest` lokaal (zie README, *Bouwen*), **zonder** `NOTULIST_NO_HARDWARE`: ALLES OK, inclusief
      *Microfoon opnemen, ronde 1/2*, *Computergeluid op N apparaten*, *Toon teruggevonden in de mix* en
      *Afspelen en stoppen*.

## 1. Microfoons

| # | Doen | Verwacht in de app | Verwacht in het logboek |
|---|---|---|---|
| 1.1 | Ingebouwde microfoon kiezen, *Testen*, dan 1 min opnemen | Microfoontest "Goed"; niveaumeter *Mic* beweegt; live-tekst | `microfoontest …`, geen `ONVERWACHTE FOUT` |
| 1.2 | Idem met de USB-microfoon / webcam (Insta360) | idem | idem |
| 1.3 | Idem met de Bluetooth-headset (EPOS) als microfoon | idem (opstarten kan enkele seconden duren) | geen `opnamethread hangt nog` |
| 1.4 | USB-microfoon **loskoppelen** tijdens de opname | Binnen ~5 s: "De microfoon gaf geen geluid meer … opnieuw gestart" of "De microfoon is niet beschikbaar …"; geen herhaalde audio in de live-tekst | `microfoon: Buffer terugzetten mislukt … opname gestopt` (kan ontbreken als Windows de buffers gewoon niet meer teruggeeft), dan `opname: N s geen audio, opname opnieuw starten` |
| 1.5 | Microfoon weer aansluiten (gekozen microfoon = die USB-microfoon) | Opname loopt weer; waarschuwing verdwijnt | `opname: signaal weer in orde` (of na een nieuwe herstart) |
| 1.6 | Met *Standaardmicrofoon (Windows)* gekozen: de standaard-microfoon loskoppelen | Opname gaat verder op de nieuwe Windows-standaard | `opname opnieuw starten`, daarna geen fouten |
| 1.7 | Bluetooth-headset **uitzetten** tijdens de opname (headset is de microfoon) | Zoals 1.4 | Zoals 1.4 |
| 1.8 | Microfoon dempen (Windows of knop op de headset) | Na `silence_warn_seconds` (30 s): "geen signaal van de microfoon" en knipperende taakbalk | — |
| 1.9 | Laptop in slaapstand tijdens de opname, daarna weer aan | Opname loopt verder, eventueel na herstart | `opname: N s geen audio, opname opnieuw starten` |
| 1.10 | Opname stoppen en meteen opnieuw starten, 3 keer na elkaar | Telkens zonder foutmelding | geen `sluiten mislukt`, `buffer niet vrijgegeven` of `ONVERWACHTE FOUT` |

## 2. Computergeluid (online vergadering)

Vink *Ook computergeluid (online vergadering)* aan en speel geluid af (een YouTube-filmpje of een testgesprek in Teams).

| # | Doen | Verwacht in de app | Verwacht in het logboek |
|---|---|---|---|
| 2.1 | Opname starten met luidsprekers én Bluetooth-headset actief | Niveaumeter *PC* beweegt; het afgespeelde komt in de live-tekst | `computergeluid: Luidsprekers … (48000 Hz, 2 kan., 32 bit, IeeeFloat)` en idem voor de headset |
| 2.2 | Teams-gesprek starten met de headset (schakelt vaak naar "Hands-Free") | Andere deelnemers komen in de opname | binnen ~3 s een nieuwe regel `computergeluid: … Hands-Free …`; **niet** twee keer hetzelfde apparaat |
| 2.3 | Headset uitzetten tijdens de opname | Opname loopt verder (microfoon + luidsprekers) | `computergeluid … gestopt: …` |
| 2.4 | Headset weer aanzetten | Computergeluid via de headset komt terug | binnen ~3 s opnieuw `computergeluid: Headset …` |
| 2.5 | Windows-standaard-afspeelapparaat wisselen tijdens de opname | Geen onderbreking | eventueel een nieuw apparaat, geen `ONVERWACHTE FOUT` |
| 2.6 | 10 s niets afspelen terwijl je zelf ook zwijgt (na 30 s) | "geen computergeluid: hoor je de anderen nog?" | — |
| 2.7 | Opname stoppen | Notulist reageert meteen (niet vastgelopen) | — |
| 2.8 | Na afloop: kanaalverdeling | Sprekernamen kloppen: wat via de microfoon kwam = jij | `stuk #N kanalen: microfoon …%, computer …%` met plausibele verhoudingen |

## 3. Lange opname

- [ ] 60 min of langer opnemen (een echte vergadering of een podcast via de luidsprekers): geen onderbrekingen, live-tekst
      blijft komen, geheugengebruik van Notulist in Taakbeheer blijft ongeveer gelijk.
- [ ] Eindverwerking en verslag lukken; `opname.wav` heeft de volledige lengte.

## Na afloop

- Zoek in het logboek naar `ONVERWACHTE FOUT`, `sluiten mislukt`, `buffer niet vrijgegeven` en `hangt nog`: die mogen
  er niet in staan (behalve een `LayoutCycleException`, zie README 2.8.1).
- Noteer de versie, datum, apparaten en wat er misliep in het issue of de release notes.
