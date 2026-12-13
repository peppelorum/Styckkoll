using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Styckkoll.Api;

public static class AccountedEndpoints
{
    public static void MapAccountedEndpoints(this WebApplication app)
    {
        app.MapPost("/api/sync", async Task<Ok<SyncResponse>> (
            ISyncService service, CancellationToken cancellationToken) =>
            TypedResults.Ok(await service.Sync(cancellationToken)))
            .WithName("SyncAccounted")
            .WithSummary("Läs fakturor och inkorgens underlag från Accounted")
            .ProducesProblem(StatusCodes.Status502BadGateway);

        app.MapGet("/api/companies", async Task<Ok<IReadOnlyList<CompanyResponse>>> (
            IAccountedClient client, CancellationToken cancellationToken) =>
            TypedResults.Ok(await client.GetCompanies(cancellationToken)))
            .WithName("GetCompanies")
            .WithSummary("Lista företag som API-nyckeln har tillgång till")
            .ProducesProblem(StatusCodes.Status502BadGateway);

        app.MapGet("/api/supplier-invoices", async Task<Ok<IReadOnlyList<SupplierInvoiceResponse>>> (
            IAccountedClient client, CancellationToken cancellationToken) =>
            TypedResults.Ok(await client.GetSupplierInvoices(cancellationToken)))
            .WithName("GetSupplierInvoices")
            .WithSummary("Läs leverantörsfakturor med rader för de senaste tolv månaderna")
            .WithDescription("Förhandsvisning direkt från Accounted; uppgifterna sparas inte lokalt.")
            .ProducesProblem(StatusCodes.Status502BadGateway);

        app.MapGet("/api/accounted-articles", async Task<Ok<IReadOnlyList<JsonElement>>> (
            IAccountedClient client, CancellationToken cancellationToken) =>
            TypedResults.Ok(await client.GetArticles(cancellationToken)))
            .WithName("GetAccountedArticles")
            .WithSummary("Lista säljartiklar från Accounted")
            .ProducesProblem(StatusCodes.Status502BadGateway);
    }
}

/// <summary>Ett företag som den konfigurerade API-nyckeln har åtkomst till.</summary>
public sealed record CompanyResponse(string Id, string Name);

/// <summary>Leverantörsfakturans uppgifter och expanderade rader från Accounted.</summary>
public sealed record SupplierInvoiceResponse(string SupplierName, JsonElement Invoice);
