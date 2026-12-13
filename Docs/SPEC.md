# Styckkoll – kravspecifikation

Styckkoll räknar ut vad varje produkt ett litet tillverkande företag bygger faktiskt kostar i material. Underlaget är leverantörsfakturorna i Accounted. Styckkoll larmar när en leverantör höjt ett pris, och visar höjningen i kronor per produkt och som påverkan på marginalen.

Bidrag till Accounteds Santa Claude, klassen integration. Deadline: söndag 13 december 2026 kl 23.59. Bygg MVP-kraven (M1–M6) först, resten om tid finns.

---

## 1. Avgränsning

**Ingår:** läsa leverantörsfakturor och kundfakturor via Accounteds REST-API, koppla fakturarader till egna artiklar, hålla recept (BOM), räkna FIFU-lager, styckkostnad, prisbevakning och marginal, samt visa resultatet i ett enkelt webbgränssnitt.

**Ingår inte:** att skriva till Accounted (inga verifikat i MVP), flera företag eller användare, inloggning, betalavgifter från Stripe eller Klarna.

## 2. Teknik

- Node 20+, TypeScript, en enda process.
- Webbserver: Fastify eller Express. Gränssnittet är server-renderad HTML eller en enkel sida med vanlig JS. Inget byggsteg krävs.
- Databas: SQLite via `better-sqlite3`, en fil `styckkoll.db`.
- Konfiguration via `.env`: `ACCOUNTED_API_KEY`, `ACCOUNTED_COMPANY_ID`, `ACCOUNTED_BASE_URL=https://app.accounted.se`, `PORT=3000`, `WEBHOOK_SECRET` (valfri).
- Licens: MIT. Appen pratar bara med API:et och innehåller ingen kod från Accounted, som är AGPL.

## 3. Accounteds API

- Bas: `https://app.accounted.se/api/v1/companies/{companyId}`
- Auth: `Authorization: Bearer <ACCOUNTED_API_KEY>` (nycklar börjar med `gnubok_sk_`, testnycklar med `gnubok_sk_test_`)
- Paginering: `?limit=100&cursor=<meta.next_cursor>` tills `meta.next_cursor` är null. Vissa endpoints tar `updated_since`.
- **Verifiera varje path mot `https://app.gnubok.se/api/v1/openapi.json` innan den används.** De som är bekräftade är markerade.

| Behov | Endpoint | Status |
| --- | --- | --- |
| Lista leverantörsfakturor | `GET /supplier-invoices` | Bekräftad |
| En leverantörsfaktura med rader | `GET /supplier-invoices/{id}` | Trolig, verifiera |
| Lista leverantörer | `GET /suppliers` | Verifiera |
| Lista kundfakturor | `GET /invoices` | Verifiera |
| En kundfaktura med rader och artikel-id | `GET /invoices/{id}` | Verifiera |
| Lista artiklar | `GET /articles` | Verifiera |
| Skapa webhook | `POST /webhooks` med `event_type`, `webhook_url` (https), `name`; kräver scope `webhooks:manage`; svaret har `secret` en gång | Bekräftad |

**Fält på en leverantörsfakturarad:** `description`, `quantity`, `unit`, `unit_price`, `line_total` (eller `amount`), `account_number`, `vat_rate`, `vat_amount`, `dimensions`. Det finns inget artikel-id, så kopplingen till en artikel görs med alias (kapitel 5).

**Fält på en leverantörsfaktura:** `id`, `supplier_id`, `supplier_name`, `supplier_invoice_number`, `invoice_date`, `currency`, `exchange_rate`, `total`, `total_sek`, `is_credit_note`, `credited_invoice_id`, `status`.

**Webhooks att ta emot:** `supplier_invoice.registered`, `supplier_invoice.credited`, `invoice.paid`. Kuvert: `id`, `type`, `api_version`, `created`, `data.object`, `previous_attributes`. Rubriker: `X-Gnubok-Signature`, `X-Gnubok-Event`, `X-Gnubok-Delivery`. Endpointen måste svara på `webhook.verification` genom att returnera challenge-värdet överst i JSON-svaret.

## 4. Datamodell (SQLite)

