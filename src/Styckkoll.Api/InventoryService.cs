using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

/// <summary>Ett manuellt registrerat bygge.</summary>
public sealed record BuildResponse(long Id, long ProductId, int Quantity, string Date, string? Note);
/// <summary>Uppgifter för att registrera ett bygge.</summary>
public sealed record CreateBuildRequest(long ProductId, int Quantity, string Date, string? Note);
/// <summary>Uppgifter för att registrera ett inventerat saldo.</summary>
public sealed record SaveStockCountRequest(long ArticleId, string Date, decimal Quantity);
/// <summary>Ett beräknat lagersaldo med inventeringsdifferenser.</summary>
public sealed record StockResponse(long ArticleId, string Article, string Unit, decimal? Quantity, decimal? ValueSek,
    PurchaseResponse? LatestPurchase, int? DaysSincePurchase, bool Estimated,
    IReadOnlyList<StockCountDifference> Differences);
/// <summary>FIFU-kostnaden för den senaste förbrukade enheten av en produkt.</summary>
public sealed record LastConsumptionResponse(long ProductId, string Date, decimal? CostSek, bool Estimated);
/// <summary>Lager och varningar om ofullständigt underlag.</summary>
public sealed record InventoryResponse(IReadOnlyList<StockResponse> Stock, IReadOnlyList<string> Warnings,
    IReadOnlyList<LastConsumptionResponse> LastConsumption);

public interface IInventoryService
{
    IReadOnlyList<BuildResponse> Builds();
    BuildResponse CreateBuild(CreateBuildRequest request);
    void SaveStockCount(SaveStockCountRequest request);
    InventoryResponse Stock();
}

