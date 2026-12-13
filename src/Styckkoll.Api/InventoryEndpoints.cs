using Microsoft.AspNetCore.Http.HttpResults;

namespace Styckkoll.Api;

public static class InventoryEndpoints
{
    public static void MapInventoryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/builds", (IInventoryService service, CancellationToken _) => TypedResults.Ok(service.Builds()))
            .WithName("ListBuilds").WithSummary("Lista registrerade byggen");
        app.MapGet("/api/builds/{id:long}", Results<Ok<BuildResponse>, NotFound> (
            long id, IInventoryService service, CancellationToken _) =>
        {
            var build = service.Builds().FirstOrDefault(b => b.Id == id);
            return build is null ? TypedResults.NotFound() : TypedResults.Ok(build);
        }).WithName("GetBuild").WithSummary("Hämta ett registrerat bygge");
        app.MapPost("/api/builds", (CreateBuildRequest request, IInventoryService service, CancellationToken _) =>
        {
            var build = service.CreateBuild(request);
            return TypedResults.Created($"/api/builds/{build.Id}", build);
        }).WithName("CreateBuild").WithSummary("Registrera ett bygge");
        app.MapPut("/api/stock-counts", (SaveStockCountRequest request, IInventoryService service, CancellationToken _) =>
        {
            service.SaveStockCount(request);
            return TypedResults.Ok(request);
        }).WithName("SaveStockCount").WithSummary("Registrera ett inventerat saldo");
        app.MapGet("/api/stock", (IInventoryService service, CancellationToken _) => TypedResults.Ok(service.Stock()))
            .WithName("GetStock").WithSummary("Beräkna FIFU-lager och inventeringsdifferenser");
    }
}
