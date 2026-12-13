---
name: styckkostnad
description: Styckkostnad, lager och prisbevakning för småtillverkare i Accounted. Läser leverantörsfakturornas rader, räknar materialkostnad per produkt (FIFU), uppskattar lager och larmar när en leverantör höjt priset, i kronor per produkt. Trigga på styckkostnad, materialkostnad, recept, BOM, prishöjning, leverantörspris, marginal per produkt, lagervärde, "vad kostar en X", "har någon höjt priset", "jag har byggt N st".
---

# Styckkostnad och prisbevakning

För företag som köper material i bulk och bygger egna produkter. Allt räknas fram ur leverantörsfakturorna och kundfakturorna i Accounted, så det behövs ingen egen databas. Det som inte står i bokföringen (recept, alias och byggda enheter) sparas som fakta i Accounted.

Läsverktyg körs direkt. Skriv aldrig verifikat utan att användaren sagt ja, och då bara via staging.

## Det som sparas som fakta

Spara med `accounted_remember_fact` (kind `fact`), alltid med prefixet `[Styckkostnad]` så att de går att hitta med `accounted_search_records` (query "Styckkostnad"). Uppdatera en fakta med `replaces` i stället för att skapa en dubblett.

- **Artikel:** `[Styckkostnad] Artikel: <namn>; enhet <st|kg|m|m²|ark>; lagerförs <ja|nej>`
- **Alias:** `[Styckkostnad] Alias: <leverantör> "<radtext eller del av den>" = <artikel>; faktor <tal>` (faktor = antal artikelenheter per fakturaenhet, t.ex. 1 förp = 500 st → 500)
- **Recept:** `[Styckkostnad] Recept <produkt> v<n> från <ÅÅÅÅ-MM-DD>: <artikel> <antal>; <artikel> <antal>; ... ; spill <artikel> <procent>%`
- **Produkt:** `[Styckkostnad] Produkt: <namn>; säljartikel "<artikelnamn eller artikelnummer i Accounted>"; förbrukning vid <betald order|byggd batch|båda>`
- **Bygge:** `[Styckkostnad] Byggt: <antal> st <produkt> <ÅÅÅÅ-MM-DD>` (sparas när användaren säger att de byggt något)
- **Inventering:** `[Styckkostnad] Inventering <ÅÅÅÅ-MM-DD>: <artikel> <antal>`

## Steg 1: Läs in inköpen

1. Sök upp alla sparade `[Styckkostnad]`-fakta med `accounted_search_records`.
2. Hämta leverantörsfakturor med `accounted_list_supplier_invoices` (status `all`, date_from minst 12 månader bakåt; bläddra om `has_more`).
3. Hämta raderna för varje faktura med `accounted_get_supplier_invoice` (via `accounted_call_tool` om verktyget inte syns). Använd `items[]`: description, quantity, unit, unit_price, line_total, samt `currency` och `exchange_rate`. Hoppa över kreditfakturor, men dra av deras antal från den krediterade fakturan.
4. Matcha varje rad mot ett alias (leverantör + radtext). Räkna om till artikelns enhet med faktorn och till SEK exkl. moms med fakturans kurs.
5. **Fraktrader och avgifter** fördelas på fakturans matchade materialrader efter värde, eftersom de ingår i anskaffningsvärdet.
6. **Omatchade rader:** samla dem i en lista (leverantör, radtext, antal, á-pris). Fråga användaren om en artikel per unik radtext, en gång. Spara svaret som alias. Rader som inte är material (verktyg, tjänster) markeras som "ej material" i ett alias med artikel `-`.

## Steg 2: Prisbevakning

För varje artikel, sortera inköpen efter fakturadatum och jämför det senaste á-priset med:
- föregående köp hos samma leverantör
- snittpriset för 12 månader

Räkna om ändringen till kronor per produkt: (nytt á-pris − förra) × antal i receptet × (1 + spill). Ta med det även för artiklar som inte lagerförs.

Visa en tabell sorterad efter påverkan per produkt, inte efter procent:

| Artikel | Leverantör | Förra á-pris (datum, antal) | Nytt á-pris (datum, antal) | Ändring % | Kr per produkt | Andel av TB |

Visa antalet bredvid priset eftersom mängdrabatt ger ett lägre á-pris vid större köp. Säg till om två köp har väldigt olika storlek. Flagga särskilt de rader där påverkan är minst 1 % av täckningsbidraget, eller över den gräns användaren angett.

## Steg 3: Lager och förbrukning (FIFU)

1. Varje inköpsrad är ett parti: antal och kostnad per enhet inkl. fraktandel, i datumordning.
2. Förbrukning per produkt = receptet som gällde på datumet × antal enheter. Antal enheter hämtas ur:
   - **byggd batch:** `[Styckkostnad] Byggt`-fakta
   - **betald order:** betalda kundfakturor (`accounted_list_invoices` status `paid`) med produktens säljartikel. Kontrollera `invoice_register_coverage`.
   - **båda:** byggda batcher drar lagret. Försäljning drar bara om den överstiger det som byggts, så att inget räknas två gånger.
3. Dra förbrukningen från de äldsta partierna först. Om lagret tar slut på en artikel, säg det och räkna resten till senaste á-pris, markerat som uppskattning.
4. Om det finns en inventering, ersätter den det beräknade antalet från det datumet. Skillnaden är svinn och visas.

## Steg 4: Styckkostnad och marginal

Visa per produkt:
- **Senaste bygge (faktisk, FIFU):** materialkostnaden för de senaste förbrukade enheterna
- **Om jag bygger idag:** receptet × senaste á-pris per artikel
- **Täckningsbidrag:** pris exkl. moms (senaste kundfakturans radpris för säljartikeln) − materialkostnad. Betalavgifter (Stripe, Klarna) räknas med om de går att se i bokföringen för samma order, annars nämns de som utelämnade.
- **Skillnaden** mellan de två kostnaderna visar hur länge lagret skyddar mot en höjning.

## Steg 5: Lagervärde vid bokslut (valfritt)

Lagervärdet är summan av kvarvarande partier till anskaffningsvärde. Jämför med lagerkontot i balansräkningen (`accounted_get_balance_sheet`, konton 14xx). Om de skiljer sig och användaren vill bokföra, föreslå en lagerförändring (t.ex. 1410 mot 4910 för råmaterial; kontrollera mot företagets kontoplan och BAS) och stage den med `accounted_create_voucher` först efter ett ja. Den väntar sedan på godkännande i Accounted.

## Regler

- Belopp i SEK exkl. moms om inget annat sägs. Ange alltid vilka fakturor och datum en siffra bygger på.
- Gissa aldrig en artikel för en omatchad rad. Fråga.
- Säg vilka siffror som är uppskattningar (slut på lager, okänt pris, utelämnade avgifter).
- Ändra aldrig en sparad recept- eller alias-fakta utan att användaren bekräftat. Ett nytt recept blir en ny version med nytt från-datum, så att gamla byggen inte räknas om.
- Vill användaren få larm automatiskt: webhooken `supplier_invoice.registered` (scope `webhooks:manage`) kan trigga steg 1–2 för den nya fakturan.

## Kom igång

1. Säg "lägg upp recept för <produkt>" och lista vad som går åt per enhet.
2. Säg "läs in mina inköp", och koppla de omatchade raderna till artiklar en gång.
3. Fråga "har någon höjt priset?" eller "vad kostar en <produkt> nu?", och säg "jag har byggt 3 st <produkt>" när du byggt.
