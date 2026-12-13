using System.Globalization;

namespace Styckkoll.Api;

public sealed record CostLineResponse(long ArticleId, string Article, string Unit, decimal Quantity,
    decimal? UnitCostSek, decimal? CostSek, PurchaseResponse? Purchase);
public sealed record ProductCostResponse(long ProductId, string Product, string? RecipeValidFrom,
    decimal? PriceSek, string? PriceSource, decimal? CostSek, decimal? ContributionSek,
    decimal? ContributionPercent, bool ContainsUnbookedOrUnknown, IReadOnlyList<CostLineResponse> Lines,
    LastConsumptionResponse? LastConsumption);
public sealed record PriceChangeResponse(long ArticleId, string Article, string Supplier,
    PurchaseResponse Previous, PurchaseResponse Latest, decimal? ChangePercent, decimal? Average12Months,
    long ProductId, string Product, decimal ImpactSek, decimal? ContributionPercent,
    bool DifferentPurchaseSizes, bool Alert);
public sealed record ReportResponse(IReadOnlyList<ProductCostResponse> Products,
    IReadOnlyList<PriceChangeResponse> PriceChanges, IReadOnlyList<string> Warnings);

public sealed class Reports(ICatalogService catalog, IMatchingService matching, ISettingsService settings, IInventoryService inventory,
    IWebHostEnvironment environment, IConfiguration configuration)
{
    public ReportResponse Calculate()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var purchases = PurchaseCalculator.Calculate(matching.Lines());
        var limits = settings.Get();
        var usable = purchases.Purchases.Where(p => DateOnly.ParseExact(p.Date, "yyyy-MM-dd") <= today).ToList();
        var warnings = purchases.Warnings.ToList();
        foreach (var group in usable.GroupBy(p => p.ArticleId))
        {
            var latestDate = group.Max(p => p.Date);
            if (group.Where(p => p.Date == latestDate).Select(p => p.UnitCostSek).Distinct().Skip(1).Any())
                warnings.Add("Flera olika inköpspriser har samma senaste fakturadatum; ordningen kan inte avgöras.");
        }
        var products = catalog.CurrentProducts();
        var latestConsumption = inventory.Stock().LastConsumption.ToDictionary(c => c.ProductId);
        var costs = new List<ProductCostResponse>();
        using var db = Database.Open(Database.PathFor(environment, configuration));
        foreach (var product in products)
        {
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT unit_price_sek FROM sale WHERE product_id=$id AND unit_price_sek IS NOT NULL AND sale_date <= $today
                ORDER BY sale_date DESC,id DESC LIMIT 1;
                """;
            command.Parameters.AddWithValue("$id", product.Id);
            command.Parameters.AddWithValue("$today", today.ToString("yyyy-MM-dd"));
            var salePrice = command.ExecuteScalar() as string;
            var price = salePrice is null ? product.ListPriceSek : decimal.Parse(salePrice, CultureInfo.InvariantCulture);
            var lines = product.Lines.Where(line => line.Included).Select(line =>
            {
                var latest = usable.Where(p => p.ArticleId == line.ArticleId)
                    .OrderByDescending(p => p.Date).ThenByDescending(p => p.DocumentId).FirstOrDefault();
                var quantity = line.Quantity * (1 + line.WastePercent / 100);
                return new CostLineResponse(line.ArticleId, line.Name, line.Unit, quantity, latest?.UnitCostSek,
                    latest?.UnitCostSek * quantity, latest);
            }).OrderByDescending(line => line.CostSek).ToList();
            var complete = product.ValidFrom is not null && lines.Count > 0 &&
                lines.All(line => line.CostSek is not null) && warnings.Count == 0;
            decimal? cost = complete ? lines.Sum(line => line.CostSek!.Value) : null;
            var contribution = price - cost;
            costs.Add(new(product.Id, product.Name, product.ValidFrom, price,
                salePrice is not null ? "kundfaktura" : price is not null ? "listpris" : null,
                cost, contribution, price > 0 ? contribution / price * 100 : null,
                lines.Any(line => line.Purchase is { Booked: not true }), lines,
                latestConsumption.GetValueOrDefault(product.Id)));
        }

        var changes = new List<PriceChangeResponse>();
        foreach (var group in usable.GroupBy(p => (p.ArticleId, p.SupplierKey)))
        {
            var ordered = group.OrderByDescending(p => p.Date).ThenByDescending(p => p.DocumentId).ToList();
            if (ordered.Count < 2)
                continue;
            var latest = ordered[0];
            var previous = ordered[1];
            if (latest.Date == previous.Date)
            {
                warnings.Add($"Prisjämförelse för {latest.Supplier} saknar entydig ordning mellan fakturor samma dag.");
                continue;
            }
            var yearly = ordered.Where(p => DateOnly.ParseExact(p.Date, "yyyy-MM-dd") >= today.AddYears(-1)).ToList();
            decimal? average = yearly.Count > 0
                ? yearly.Sum(p => p.UnitPriceSek * p.Quantity) / yearly.Sum(p => p.Quantity) : null;
            foreach (var product in products)
            {
                var line = product.Lines.FirstOrDefault(l => l.Included && l.ArticleId == group.Key.ArticleId);
                if (line is null)
                    continue;
                var impact = InventoryMath.PriceImpact(previous.UnitPriceSek, latest.UnitPriceSek, line.Quantity, line.WastePercent);
                var contribution = costs.First(c => c.ProductId == product.Id).ContributionSek;
                decimal? percent = contribution > 0 ? impact / contribution * 100 : null;
                changes.Add(new(group.Key.ArticleId, line.Name, latest.Supplier, previous, latest,
                    previous.UnitPriceSek != 0 ? (latest.UnitPriceSek - previous.UnitPriceSek) / previous.UnitPriceSek * 100 : null,
                    average, product.Id, product.Name, impact, percent,
                    Math.Max(previous.Quantity, latest.Quantity) > 3 * Math.Min(previous.Quantity, latest.Quantity),
                    impact >= limits.AlertKrPerProduct || percent >= limits.AlertPctOfMargin));
            }
        }
        return new(costs, changes.OrderByDescending(c => c.ImpactSek).ToList(), warnings.Distinct().ToList());
    }
}
