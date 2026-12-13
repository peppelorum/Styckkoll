namespace Styckkoll.Api;

public static class MatchingEndpoints
{
    public static void MapMatchingEndpoints(this WebApplication app)
    {
        app.MapGet("/api/lines", (IMatchingService service, CancellationToken _) => TypedResults.Ok(service.Lines()))
            .WithName("ListSourceLines").WithSummary("Lista rader och deras materialkoppling");
        app.MapGet("/api/unmatched", (IMatchingService service, CancellationToken _) => TypedResults.Ok(service.Unmatched()))
            .WithName("ListUnmatched").WithSummary("Lista radtexter som behöver kopplas");
        app.MapGet("/api/purchases", (IMatchingService service, CancellationToken _) =>
            TypedResults.Ok(PurchaseCalculator.Calculate(service.Lines())))
            .WithName("ListPurchases").WithSummary("Beräkna matchade inköp och rapportera osäkra underlag");
        app.MapPut("/api/aliases", (SaveAliasRequest request, IMatchingService service, CancellationToken _) =>
        {
            service.SaveAlias(request);
            return TypedResults.Ok();
        }).WithName("SaveAlias").WithSummary("Koppla en leverantörs radtext till material eller ignorera den");
    }
}