```sql
CREATE TABLE article (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL UNIQUE,
  unit TEXT NOT NULL,               -- st, kg, m, m2, ark
  stocked INTEGER NOT NULL DEFAULT 1 -- 0 = förbrukningsmaterial, går direkt som kostnad
);

CREATE TABLE alias (
  id INTEGER PRIMARY KEY,
  supplier_id TEXT NOT NULL,        -- Accounteds supplier_id
  pattern TEXT NOT NULL,            -- radtext, matchas skiftlägesokänsligt som delsträng
  article_id INTEGER REFERENCES article(id), -- NULL = "ej material", ignoreras
  factor REAL NOT NULL DEFAULT 1,   -- artikelenheter per fakturaenhet
  UNIQUE (supplier_id, pattern)
);

CREATE TABLE supplier_invoice (
  id TEXT PRIMARY KEY,              -- Accounteds id
  supplier_id TEXT NOT NULL,
  supplier_name TEXT,
  invoice_date TEXT NOT NULL,
  currency TEXT NOT NULL,
  exchange_rate REAL,
  is_credit_note INTEGER NOT NULL,
  credited_invoice_id TEXT,
  raw_json TEXT NOT NULL,
  synced_at TEXT NOT NULL
);

CREATE TABLE invoice_line (          -- rader från leverantörsfakturor
  id TEXT PRIMARY KEY,              -- Accounteds rad-id, annars "<fakturaid>:<index>"
  supplier_invoice_id TEXT NOT NULL REFERENCES supplier_invoice(id),
  description TEXT NOT NULL,
  quantity REAL, unit TEXT, unit_price REAL, line_total REAL NOT NULL,
  account_number TEXT,
  kind TEXT NOT NULL DEFAULT 'unmatched' -- material | freight | ignored | unmatched
);

CREATE TABLE purchase (              -- en matchad rad i artikelns enhet, i SEK exkl. moms
  line_id TEXT PRIMARY KEY REFERENCES invoice_line(id),
  article_id INTEGER NOT NULL REFERENCES article(id),
  date TEXT NOT NULL,
  qty REAL NOT NULL,                -- quantity × factor (negativ för kredit)
  unit_cost_sek REAL NOT NULL,      -- inkl. fraktandel
  freight_share_sek REAL NOT NULL DEFAULT 0
);

CREATE TABLE product (
  id INTEGER PRIMARY KEY,
  name TEXT NOT NULL UNIQUE,
  accounted_article_id TEXT,        -- säljartikeln i Accounted
  consume_on TEXT NOT NULL DEFAULT 'both' -- paid_order | build | both
);

CREATE TABLE recipe (
  id INTEGER PRIMARY KEY,
  product_id INTEGER NOT NULL REFERENCES product(id),
  version INTEGER NOT NULL,
  valid_from TEXT NOT NULL,
  UNIQUE (product_id, version)
);

CREATE TABLE recipe_line (
  recipe_id INTEGER NOT NULL REFERENCES recipe(id),
  article_id INTEGER NOT NULL REFERENCES article(id),
  qty REAL NOT NULL,                -- per produkt
  waste_pct REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (recipe_id, article_id)
);

CREATE TABLE build (                 -- manuellt markerat bygge
  id INTEGER PRIMARY KEY,
  product_id INTEGER NOT NULL REFERENCES product(id),
  qty INTEGER NOT NULL,
  date TEXT NOT NULL,
  note TEXT
);

CREATE TABLE sale (                  -- från betalda kundfakturor
  id TEXT PRIMARY KEY,              -- "<invoiceId>:<radindex>"
  invoice_id TEXT NOT NULL,
  product_id INTEGER NOT NULL REFERENCES product(id),
  qty INTEGER NOT NULL,
  revenue_sek REAL NOT NULL,        -- exkl. moms
  date TEXT NOT NULL
);

CREATE TABLE stock_count (           -- inventering
  article_id INTEGER NOT NULL REFERENCES article(id),
  date TEXT NOT NULL,
  qty REAL NOT NULL,
  PRIMARY KEY (article_id, date)
);

CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT);
-- alert_kr_per_product (standard 10), alert_pct_of_margin (standard 1)
```

Beräknade värden (lager, kostnader, prisändringar) lagras inte. De räknas fram vid varje förfrågan ur tabellerna ovan, så de alltid stämmer med bokföringen.

## 5. Funktionella krav

### M1 – Synka leverantörsfakturor (MVP)
- `POST /sync` och knappen "Synka" hämtar alla leverantörsfakturor 12 månader bakåt (sedan `updated_since` vid senaste synk) och därefter varje faktura med rader.
- Upsert på Accounteds id. Om samma synk körs två gånger ska resultatet bli detsamma.
- Belopp räknas om till SEK med `exchange_rate` när `currency` inte är SEK.
- Kreditfakturor ger negativa `purchase`-rader för samma artikel.

