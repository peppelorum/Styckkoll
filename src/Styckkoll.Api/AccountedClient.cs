using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Styckkoll.Api;

public interface IAccountedClient
{
    Task<IReadOnlyList<CompanyResponse>> GetCompanies(CancellationToken cancellationToken);
    Task<string> GetCompanyId(CancellationToken cancellationToken);
    Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoices(CancellationToken cancellationToken);
    Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoicesSince(DateTimeOffset? updatedSince, CancellationToken cancellationToken);
    Task<IReadOnlyList<JsonElement>> GetInboxItems(CancellationToken cancellationToken);
    Task<IReadOnlyList<JsonElement>> GetCustomerInvoices(CancellationToken cancellationToken);
    Task<IReadOnlyList<JsonElement>> GetArticles(CancellationToken cancellationToken);
}

public sealed class AccountedClient(HttpClient http, IConfiguration configuration) : IAccountedClient
{
    public async Task<IReadOnlyList<CompanyResponse>> GetCompanies(CancellationToken cancellationToken)
    {
        var companies = await GetPages("api/v1/companies?limit=100", cancellationToken);
        return companies.Select(company => new CompanyResponse(
            RequiredString(company, "id"), RequiredString(company, "name"))).ToList();
    }

    public Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoices(CancellationToken cancellationToken) =>
        GetSupplierInvoicesSince(null, cancellationToken);

    public async Task<IReadOnlyList<SupplierInvoiceResponse>> GetSupplierInvoicesSince(
        DateTimeOffset? updatedSince, CancellationToken cancellationToken)
    {
        var companyPath = await GetCompanyPath(cancellationToken);
        var from = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-1).ToString("yyyy-MM-dd");
        var filter = updatedSince is null
            ? $"date_from={from}"
            : $"updated_since={Uri.EscapeDataString(updatedSince.Value.ToString("O"))}";
        var invoices = await GetPages($"api/v1/companies/{companyPath}/supplier-invoices?limit=100&{filter}", cancellationToken);
        var result = new List<SupplierInvoiceResponse>();
        foreach (var invoice in invoices)
        {
            var id = Uri.EscapeDataString(RequiredString(invoice, "id"));
            var detail = await Get(
                $"api/v1/companies/{companyPath}/supplier-invoices/{id}?expand=items", cancellationToken);
            if (!detail.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new AccountedException("Accounted returnerade en faktura utan fakturarader.");
            if (detail.TryGetProperty("meta", out var meta) &&
                meta.ValueKind == JsonValueKind.Object &&
                meta.TryGetProperty("partial_expansions", out var partial) &&
                partial.ValueKind == JsonValueKind.Array && partial.GetArrayLength() > 0)
                throw new AccountedException("Accounted kunde inte returnera alla fakturarader.");

            result.Add(new SupplierInvoiceResponse(RequiredString(invoice, "supplier_name"), data.Clone()));
        }
        return result;
    }

    public async Task<IReadOnlyList<JsonElement>> GetInboxItems(CancellationToken cancellationToken)
    {
        var companyPath = await GetCompanyPath(cancellationToken);
        var items = new List<JsonElement>();
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var path = $"api/v1/companies/{companyPath}/inbox-items?limit=100";
            if (cursor is not null)
                path += $"&cursor={Uri.EscapeDataString(cursor)}";
            var page = await Get(path, cancellationToken);
            if (!page.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("inbox_items", out var rows) || rows.ValueKind != JsonValueKind.Array)
                throw new AccountedException("Accounted returnerade ett oväntat svar från inkorgen.");
            foreach (var row in rows.EnumerateArray())
            {
                var id = Uri.EscapeDataString(RequiredString(row, "inbox_item_id"));
                var detail = await Get($"api/v1/companies/{companyPath}/inbox-items/{id}", cancellationToken);
                if (!detail.TryGetProperty("data", out var item) || item.ValueKind != JsonValueKind.Object)
                    throw new AccountedException("Accounted returnerade ett ogiltigt underlag.");
                items.Add(item.Clone());
            }
            if (data.TryGetProperty("next_cursor", out var next) &&
                next.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new AccountedException("Accounted returnerade en ogiltig sidmarkör för inkorgen.");
            cursor = next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (cursor is not null && !seen.Add(cursor))
                throw new AccountedException("Accounted returnerade samma sidmarkör för inkorgen flera gånger.");
        } while (cursor is not null);
        return items;
    }

