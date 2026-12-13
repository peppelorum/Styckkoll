using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Styckkoll.Api;

var date = new DateOnly(2026, 12, 1);
var fifo = InventoryMath.Fifo(
    [new(date, 100, 1m, "a"), new(date.AddDays(1), 100, 1.2m, "b")],
    [new(date.AddDays(2), 150, "build")]);
if (fifo.Cost != 160m || fifo.RemainingQuantity != 50 || fifo.Estimated)
    throw new Exception("FIFU-beräkningen blev fel.");
var freight = InventoryMath.AllocateFreight([300m, 700m], 100m);
if (freight[0] != 30m || freight[1] != 70m)
    throw new Exception("Fraktfördelningen blev fel.");
var consumption = InventoryMath.Consumption(
    [new(date, 3, true), new(date.AddDays(4), 2, false), new(date.AddDays(9), 3, false)], "both");
if (consumption.Sum(entry => entry.Quantity) != 5)
    throw new Exception("Förbrukningen dubbelräknades.");
if (InventoryMath.PriceImpact(1, 1.2m, 180, 5) != 37.8m || InventoryMath.ToSek(100, 11.5m) != 1150m)
    throw new Exception("Pris- eller valutaomräkningen blev fel.");
var shortage = InventoryMath.Fifo([], [new(date, 1, "build")]);
if (shortage.Cost is not null || !shortage.Estimated)
    throw new Exception("Saknat pris måste markeras som okänt.");

var ledger = StockLedger.Calculate([
    new(date, StockMovementKind.Purchase, 100, 1),
    new(date.AddDays(1), StockMovementKind.Purchase, 100, 1.2m),
    new(date.AddDays(2), StockMovementKind.Consumption, 150),
    new(date.AddDays(3), StockMovementKind.Count, 40)
]);
if (ledger.ConsumedCost != 160 || ledger.Quantity != 40 || ledger.Value != 48 ||
    ledger.Differences.Single().Quantity != 10 || ledger.Differences.Single().Value != 12)
    throw new Exception("FIFU eller inventering blev fel.");
var surplus = StockLedger.Calculate([new(date, StockMovementKind.Count, 5)]);
if (surplus.Quantity != 5 || surplus.Value is not null || !surplus.Estimated ||
    surplus.Differences.Single().Value is not null)
    throw new Exception("Inventerat överskott utan pris måste markeras som okänt.");
var lastUnit = StockLedger.Calculate([
    new(date, StockMovementKind.Purchase, 100, 1),
    new(date.AddDays(1), StockMovementKind.Purchase, 100, 1.2m),
    new(date.AddDays(2), StockMovementKind.Consumption, 149),
    new(date.AddDays(2), StockMovementKind.Consumption, 1, Reference: "last")
]);
if (lastUnit.ConsumedCost != 160 || lastUnit.Valuations.Single().Cost != 1.2m)
    throw new Exception("Kostnaden för den senaste enheten måste följa FIFU, inte snittet för hela bygget.");

var invoiceLines = new List<SourceLineResponse>
{
    Line(1, "material", 1, 2, 300),
    Line(1, "material", 2, 1, 700),
    Line(1, "freight", null, null, 100),
    Line(2, "material", 1, 1, 999) with { Source = "inbox" }
};
var calculated = PurchaseCalculator.Calculate(invoiceLines);
if (calculated.Purchases.Count != 2 || calculated.Purchases[0].Quantity != 20 ||
    calculated.Purchases[0].UnitPriceSek != 15 || calculated.Purchases[0].UnitCostSek != 16.5m ||
    calculated.Purchases[1].UnitCostSek != 77 || calculated.Purchases[0].Booked != false)
    throw new Exception("Matchning, enhetsomräkning eller frakt blev fel.");
calculated = PurchaseCalculator.Calculate([.. invoiceLines, Line(1, "unmatched", null, null, 50)]);
if (calculated.Purchases.Any(p => p.UnitCostSek is not null) || calculated.Warnings.Count == 0)
    throw new Exception("Frakt får inte fördelas när fakturan innehåller okopplade rader.");
calculated = PurchaseCalculator.Calculate([.. invoiceLines, Line(3, "material", 1, 1, -10) with { IsCredit = true }]);
if (calculated.Purchases.Count != 0 || calculated.Warnings.Count == 0)
    throw new Exception("Krediterade inköp får inte användas utan avstämning.");
