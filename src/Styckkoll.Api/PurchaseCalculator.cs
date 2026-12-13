namespace Styckkoll.Api;

/// <summary>Ett matchat inköp i artikelns enhet, med och utan frakt.</summary>
public sealed record PurchaseResponse(long ArticleId, string SupplierKey, string Supplier, string? InvoiceNumber,
    string Date, decimal Quantity, decimal UnitPriceSek, decimal? UnitCostSek, long DocumentId, bool? Booked);
/// <summary>Inköp och begränsningar som behöver granskas.</summary>
public sealed record PurchasesResponse(IReadOnlyList<PurchaseResponse> Purchases, IReadOnlyList<string> Warnings);

public static class PurchaseCalculator
{
    public static PurchasesResponse Calculate(IReadOnlyList<SourceLineResponse> lines)
    {
        var result = new List<PurchaseResponse>();
        var warnings = new HashSet<string>();
        var creditedSuppliers = lines.Where(line => line.Source == "invoice" && line.IsCredit && line.Status != "reversed")
            .Select(line => line.SupplierKey).ToHashSet(StringComparer.Ordinal);
        foreach (var group in lines.Where(line => line.Source == "invoice").GroupBy(line => line.DocumentId))
        {
            var first = group.First();
            if (first.IsCredit || first.Status == "reversed")
                continue;
            if (group.Any(line => line.Kind == "unmatched"))
                warnings.Add($"En faktura från {first.Supplier} innehåller okopplade rader.");
            if (creditedSuppliers.Contains(first.SupplierKey) || first.Status == "credited")
            {
                warnings.Add($"Kreditfaktura för {first.Supplier} kräver avstämning innan inköpen kan användas.");
                continue;
            }
            if (!DateOnly.TryParseExact(first.Date, "yyyy-MM-dd", out _))
            {
                warnings.Add($"Fakturadatum saknas eller är ogiltigt för {first.Supplier}.");
                continue;
            }
            var rate = first.Currency == "SEK" ? 1m : first.ExchangeRate;
            if (rate is null or <= 0)
            {
                warnings.Add($"Valutakurs saknas för en faktura från {first.Supplier}.");
                continue;
            }
            var material = new List<(SourceLineResponse Line, decimal Quantity, decimal Value)>();
            var invalidMaterial = false;
            foreach (var line in group.Where(line => line.Kind == "material"))
            {
                var lineValue = line.LineTotal ?? (line.Quantity * line.UnitPrice);
                if (line.ArticleId is null || line.Quantity is null or <= 0 ||
                    line.Factor is null or <= 0 || lineValue is null or < 0)
                {
                    warnings.Add($"En materialrad från {first.Supplier} saknar giltigt antal eller pris.");
                    invalidMaterial = true;
                    continue;
                }
                material.Add((line, line.Quantity.Value * line.Factor.Value, lineValue.Value * rate.Value));
            }
            var freightLines = group.Where(line => line.Kind == "freight").ToList();
            decimal? freight = 0;
            foreach (var line in freightLines)
            {
                var value = line.LineTotal ?? line.Quantity * line.UnitPrice;
                if (value is null or < 0)
                {
                    warnings.Add($"Fraktbeloppet från {first.Supplier} saknas eller är ogiltigt.");
                    freight = null;
                    break;
                }
                freight += value * rate;
            }
            if (freightLines.Count > 0 && (invalidMaterial || group.Any(line => line.Kind == "unmatched")))
            {
                warnings.Add($"Frakten från {first.Supplier} kan inte fördelas förrän fakturans rader har kopplats.");
                freight = null;
            }
            var materialValue = material.Sum(line => line.Value);
            if (freight is > 0 && materialValue <= 0)
            {
                warnings.Add($"Frakten från {first.Supplier} saknar materialvärde att fördelas på.");
                freight = null;
            }
            foreach (var item in material)
            {
                var unitPrice = item.Value / item.Quantity;
                decimal? landed = freight is null ? null :
                    unitPrice + (freight.Value == 0 ? 0 : freight.Value * item.Value / materialValue / item.Quantity);
                result.Add(new(item.Line.ArticleId!.Value, first.SupplierKey, first.Supplier, first.InvoiceNumber,
                    first.Date!, item.Quantity, unitPrice, landed, first.DocumentId, first.Booked));
            }
        }
        return new(result, warnings.Order().ToList());
    }
}
