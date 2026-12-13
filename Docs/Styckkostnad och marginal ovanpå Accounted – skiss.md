# Styckkostnad och marginal ovanpå Accounted – skiss

Dec 13, 2026 · @Peppe

## Vad tjänsten gör

Tjänsten läser leverantörsfakturor från Accounted rad för rad, lägger varje inköp på ett eget materiallager och räknar ut vad varje såld produkt faktiskt kostade. När en leverantör höjer ett pris syns det direkt som kronor per produkt och påverkan på marginalen.

Den svarar på tre frågor:

- Vad kostade materialet i den senaste Hoberget, och vad skulle den kosta om jag byggde den idag?
- Vilka leverantörer har höjt priset, och vilka höjningar spelar faktiskt roll för marginalen?
- Vad ligger på lager och vad är det värt vid bokslut?

Målgrupp utöver Kilen Works: små tillverkare och monterare (1–10 personer) som köper material i bulk från t.ex. Scandcut, Ahlsell eller grossister och bokför i Accounted.

## Vad Accounted ger och vad vi bygger

Accounted ger inköpsraderna med antal, enhet och á-pris, men har inget lager och kopplar inte leverantörsfakturans rader till artiklar. Den kopplingen och lagret är det vi bygger.

| Behov | Accounted ger | Vi bygger |
| --- | --- | --- |
| Inköpsrader | Varje leverantörsfaktura med rader: beskrivning, antal, enhet, á-pris, radsumma, konto, moms, dimensioner, valuta och kurs | Inget |
| Rad → artikel | Bara fritext i beskrivningen; artikelregistret gäller kundfakturor | Aliastabell: leverantör + beskrivning → vår artikel, med omräkningsfaktor |
| Lager och förbrukning | Ingen lagermodul | Lagerpartier som förbrukas först in, först ut (FIFU) |
| Försäljning | Kundfakturor med artiklar, webhook när en faktura betalas (invoice.paid) | Koppling säljartikel → recept (BOM) |
| Ny leverantörsfaktura | Webhooks supplier\_invoice.registered, .approved, .paid och .credited | Mottagare för supplier\_invoice.registered |
| Lagerförändring i bokföringen | Verifikat som läggs fram för godkännande (stagas) | Förslag på verifikat vid bokslut, som du godkänner i Accounted |

Pengarna stannar i Accounted. Vår databas lagrar Accounteds id:n plus det vi räknar fram, så bokföringen förblir enda sanningen för belopp.

## Datamodell

Tio tabeller räcker. Tre av dem är kärnan: alias kopplar en fakturarad till en artikel, lagerparti håller bulkköpet och recept säger hur mycket som går åt per produkt.

| Tabell | Vad den håller | Viktiga fält |
| --- | --- | --- |
| artikel | Ett material eller en köpt detalj | namn, enhet (st, kg, m, m², ark), kategori, lagerförs (ja/nej) |
| alias | Hur en leverantör skriver artikeln på fakturan | accounted\_supplier\_id, beskrivningsmönster, artikel\_id, omräkningsfaktor (t.ex. 1 förp = 500 st) |
| inköpsrad | En fakturarad omräknad till artikelns enhet | accounted\_supplier\_invoice\_item\_id (unik), artikel\_id, fakturadatum, antal, á-pris SEK exkl. moms, fraktandel |
| lagerparti | Det som finns kvar av ett inköp | inköpsrad\_id, ursprungligt antal, kvar, kostnad per enhet inkl. frakt |
| produkt | Det du säljer | namn, accounted\_article\_id, listpris exkl. moms |
| recept | Åtgång per produkt (BOM) | produkt\_id, artikel\_id, antal per produkt, spill %, version, giltig från |
| bygge | En byggd enhet eller batch | produkt\_id, antal, datum, receptversion, serienummer |
| förbrukning | Vilka partier ett bygge åt av | bygge\_id, lagerparti\_id, antal, kostnad |
| försäljning | En såld enhet | accounted\_invoice\_id, produkt\_id, bygge\_id, intäkt exkl. moms, betalavgift |
| prisändring | En upptäckt prisförändring | artikel\_id, leverantör, förra och nya á-priset, ändring %, påverkan kr per produkt |

Receptet har version och giltighetsdatum, så en designändring (t.ex. M8 till M10) inte räknar om gamla byggen.

## Bulkköp och långsam förbrukning

Varje bulkköp blir ett lagerparti som förbrukas först in, först ut när en produkt byggs. En box kostar alltså det materialet faktiskt kostade när det köptes, inte dagens pris.