calculated = PurchaseCalculator.Calculate([.. invoiceLines, Line(3, "material", 1, 1, -10) with { IsCredit = true, Status = "reversed" }]);
if (calculated.Purchases.Count != 2 || calculated.Warnings.Count != 0)
    throw new Exception("En återställd kreditfaktura får inte spärra leverantörens inköp.");
calculated = PurchaseCalculator.Calculate([Line(4, "material", 1, 1, 100) with { Currency = "EUR", ExchangeRate = null }]);
if (calculated.Purchases.Count != 0 || calculated.Warnings.Count == 0)
    throw new Exception("Valuta utan kurs får inte räknas som SEK.");

var handler = new FakeHandler();
var http = new HttpClient(handler) { BaseAddress = new Uri("https://app.accounted.se/") };
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ACCOUNTED_API_KEY"] = "test-key"
}).Build();
var client = new AccountedClient(http, config);

var invoices = await client.GetSupplierInvoices(CancellationToken.None);
if (invoices.Count != 2 || invoices[0].SupplierName != "Leverantör" ||
    invoices[0].Invoice.GetProperty("items").GetArrayLength() != 1 ||
    handler.Requests.Count != 5 || !handler.Requests[2].Contains("cursor=next"))
    throw new Exception("Paginering eller hämtning av fakturarader misslyckades.");

handler.RepeatCursor = true;
try
{
    await client.GetCompanies(CancellationToken.None);
    throw new Exception("Upprepad sidmarkör upptäcktes inte.");
}
catch (AccountedException)
{
}

handler.RepeatCursor = false;
handler.MissingItems = true;
try
{
    await client.GetSupplierInvoices(CancellationToken.None);
    throw new Exception("Faktura utan rader upptäcktes inte.");
}
catch (AccountedException)
{
}

using var database = new SqliteConnection("Data Source=:memory:");
database.Open();
Database.Initialize(database);
Execute(database, """
    INSERT INTO product (id, name, list_price_sek) VALUES (1, 'Produkt', '16000');
    INSERT INTO article (id, name, unit) VALUES (1, 'Material', 'st');
    INSERT INTO recipe (id, product_id, version) VALUES (1, 1, 1);
    INSERT INTO recipe_line (recipe_id, article_id, quantity, waste_pct, included)
    VALUES (1, 1, '245', '5', 1);
    INSERT INTO article_offer (article_id, package_quantity, package_price_ex_vat, currency, estimated)
    VALUES (1, '500', '460.5', 'SEK', 0);
    UPDATE recipe SET valid_from = '2026-12-13' WHERE id = 1;
    """);
Database.Initialize(database);
ExpectConstraint(database, "UPDATE recipe_line SET quantity = '1' WHERE recipe_id = 1;");
ExpectConstraint(database, "DELETE FROM recipe WHERE id = 1;");
ExpectConstraint(database, "INSERT INTO recipe (product_id, version, valid_from) VALUES (1, 2, '2026-12-13');");
ExpectConstraint(database, "INSERT INTO article_offer (article_id, package_quantity, currency, estimated) VALUES (999, '1', 'SEK', 0);");
ExpectConstraint(database, "INSERT INTO article_offer (article_id, package_quantity, currency, estimated) VALUES (1, '1x', 'SEK', 0);");

using var unknownDatabase = new SqliteConnection("Data Source=:memory:");
unknownDatabase.Open();
Execute(unknownDatabase, "CREATE TABLE existing_data (value TEXT);");
try
{
    Database.Initialize(unknownDatabase);
    throw new Exception("En okänd databas accepterades.");
}
catch (InvalidOperationException exception) when (exception.Message.Contains("saknar versionsinformation"))
{
}

