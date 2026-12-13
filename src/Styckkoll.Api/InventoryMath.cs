namespace Styckkoll.Api;

public sealed record PurchaseLot(DateOnly Date, decimal Quantity, decimal UnitCost, string Source);
public sealed record ConsumptionEvent(DateOnly Date, decimal Quantity, string Source);
public sealed record BuildOrSale(DateOnly Date, decimal Quantity, bool IsBuild);
public sealed record FifoResult(decimal? Cost, decimal RemainingQuantity, decimal RemainingValue, bool Estimated);

public static class InventoryMath
{
    public static decimal ToSek(decimal amount, decimal exchangeRate)
    {
        if (exchangeRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(exchangeRate));
        return amount * exchangeRate;
    }

    public static IReadOnlyList<decimal> AllocateFreight(IReadOnlyList<decimal> values, decimal freight)
    {
        if (values.Any(value => value < 0))
            throw new ArgumentOutOfRangeException(nameof(values));
        var total = values.Sum();
        if (total <= 0)
            throw new ArgumentException("Frakt kan inte fördelas utan materialvärde.", nameof(values));
        return values.Select(value => freight * value / total).ToList();
    }

    public static decimal PriceImpact(decimal oldPrice, decimal newPrice, decimal quantity, decimal wastePercent) =>
        (newPrice - oldPrice) * quantity * (1 + wastePercent / 100);

    public static IReadOnlyList<ConsumptionEvent> Consumption(
        IEnumerable<BuildOrSale> events, string consumeOn)
    {
        if (consumeOn is not ("build" or "paid_order" or "both"))
            throw new ArgumentException("Okänt förbrukningssätt.", nameof(consumeOn));

        decimal built = 0, sold = 0, chargedSales = 0;
        var result = new List<ConsumptionEvent>();
        foreach (var entry in events.OrderBy(entry => entry.Date).ThenByDescending(entry => entry.IsBuild))
        {
            if (entry.Quantity <= 0)
                throw new ArgumentOutOfRangeException(nameof(events));
            if (entry.IsBuild)
            {
                built += entry.Quantity;
                if (consumeOn is "build" or "both")
                    result.Add(new(entry.Date, entry.Quantity, "build"));
            }
            else
            {
                sold += entry.Quantity;
                var quantity = consumeOn switch
                {
                    "paid_order" => entry.Quantity,
                    "both" => Math.Max(0, sold - built - chargedSales),
                    _ => 0
                };
                chargedSales += quantity;
                if (quantity > 0)
                    result.Add(new(entry.Date, quantity, "sale"));
            }
        }
        return result;
    }

    public static FifoResult Fifo(IEnumerable<PurchaseLot> purchases, IEnumerable<ConsumptionEvent> consumption)
    {
        var lots = purchases.OrderBy(lot => lot.Date).ToList();
        var events = consumption.OrderBy(entry => entry.Date).ToList();
        if (lots.Any(lot => lot.Quantity <= 0 || lot.UnitCost < 0) || events.Any(entry => entry.Quantity <= 0))
            throw new ArgumentException("Antal och pris måste vara giltiga.");

        var queue = new LinkedList<(decimal Quantity, decimal Price)>();
        var index = 0;
        decimal? latestPrice = null;
        decimal cost = 0;
        var unknown = false;
        var estimated = false;
        foreach (var entry in events)
        {
            while (index < lots.Count && lots[index].Date <= entry.Date)
            {
                var lot = lots[index++];
                queue.AddLast((lot.Quantity, lot.UnitCost));
                latestPrice = lot.UnitCost;
            }
            var needed = entry.Quantity;
            while (needed > 0 && queue.Count > 0)
            {
                var lot = queue.First!.Value;
                var used = Math.Min(needed, lot.Quantity);
                cost += used * lot.Price;
                needed -= used;
                if (used == lot.Quantity)
                    queue.RemoveFirst();
                else
                    queue.First.Value = (lot.Quantity - used, lot.Price);
            }
            if (needed > 0)
            {
                estimated = true;
                if (latestPrice is null)
                    unknown = true;
                else
                    cost += needed * latestPrice.Value;
            }
        }
        while (index < lots.Count)
        {
            var lot = lots[index++];
            queue.AddLast((lot.Quantity, lot.UnitCost));
        }
        return new(unknown ? null : cost, queue.Sum(lot => lot.Quantity),
            queue.Sum(lot => lot.Quantity * lot.Price), estimated);
    }
}