- **Enheter:** leverantörer säljer i olika enheter. Ahlsell säljer nitar per förpackning och plåt kan komma per ark. Aliaset räknar om till artikelns enhet en gång, och sedan sker det automatiskt.
- **Detaljer kontra råvara:** detaljer som Scandcut skär åt dig, t.ex. KPN-002, är artiklar med åtgång 1 per box. Plåt i hela ark är råvara i m², med spill i receptet.
- **Frakt och avgifter:** fraktraden fördelas på fakturans materialrader efter värde. Anskaffningsvärdet ska inkludera hemtagningskostnader.
- **När förbrukningen dras:** antingen när du registrerar en byggd batch, eller automatiskt när en order betalas (bygge mot order). Båda kan finnas, med en inställning per produkt.
- **Småsaker:** buntband, tejp och liknande som inte är värda att följa markeras som "lagerförs inte" och går direkt som kostnad. De syns i prislarmen men inte i lagret.
- **Inventering:** en räkning av vad som faktiskt finns justerar partierna. Skillnaden blir svinn, och spillfaktorn i receptet kan kalibreras efter den.
- **Bokslut:** lagervärdet är summan av kvarvarande partier till anskaffningsvärde. Tjänsten föreslår ett verifikat för lagerförändringen, t.ex. 1410 mot 4910 för råmaterial (kontrollera kontona mot BAS 2026), som du godkänner i Accounted.

Exempel med påhittade siffror: du köper 1 000 nitar i mars och 1 000 till ett högre pris i oktober. De första boxarna efter oktober drar fortfarande marsnitar tills de tar slut. Därför visar tjänsten två kostnader per produkt: faktisk (FIFU) och "om jag bygger idag".

## Prisbevakning och marginal

Varje ny inköpsrad jämförs med förra köpet av samma artikel. Ändringen räknas om till kronor per produkt via receptet, så att larmet gäller det som påverkar marginalen och inte procent på en enskild artikel. Om buntbanden blir 30 % dyrare spelar det ingen roll, men om plåten går upp 5 % gör det det.

- **Jämförelse:** senaste á-pris mot förra köpet hos samma leverantör, och mot snittet för 12 månader. Allt i artikelns enhet och i kronor efter fakturans kurs.
- **Mängdrabatt:** á-priset beror på orderstorleken. Därför visas antalet bredvid, och jämförelsen sker mot köp av liknande storlek när det finns.
- **Larmgräns:** när påverkan överstiger ett belopp per produkt eller en andel av täckningsbidraget. Du ställer in båda.
- **Marginal per produkt:** listpris exkl. moms minus material, betalavgift (Stripe/Klarna) och frakt ut.
- **Två vyer:** "senaste bygge" visar vad det faktiskt kostade, och "om jag bygger idag" visar kostnaden till senaste priser. Skillnaden mellan dem visar hur länge lagret skyddar dig mot en höjning.
- **Leverans:** en veckosammanfattning med prisförändringar, sorterade efter påverkan per produkt, plus en översikt med marginal per produkt över tid.

Sammanfattningens kolumner: artikel, leverantör, förra á-priset (datum, antal), nytt á-pris (datum, antal), ändring %, påverkan kr per produkt och påverkan på täckningsbidraget.

## Flöden och API-anrop

Tre flöden går genom samma lager: inköp fyller det, försäljning tömmer det och bokslutet värderar det.

&#91;embedded content: tre flöden genom samma lager\]

En rad som inte matchar något alias hamnar i en kö. Där kopplar du den till en artikel en gång, och nästa faktura med samma beskrivning går automatiskt.

| Steg | Anrop i Accounted | Kommentar |
| --- | --- | --- |
| Hitta nya leverantörsfakturor | Lista leverantörsfakturor med datumfilter, eller webhook om en sådan finns | Daglig avläsning tills en webhook är bekräftad |
| Läsa rader | Hämta en leverantörsfaktura: rader med antal, enhet, á-pris, konto, dimensioner | Valuta och kurs för fakturor i euro |
| Oklar rad | Läsa fakturans underlag (dokumentets innehåll) | När radtexten är för kort för att matcha |
| Leverantörer | Lista leverantörer | Leverantörens id är nyckel i aliaset |
| Försäljning | Webhook invoice.paid, sedan kundfakturan med artiklar | Säljartikel → produkt → recept |
| Bokslut | Skapa verifikat (stagas) | Väntar på ditt godkännande i Accounted |

Anropen ovan motsvarar verktygen i Accounteds MCP-server. REST-API:et har motsvarande endpoints i OpenAPI-specen, men stäm av de exakta namnen innan bygget.

## Byggordning och öppna frågor

Börja med prisbevakningen. Den behöver bara leverantörsfakturor och alias, och ger värde redan första veckan.

1. Läs in leverantörsfakturor, mappa rader till artiklar och bygg prishistorik med larm.
2. Recept för Hoberget, FIFU-lager och förbrukning, som ger styckkostnad och marginal per order.
3. Inventering, lagervärde och förslag på verifikat vid bokslut.
4. Flera företag (ett per kund) för att kunna sälja tjänsten till andra.

- [ ] Fråga Accounted om det finns en webhook för nya leverantörsfakturor.
- [ ] Kolla hur detaljerade Scandcut- och Ahlsell-fakturorna är: en rad per detalj eller en klumpsumma?
- [ ] Bestäm om förbrukningen ska dras vid betald order eller vid registrerad batch.
- [ ] Bygg som separat app mot API:et, så att AGPL-licensen inte omfattar din kod.
- [ ] Ta reda på tävlingens regler och deadline.