### M2 – Matcha rader mot artiklar (MVP)
- Varje rad matchas mot `alias` för fakturans `supplier_id`. Längsta matchande `pattern` vinner.
- Rader vars beskrivning innehåller "frakt", "fraktavgift", "leverans" eller "expeditionsavgift" (skiftlägesokänsligt) får kind `freight`, om de inte har ett alias.
- Omatchade rader visas på sidan **Att koppla**, grupperade per leverantör och unik radtext. Där väljer användaren en befintlig artikel eller skapar en ny, anger en faktor (standard 1) eller väljer "ej material". Det sparar ett alias och matchar om alla rader med samma text.
- **Fraktfördelning:** varje fakturas fraktbelopp fördelas på fakturans materialrader efter radvärde och läggs i `freight_share_sek`.
- Scandcut har en rad per detalj. En detalj som KPN-002 blir en artikel med enhet `st`.

### M3 – Recept och produkter (MVP)
- CRUD för produkt och recept i gränssnittet. Ett recept är en lista med artikel, antal per produkt och spill i procent.
- Att spara ett ändrat recept skapar en ny version med `valid_from` = idag. Gamla versioner ändras aldrig.
- En produkt kan kopplas till en säljartikel i Accounted, som väljs ur `GET /articles`.

### M4 – Prisbevakning (MVP)
- För varje artikel med minst två inköp jämförs senaste á-priset (`unit_cost_sek` exkl. frakt) med:
  - föregående inköp från samma leverantör
  - snittet de senaste 12 månaderna
- **Påverkan per produkt** = (nytt − föregående) × receptantal × (1 + spill/100), för varje produkt vars gällande recept innehåller artikeln.
- **Andel av TB** = påverkan / täckningsbidrag (M6), i procent.
- Sidan **Prisändringar** är en tabell sorterad efter påverkan per produkt, fallande, med kolumnerna: artikel, leverantör, föregående á-pris (datum, antal), nytt á-pris (datum, antal), ändring %, kr per produkt, andel av TB.
- En rad markeras med en röd etikett om påverkan ≥ `alert_kr_per_product` eller andel ≥ `alert_pct_of_margin`.
- Om de två köpens antal skiljer sig mer än 3 gånger visas en grå etikett "olika köpstorlek" (mängdrabatt).

### M5 – Förbrukning och FIFU-lager (MVP)
- **Förbrukningshändelser:**
  - `build`: användaren klickar "Markera byggd" på en produkt och anger antal och datum.
  - `sale`: betalda kundfakturor (status paid) vars rader har produktens `accounted_article_id`.
  - `consume_on`:
    - `build`: bara byggen förbrukar.
    - `paid_order`: bara försäljning förbrukar.
    - `both`: byggen förbrukar, och försäljning förbrukar bara det antal som överstiger det ackumulerat byggda fram till samma datum. Inget räknas två gånger.
- Varje förbrukning använder receptversionen som gällde på händelsens datum: antal × receptantal × (1 + spill).
- **FIFU:** ta från de äldsta inköpen först. Varje förbrukning sparar inget, utan lagret räknas om i datumordning vid varje förfrågan.
- När en artikel tar slut fortsätter förbrukningen till senaste á-pris och markeras som "uppskattad".
- **Inventering:** från ett inventeringsdatum sätts artikelns saldo till det inventerade antalet. Skillnaden visas som svinn (antal och kronor).
- Endast artiklar med `stocked = 1` lagerförs. Övriga syns i prisbevakningen men inte i lagret.
- Sidan **Lager**: artikel, antal kvar, värde (FIFU, kr), senaste á-pris, dagar sedan senaste inköp, svinn.

### M6 – Styckkostnad och marginal (MVP)
Sidan **Produkter** visar per produkt:
- **Senaste bygge (faktisk):** FIFU-kostnaden för den senaste förbrukade enheten.
- **Om jag bygger idag:** gällande recept × senaste á-pris inkl. frakt per artikel.
- **Pris:** senaste radpris exkl. moms för säljartikeln på en kundfaktura (annars ett manuellt angivet listpris).
- **Täckningsbidrag:** pris − "om jag bygger idag", i kronor och procent.
- **Kostnadsfördelning:** en tabell per artikel med andel av kostnaden, sorterad fallande.
- En siffra som bygger på en uppskattning (slut på lager, saknat pris) markeras med ett "≈".