var testPath = Path.GetTempFileName();
try
{
    Database.Initialize(testPath);
    var before = DateOnly.FromDateTime(DateTime.Now).AddDays(-10).ToString("yyyy-MM-dd");
    var after = DateOnly.FromDateTime(DateTime.Now).AddDays(-5).ToString("yyyy-MM-dd");
    using (var testDb = Database.Open(testPath))
    {
        using var command = testDb.CreateCommand();
        command.CommandText = """
            INSERT INTO article(id,name,unit) VALUES(1,'Material','st');
            INSERT INTO product(id,name,consume_on) VALUES(1,'Produkt','build');
            INSERT INTO recipe(id,product_id,version) VALUES(1,1,1),(2,1,2);
            INSERT INTO recipe_line(recipe_id,article_id,quantity,waste_pct,included)
                VALUES(1,1,'1','0',1),(2,1,'3','0',1);
            UPDATE recipe SET valid_from=$before WHERE id=1;
            UPDATE recipe SET valid_from=$after WHERE id=2;
            INSERT INTO build(product_id,quantity,date) VALUES(1,1,$before),(1,1,$after);
            INSERT INTO source_document(id,source,source_id,supplier_key,supplier_name,invoice_date,currency,is_credit,status,booked)
                VALUES(1,'invoice','test','supplier','Leverantör',$before,'SEK',0,'registered',1);
            INSERT INTO source_line(document_id,line_index,description,quantity,unit_price,line_total)
                VALUES(1,0,'Material','100','1','100');
            INSERT INTO article_alias(supplier_key,pattern,article_id,factor) VALUES('supplier','Material',1,'1');
            """;
        command.Parameters.AddWithValue("$before", before);
        command.Parameters.AddWithValue("$after", after);
        command.ExecuteNonQuery();
    }
    var environment = WebApplication.CreateBuilder().Environment;
    var testConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["STYCKKOLL_DB_PATH"] = testPath }).Build();
    var catalog = new CatalogService(environment, testConfig);
    var matching = new MatchingService(environment, testConfig);
    var inventory = new InventoryService(environment, testConfig, catalog, matching);
    var historical = inventory.Stock();
    if (historical.Warnings.Count != 0 || historical.Stock.Single().Quantity != 96 ||
        historical.LastConsumption.Single().CostSek != 3 || historical.LastConsumption.Single().Estimated)
        throw new Exception("Förbrukningen använde inte rätt receptversion för varje datum.");
    using (var testDb = Database.Open(testPath))
    {
        using var command = testDb.CreateCommand();
        command.CommandText = """
            INSERT INTO settings(key,value) VALUES('customer_snapshot_complete','1');
            INSERT INTO customer_invoice(id,raw_json) VALUES('invoice-1',$json);
            """;
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(new
        {
            id = "invoice-1", document_type = "invoice", status = "paid", invoice_date = before,
            paid_at = after + "T12:00:00Z", currency = "EUR", exchange_rate = 11.5m,
            items = new[] { new { article_id = "sale-article", quantity = 1, unit_price = 100 } }
        }));
        command.ExecuteNonQuery();
    }
    catalog.UpdateProduct(1, new("Produkt", null, "sale-article", null, "build"));
    using (var testDb = Database.Open(testPath))
    using (var command = testDb.CreateCommand())
    {
        command.CommandText = "SELECT unit_price_sek,paid_date FROM sale;";
        using var reader = command.ExecuteReader();
        if (!reader.Read() || decimal.Parse(reader.GetString(0), System.Globalization.CultureInfo.InvariantCulture) != 1150 ||
            reader.GetString(1) != after)
            throw new Exception("Kundfakturans valuta, betaldatum eller produktkoppling blev fel.");
    }
    catalog.UpdateProduct(1, new("Produkt", null, null, null, "build"));
    using (var testDb = Database.Open(testPath))
    using (var command = testDb.CreateCommand())
    {
        command.CommandText = "SELECT COUNT(*) FROM sale;";
        if ((long)command.ExecuteScalar()! != 0)
            throw new Exception("Försäljningen uppdaterades inte när produktkopplingen togs bort.");
    }
    try
    {
        DemoSeed.Seed(testPath);
        throw new Exception("Demodata tilläts i en använd databas.");
    }
    catch (InvalidOperationException exception) when (exception.Message.Contains("tom, separat databas"))
    {
    }
}
finally
{
    File.Delete(testPath);
}