public sealed class InventoryService(IWebHostEnvironment environment, IConfiguration configuration,
    ICatalogService catalog, IMatchingService matching) : IInventoryService
{
    private SqliteConnection Open() => Database.Open(Database.PathFor(environment, configuration));

    public IReadOnlyList<BuildResponse> Builds()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id,product_id,quantity,date,note FROM build ORDER BY date DESC,id DESC;";
        using var reader = command.ExecuteReader();
        var result = new List<BuildResponse>();
        while (reader.Read())
            result.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        return result;
    }

    public BuildResponse CreateBuild(CreateBuildRequest request)
    {
        if (request.Quantity <= 0 || !ValidDate(request.Date))
            throw new RequestException(400, "Ange ett positivt antal och ett giltigt datum som inte ligger i framtiden.");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO build(product_id,quantity,date,note) VALUES ($product,$quantity,$date,$note) RETURNING id;
            """;
        command.Parameters.AddWithValue("$product", request.ProductId);
        command.Parameters.AddWithValue("$quantity", request.Quantity);
        command.Parameters.AddWithValue("$date", request.Date);
        command.Parameters.AddWithValue("$note", (object?)request.Note ?? DBNull.Value);
        try
        {
            return new((long)command.ExecuteScalar()!, request.ProductId, request.Quantity, request.Date, request.Note);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new RequestException(400, "Produkten finns inte.");
        }
    }

    public void SaveStockCount(SaveStockCountRequest request)
    {
        if (request.Quantity < 0 || !ValidDate(request.Date))
            throw new RequestException(400, "Ange ett icke-negativt antal och ett giltigt datum som inte ligger i framtiden.");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO stock_count(article_id,date,quantity)
            SELECT id,$date,$quantity FROM article WHERE id=$article AND stocked=1
            ON CONFLICT(article_id,date) DO UPDATE SET quantity=excluded.quantity;
            """;
        command.Parameters.AddWithValue("$article", request.ArticleId);
        command.Parameters.AddWithValue("$date", request.Date);
        command.Parameters.AddWithValue("$quantity", request.Quantity.ToString(CultureInfo.InvariantCulture));
        if (command.ExecuteNonQuery() != 1)
            throw new RequestException(404, "Lagerartikeln finns inte.");
    }

    public InventoryResponse Stock()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var purchases = PurchaseCalculator.Calculate(matching.Lines());
        var warnings = purchases.Warnings.ToList();
        var movements = new Dictionary<long, List<StockMovement>>();
        void Add(long id, StockMovement movement)
        {
            if (!movements.TryGetValue(id, out var list))
                movements[id] = list = [];
            list.Add(movement);
        }
        foreach (var purchase in purchases.Purchases)
        {
            var date = DateOnly.ParseExact(purchase.Date, "yyyy-MM-dd");
            if (date <= today)
                Add(purchase.ArticleId, new(date, StockMovementKind.Purchase, purchase.Quantity,
                    purchase.UnitCostSek, purchase.Booked is not true));
        }
        foreach (var group in purchases.Purchases.Where(p => DateOnly.ParseExact(p.Date, "yyyy-MM-dd") <= today)
                     .GroupBy(p => (p.ArticleId, p.Date)))
            if (group.Select(p => p.UnitCostSek).Distinct().Skip(1).Any())
                warnings.Add($"Flera inköpspriser för samma artikel har datumet {group.Key.Date}; FIFU-ordningen är okänd.");
        using var db = Open();
        var events = new Dictionary<long, List<BuildOrSale>>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = """
                SELECT product_id,date,quantity,1 FROM build
                UNION ALL SELECT product_id,paid_date,quantity,0 FROM sale WHERE paid=1;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var productId = reader.GetInt64(0);
                var text = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", out var date) ||
                    !decimal.TryParse(reader.GetString(2), NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity) ||
                    quantity <= 0)
                {
                    warnings.Add("Ett bygge eller en betald fakturarad har ogiltigt datum eller antal.");
                    continue;
                }
                if (date > today)
                    continue;
                if (!events.TryGetValue(productId, out var list))
                    events[productId] = list = [];
                list.Add(new(date, quantity, reader.GetInt64(3) != 0));
            }
        }
        var products = catalog.Products().ToDictionary(p => p.Id);
        var latestConsumption = new Dictionary<long, (string Reference, DateOnly Date, int Lines, bool WholeUnit)>();
        foreach (var (productId, productEvents) in events)
        {
            var eventIndex = 0;
            foreach (var consumed in InventoryMath.Consumption(productEvents, products[productId].ConsumeOn))
            {
                var reference = $"{productId}:{eventIndex++}";
                using var command = db.CreateCommand();
                command.CommandText = """
                    SELECT rl.article_id,rl.quantity,rl.waste_pct
                    FROM recipe_line rl WHERE rl.included=1 AND rl.recipe_id=(
                      SELECT id FROM recipe WHERE product_id=$product AND valid_from IS NOT NULL AND valid_from <= $date
                      ORDER BY valid_from DESC,version DESC LIMIT 1);
                    """;
                command.Parameters.AddWithValue("$product", productId);
                command.Parameters.AddWithValue("$date", consumed.Date.ToString("yyyy-MM-dd"));
                using var reader = command.ExecuteReader();
                var count = 0;
                while (reader.Read())
                {
                    count++;
                    var quantity = decimal.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
                    var waste = decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
                    var perUnit = quantity * (1 + waste / 100);
                    if (consumed.Quantity > 1)
                        Add(reader.GetInt64(0), new(consumed.Date, StockMovementKind.Consumption,
                            (consumed.Quantity - 1) * perUnit));
                    Add(reader.GetInt64(0), new(consumed.Date, StockMovementKind.Consumption,
                        Math.Min(1, consumed.Quantity) * perUnit, Reference: reference));
                }
                latestConsumption[productId] = (reference, consumed.Date, count, consumed.Quantity >= 1);
                if (count == 0)
                    warnings.Add($"Publicerat recept saknas för {products[productId].Name} den {consumed.Date:yyyy-MM-dd}.");
            }
        }
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT article_id,date,quantity FROM stock_count ORDER BY date;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var date = DateOnly.ParseExact(reader.GetString(1), "yyyy-MM-dd");
                if (date <= today)
                    Add(reader.GetInt64(0), new(date, StockMovementKind.Count,
                        decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
            }
        }
        var stock = new List<StockResponse>();
        var valuations = new Dictionary<string, List<ConsumptionValuation>>();
        var ambiguousReferences = new HashSet<string>();
        foreach (var article in catalog.Articles())
        {
            var articleMovements = movements.GetValueOrDefault(article.Id) ?? [];
            foreach (var group in articleMovements.Where(m => m.Kind == StockMovementKind.Consumption && m.Reference is not null)
                         .GroupBy(m => m.Date))
                if (group.Select(m => m.Reference).Distinct().Skip(1).Any())
                    foreach (var movement in group)
                        ambiguousReferences.Add(movement.Reference!);
            var ledger = StockLedger.Calculate(articleMovements);
            foreach (var valuation in ledger.Valuations)
            {
                if (!valuations.TryGetValue(valuation.Reference, out var list))
                    valuations[valuation.Reference] = list = [];
                list.Add(valuation);
            }
            if (!article.Stocked)
                continue;
            var latest = purchases.Purchases.Where(p => p.ArticleId == article.Id &&
                    DateOnly.ParseExact(p.Date, "yyyy-MM-dd") <= today)
                .OrderByDescending(p => p.Date).ThenByDescending(p => p.DocumentId).FirstOrDefault();
            var days = latest is null ? (int?)null : today.DayNumber - DateOnly.ParseExact(latest.Date, "yyyy-MM-dd").DayNumber;
            stock.Add(new(article.Id, article.Name, article.Unit, warnings.Count == 0 ? ledger.Quantity : null,
                warnings.Count == 0 ? ledger.Value : null, latest, days, ledger.Estimated,
                warnings.Count == 0 ? ledger.Differences : []));
        }
        var last = latestConsumption.Select(entry =>
        {
            var (reference, date, lines, wholeUnit) = entry.Value;
            var costs = valuations.GetValueOrDefault(reference) ?? [];
            var complete = warnings.Count == 0 && wholeUnit && lines > 0 && costs.Count == lines &&
                costs.All(c => c.Cost is not null) && !ambiguousReferences.Contains(reference);
            return new LastConsumptionResponse(entry.Key, date.ToString("yyyy-MM-dd"),
                complete ? costs.Sum(c => c.Cost!.Value) : null, !complete || costs.Any(c => c.Estimated));
        }).ToList();
        return new(stock, warnings.Distinct().ToList(), last);
    }

    private static bool ValidDate(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", out var date) && date <= DateOnly.FromDateTime(DateTime.Now);
}
