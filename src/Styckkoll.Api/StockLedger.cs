namespace Styckkoll.Api;

public enum StockMovementKind { Purchase, Consumption, Count }
public sealed record StockMovement(DateOnly Date, StockMovementKind Kind, decimal Quantity,
    decimal? UnitCost = null, bool Estimated = false, string? Reference = null);
public sealed record StockCountDifference(DateOnly Date, decimal Quantity, decimal? Value, bool Estimated);
public sealed record ConsumptionValuation(string Reference, decimal? Cost, bool Estimated);
public sealed record StockLedgerResult(decimal Quantity, decimal? Value, decimal? ConsumedCost,
    bool Estimated, IReadOnlyList<StockCountDifference> Differences, IReadOnlyList<ConsumptionValuation> Valuations);

public static class StockLedger
{
    public static StockLedgerResult Calculate(IEnumerable<StockMovement> movements)
    {
        var lots = new LinkedList<(decimal Quantity, decimal? UnitCost, bool Estimated)>();
        var differences = new List<StockCountDifference>();
        var valuations = new List<ConsumptionValuation>();
        decimal? latestPrice = null;
        decimal? consumedCost = 0;
        var estimated = false;
        foreach (var movement in movements.OrderBy(m => m.Date).ThenBy(m => m.Kind))
        {
            if (movement.Quantity < 0 || (movement.Kind != StockMovementKind.Count && movement.Quantity == 0) ||
                movement.UnitCost < 0)
                throw new ArgumentException("Ogiltig lagerhändelse.", nameof(movements));
            if (movement.Kind == StockMovementKind.Purchase)
            {
                lots.AddLast((movement.Quantity, movement.UnitCost, movement.Estimated));
                latestPrice = movement.UnitCost;
                estimated |= movement.Estimated || movement.UnitCost is null;
            }
            else if (movement.Kind == StockMovementKind.Consumption)
            {
                var (cost, usedEstimate) = Remove(lots, movement.Quantity, latestPrice);
                consumedCost += cost;
                estimated |= usedEstimate;
                if (movement.Reference is not null)
                    valuations.Add(new(movement.Reference, cost, usedEstimate));
            }
            else
            {
                var oldQuantity = lots.Sum(l => l.Quantity);
                var difference = oldQuantity - movement.Quantity;
                decimal? value;
                bool adjustmentEstimated;
                if (difference > 0)
                    (value, adjustmentEstimated) = Remove(lots, difference, latestPrice);
                else if (difference < 0)
                {
                    value = difference * latestPrice;
                    adjustmentEstimated = true;
                    lots.AddLast((-difference, latestPrice, true));
                }
                else
                {
                    value = 0;
                    adjustmentEstimated = false;
                }
                differences.Add(new(movement.Date, difference, value, adjustmentEstimated));
                estimated |= adjustmentEstimated;
            }
        }
        decimal? remainingValue = lots.All(l => l.UnitCost is not null)
            ? lots.Sum(l => l.Quantity * l.UnitCost!.Value) : null;
        return new(lots.Sum(l => l.Quantity), remainingValue, consumedCost, estimated, differences, valuations);
    }

    private static (decimal? Cost, bool Estimated) Remove(
        LinkedList<(decimal Quantity, decimal? UnitCost, bool Estimated)> lots, decimal quantity, decimal? latestPrice)
    {
        decimal? cost = 0;
        var estimated = false;
        while (quantity > 0 && lots.First is { } node)
        {
            var lot = node.Value;
            var used = Math.Min(quantity, lot.Quantity);
            cost += used * lot.UnitCost;
            estimated |= lot.Estimated || lot.UnitCost is null;
            quantity -= used;
            if (used == lot.Quantity)
                lots.RemoveFirst();
            else
                node.Value = (lot.Quantity - used, lot.UnitCost, lot.Estimated);
        }
        if (quantity > 0)
        {
            cost += quantity * latestPrice;
            estimated = true;
        }
        return (cost, estimated);
    }
}