### S1 – Webhooks (om tid finns)
- `POST /webhooks/accounted` tar emot händelser och verifierar `X-Gnubok-Signature` med `WEBHOOK_SECRET`. Exakt signaturschema: se Accounteds dokumentation för webhooks.
- `supplier_invoice.registered` och `supplier_invoice.credited` synkar den fakturan och kör matchningen. Om en ny prisändring passerar larmgränsen loggas den överst på startsidan.
- `invoice.paid` synkar fakturan till `sale`.
- Svara på `webhook.verification` med challenge-värdet.
- Ett skript `npm run register-webhooks` skapar de tre prenumerationerna via `POST /webhooks` och skriver ut den returnerade hemligheten.

### S2 – Lagervärde och export (om tid finns)
- Totalt lagervärde per datum, plus export av lagret som CSV.
- Text som förklarar att lagervärdet kan jämföras med lagerkonto 14xx i balansräkningen. Styckkoll bokför ingenting.

## 6. Gränssnitt

En sida med flikar: **Start**, **Att koppla**, **Prisändringar**, **Produkter**, **Lager**, **Inställningar**.
- **Start:** knappen "Synka", tid för senaste synk, antal omatchade rader (länk), de tre största prisändringarna och marginalen per produkt.
- Alla belopp i SEK exkl. moms med två decimaler, och datum som ÅÅÅÅ-MM-DD.
- Varje siffra som bygger på fakturor har en länk eller tooltip som visar vilka fakturor (leverantör, fakturanummer, datum).

## 7. Icke-funktionella krav

- API-nyckeln läses bara från `.env`, loggas aldrig och skickas aldrig till webbläsaren.
- API-anrop: vid HTTP 429 eller 5xx görs upp till 3 omförsök med växande väntetid. Felkoder och meddelanden från Accounted visas i gränssnittet.
- Inga skrivanrop mot Accounted i MVP.
- Testdata: ett skript `npm run seed-demo` lägger in exempeldata (3 leverantörer, 10 artiklar, 1 produkt med recept, 8 fakturor varav 2 med prishöjning) direkt i SQLite, så att appen kan visas utan riktiga fakturor. Märk demodata tydligt.

## 8. Tester (minimum)

Enhetstester (Vitest) för de rena beräkningsfunktionerna, utan nätverk:
1. FIFU: två inköp (100 st á 1,00 och 100 st á 1,20), förbrukning 150 st → kostnad 100 × 1,00 + 50 × 1,20 = 160,00.
2. Fraktfördelning: materialrader 300 och 700 kr, frakt 100 kr → andelar 30 och 70 kr.
3. `consume_on = both`: bygge 3 st 1 dec, försäljning 2 st 5 dec och 3 st 10 dec → förbrukning 3 + 0 + 2 = 5.
4. Receptversion: förbrukning före och efter `valid_from` använder olika versioner.
5. Prisändring: påverkan = (1,20 − 1,00) × 180 × 1,05 = 37,80 kr per produkt.
6. Valuta: 100 EUR med kurs 11,5 → 1 150 SEK.

## 9. Projektstruktur

```
styckkoll/
  src/
    server.ts            # webbserver och routes
    accounted.ts         # API-klient: auth, paginering, omförsök
    sync.ts              # M1, S1
    match.ts             # M2 inkl. fraktfördelning
    calc/fifo.ts         # M5
    calc/prices.ts       # M4
    calc/costs.ts        # M6
    db.ts                # schema och migrering
    views/               # HTML
  scripts/seed-demo.ts
  scripts/register-webhooks.ts
  test/calc.test.ts
  .env.example
  README.md
```

## 10. README och inlämning

README ska innehålla en mening om vad appen gör och tre rader för att komma igång:
1. `git clone … && cd styckkoll && npm install`
2. Kopiera `.env.example` till `.env` och fyll i API-nyckel och company id (Accounted › Agenter / API).
3. `npm run dev`, öppna http://localhost:3000 och klicka "Synka", eller kör `npm run seed-demo` först för att testa utan egna fakturor.

För inlämningen: en skärminspelning på max 60 sekunder som visar Synka → Att koppla → Prisändringar → Produkter.