    public async Task<IReadOnlyList<JsonElement>> GetCustomerInvoices(CancellationToken cancellationToken)
    {
        var companyPath = await GetCompanyPath(cancellationToken);
        return await GetPages($"api/v1/companies/{companyPath}/invoices?limit=100&expand=items", cancellationToken);
    }

    public async Task<IReadOnlyList<JsonElement>> GetArticles(CancellationToken cancellationToken)
    {
        var companyPath = await GetCompanyPath(cancellationToken);
        var response = await Get($"api/v1/companies/{companyPath}/articles", cancellationToken);
        if (!response.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("articles", out var articles) || articles.ValueKind != JsonValueKind.Array)
            throw new AccountedException("Accounted returnerade ett oväntat artikelregister.");
        return articles.EnumerateArray().Select(article => article.Clone()).ToList();
    }

    public async Task<string> GetCompanyId(CancellationToken cancellationToken)
    {
        var companyId = configuration["ACCOUNTED_COMPANY_ID"];
        if (string.IsNullOrWhiteSpace(companyId))
        {
            var companies = await GetCompanies(cancellationToken);
            if (companies.Count != 1)
                throw new AccountedException("Ange ACCOUNTED_COMPANY_ID när nyckeln har tillgång till noll eller flera företag.");
            companyId = companies[0].Id;
        }
        return companyId;
    }

    private async Task<string> GetCompanyPath(CancellationToken cancellationToken) =>
        Uri.EscapeDataString(await GetCompanyId(cancellationToken));

    private async Task<List<JsonElement>> GetPages(string path, CancellationToken cancellationToken)
    {
        var result = new List<JsonElement>();
        var seenCursors = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await Get(cursor is null ? path : $"{path}&cursor={Uri.EscapeDataString(cursor)}", cancellationToken);
            if (!page.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array ||
                !page.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
                throw new AccountedException("Accounted returnerade ett oväntat sidsvar.");
            if (meta.TryGetProperty("partial_expansions", out var partial) &&
                partial.ValueKind == JsonValueKind.Array && partial.GetArrayLength() > 0)
                throw new AccountedException("Accounted kunde inte returnera alla begärda uppgifter.");
            result.AddRange(data.EnumerateArray().Select(item => item.Clone()));
            if (meta.TryGetProperty("next_cursor", out var next) &&
                next.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new AccountedException("Accounted returnerade en ogiltig sidmarkör.");
            cursor = next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (cursor is not null && !seenCursors.Add(cursor))
                throw new AccountedException("Accounted returnerade samma sidmarkör flera gånger.");
        } while (cursor is not null);
        return result;
    }

    private async Task<JsonElement> Get(string path, CancellationToken cancellationToken)
    {
        var key = configuration["ACCOUNTED_API_KEY"];
        if (string.IsNullOrWhiteSpace(key))
            throw new AccountedException("Ange ACCOUNTED_API_KEY som miljövariabel.");

        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            using var response = await http.SendAsync(request, cancellationToken);
            if ((response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new AccountedException($"Accounted svarade med HTTP {(int)response.StatusCode}.");
            try
            {
                using var document = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new AccountedException("Accounted returnerade ett oväntat svar.");
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new AccountedException("Accounted returnerade ogiltig JSON.");
            }
        }
    }

    private static string RequiredString(JsonElement value, string property)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(property, out var item) ||
            item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            throw new AccountedException($"Ett obligatoriskt fält saknas i Accounteds svar: {property}.");
        return item.GetString()!;
    }
}

public sealed class AccountedException(string message) : Exception(message);