var syncPath = Path.GetTempFileName();
try
{
    Database.Initialize(syncPath);
    var environment = WebApplication.CreateBuilder().Environment;
    var syncConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["STYCKKOLL_DB_PATH"] = syncPath }).Build();
    var fake = new FakeSyncClient();
    var sync = new SyncService(fake, environment, syncConfig);
    await sync.Sync(CancellationToken.None);
    await sync.Sync(CancellationToken.None);
    fake.InvalidLine = true;
    try
    {
        await sync.Sync(CancellationToken.None);
        throw new Exception("Synken accepterade en fakturarad utan beskrivning.");
    }
    catch (AccountedException)
    {
    }
    using var syncDb = Database.Open(syncPath);
    using var command = syncDb.CreateCommand();
    command.CommandText = "SELECT COUNT(*),MIN(description) FROM source_line;";
    using var reader = command.ExecuteReader();
    if (!reader.Read() || reader.GetInt64(0) != 1 || reader.GetString(1) != "Material")
        throw new Exception("Synk var inte idempotent eller återställde inte transaktionen vid fel.");
}
finally
{
    File.Delete(syncPath);
}

Console.WriteLine("Kontrollerna lyckades.");

static SourceLineResponse Line(long documentId, string kind, long? articleId, decimal? factor, decimal value) =>
    new(documentId, 0, "invoice", "supplier", "Leverantör", "1", "2026-12-01", "SEK", null, false,
        "registered", false, "Material", 10, "st", null, value, kind, articleId, factor);

static void Execute(SqliteConnection connection, string sql)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
}

static void ExpectConstraint(SqliteConnection connection, string sql)
{
    try
    {
        Execute(connection, sql);
    }
    catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
    {
        return;
    }
    throw new Exception("Databasen accepterade en ogiltig ändring.");
}

sealed class FakeSyncClient : IAccountedClient
{
    public bool InvalidLine { get; set; }
    public Task<string> GetCompanyId(CancellationToken cancellationToken) => Task.FromResult("company");
    public Task<IReadOnlyList<CompanyResponse>> GetCompanies(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CompanyResponse>>([new("company", "Test")]);
    public Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoices(CancellationToken cancellationToken) =>
        GetSupplierInvoicesSince(null, cancellationToken);
    public Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoicesSince(DateTimeOffset? updatedSince, CancellationToken cancellationToken)
    {
        var json = InvalidLine
            ? """{"id":"invoice","supplier_id":"supplier","items":[{}]}"""
            : """{"id":"invoice","supplier_id":"supplier","invoice_date":"2026-01-01","currency":"SEK","items":[{"description":"Material","quantity":1,"unit_price":1}]}""";
        using var document = JsonDocument.Parse(json);
        return Task.FromResult<IReadOnlyList<SupplierInvoiceResponse>>([new("Leverantör", document.RootElement.Clone())]);
    }
    public Task<IReadOnlyList<JsonElement>> GetInboxItems(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JsonElement>>([]);
    public Task<IReadOnlyList<JsonElement>> GetCustomerInvoices(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JsonElement>>([]);
    public Task<IReadOnlyList<JsonElement>> GetArticles(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JsonElement>>([]);
}

sealed class FakeHandler : HttpMessageHandler
{
    public List<string> Requests { get; } = [];
    public bool RepeatCursor { get; set; }
    public bool MissingItems { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization?.ToString() != "Bearer test-key")
            throw new Exception("Autentisering saknas.");
        var path = request.RequestUri!.PathAndQuery;
        Requests.Add(path);
        var body = path switch
        {
            var p when p.StartsWith("/api/v1/companies?") && RepeatCursor =>
                """{"data":[],"meta":{"next_cursor":"same"}}""",
            var p when p.StartsWith("/api/v1/companies?") =>
                """{"data":[{"id":"c1","name":"Företag"}],"meta":{"next_cursor":null}}""",
            var p when p.Contains("supplier-invoices?") && !p.Contains("cursor=") =>
                """{"data":[{"id":"i1","supplier_name":"Leverantör"}],"meta":{"next_cursor":"next"}}""",
            var p when p.Contains("supplier-invoices?") =>
                """{"data":[{"id":"i2","supplier_name":"Leverantör"}],"meta":{"next_cursor":null}}""",
            var p when p.Contains("supplier-invoices/") && MissingItems =>
                """{"data":{},"meta":{}}""",
            var p when p.Contains("supplier-invoices/") && p.EndsWith("?expand=items") =>
                """{"data":{"items":[{"description":"Material"}]},"meta":{}}""",
            _ => throw new Exception("Oväntat API-anrop.")
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }
}
