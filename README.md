# Styckkoll

Styckkoll ska beräkna styckkostnad och marginal från leverantörsfakturor i Accounted.

## Status

Backend synkar leverantörsfakturor, kundfakturor och avlästa inkorgsunderlag till SQLite. Materialrader kan kopplas till lokala artiklar, och produkter och versionerade recept kan hanteras via API:et. Rapporten beräknar prisändringar och materialkostnad utifrån publicerade recept och matchade fakturor.

Inkorgsunderlag används inte som fakturainköp. Registrerade fakturor kan vara obokförda: `booked` visar `true`, `false` eller `null` när bokföringsstatus är okänd. Kalkylbladets priser är offerter, inte faktiska inköp. Kreditfakturor spärrar tills vidare beräkningar för berörd leverantör och ger en varning; frakt fördelas inte om fakturans materialrader är ofullständiga. Saknade underlag eller andra varningar kan göra att produktens totalkostnad inte visas.

Byggen, lager enligt FIFU, inventering, kostnad för senaste förbrukade enhet och separata demodata finns. När ordningen mellan samtidiga förbrukningar inte kan avgöras visas ingen säker kostnad. Fullständig hantering av krediter återstår, så lösningen är ännu inte en färdig MVP. Avsikten är att välja retur, prisjustering eller avvakta för varje kreditfaktura; tills det är implementerat gäller kreditspärren ovan. Prisrapporten använder ett antalviktat genomsnitt för inköp under de senaste 12 månaderna; larmgränserna kan ändras i inställningarna.

Databasen skapas som `src/Styckkoll.Api/styckkoll.db` vid start och checkas inte in. Tillval kan registreras som produkter med en föräldraprodukt. Leverantörspriser i `article_offer` är offerter eller uppskattningar, inte faktiska inköp. `recipe.valid_from = NULL` betyder utkast; när ett datum anges låses receptversionen och dess rader. `recipe_line.included` anger uttryckligen om en rad ingår, oberoende av källans status. Belopp, antal och spill i procent lagras som decimaltext med punkt för att bevara precision; framtida beräkningar ska läsa dem som `decimal` och inte använda SQL:s flyttalsaritmetik. Listpriset är i SEK exklusive moms.

## Starta

Installera [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). Projekten kan köras med .NET 10 eller 11; SDK 11 behövs för att bygga båda målen. I projektkatalogen:

```sh
export ACCOUNTED_API_KEY="$(sed -n '1p' Docs/key.txt)"
dotnet run --project src/Styckkoll.Api -f net11.0
```

Kommandot väljer första raden om filen innehåller flera nycklar; välj rätt rad för rätt företag utan att skriva ut nyckeln. Servern lyssnar endast på `http://127.0.0.1:3000`. Se [anropsexemplen](src/Styckkoll.Api/Styckkoll.Api.http). Om nyckeln har tillgång till exakt ett företag används det automatiskt. Om den har tillgång till flera, hämta id via `/api/companies` och ange `ACCOUNTED_COMPANY_ID` som miljövariabel före start. Nyckeln får inte skickas till webbläsaren eller checkas in.

Använd en separat databasfil för varje företag, exempelvis genom att ange `STYCKKOLL_DB_PATH=/sökväg/till/test.db` före start. En databas som redan har synkats med ett företag kan inte synkas med ett annat.

Kalkylblad i `.xlsx`-format kan importeras en gång till en databas som inte redan innehåller produkterna:

```sh
dotnet run --project src/Styckkoll.Api -f net11.0 -- --import-workbook /sökväg/till/kalkylblad.xlsx
```

Importen skapar receptutkast; de ingår inte i rapporterna förrän de publicerats. API:et erbjuder bland annat `/api/sync`, `/api/unmatched`, `/api/articles`, `/api/products`, `/api/aliases`, `/api/purchases` och `/api/reports`.

Endast läsanrop görs till Accounted. Detta API saknar inloggning och är avsett för lokal användning, inte exponering på nätverket.

Accounted dokumenterar OAuth för sin MCP-anslutning och anger att nycklar från den kan användas med REST-API:t. Användarinloggning och dataseparation för en publicerad Styckkoll-tjänst är inte implementerade; publicera inte denna lokala version. En Accounted-anslutning ersätter inte i sig en verifierad inloggning till en fleranvändartjänst.

## Prova med demodata

Demodata läggs bara in i en tom databas och kan inte synkas med Accounted. Till exempel:

```sh
export STYCKKOLL_DB_PATH="$PWD/demo.db"
dotnet run --project src/Styckkoll.Api -f net11.0 -- --seed-demo
dotnet run --project src/Styckkoll.Api -f net11.0
```

Byt eller ta bort miljövariabeln innan du arbetar med ett riktigt företag.

## Kontroll

```sh
dotnet run --project tests/Styckkoll.Checks -f net11.0
dotnet run --project tests/Styckkoll.Checks -f net10.0
```

Det sista kommandot kräver även .NET 10-körmiljön.
