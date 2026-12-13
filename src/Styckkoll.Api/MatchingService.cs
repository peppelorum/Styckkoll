using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

/// <summary>En avläst rad och dess aktuella koppling till en materialartikel.</summary>
public sealed record SourceLineResponse(long DocumentId, int Index, string Source, string SupplierKey, string Supplier,
    string? InvoiceNumber, string? Date, string? Currency, decimal? ExchangeRate, bool IsCredit, string Status,
    bool? Booked, string Description, decimal? Quantity, string? Unit, decimal? UnitPrice, decimal? LineTotal,
    string Kind, long? ArticleId, decimal? Factor);
/// <summary>En grupp rader som behöver kopplas.</summary>
public sealed record UnmatchedResponse(string SupplierKey, string Supplier, string Description, int Count);
/// <summary>En leverantörsspecifik koppling eller markering som ej material.</summary>
public sealed record SaveAliasRequest(string SupplierKey, string Pattern, long? ArticleId, decimal Factor);

public interface IMatchingService
{
    IReadOnlyList<SourceLineResponse> Lines();
    IReadOnlyList<UnmatchedResponse> Unmatched();
    void SaveAlias(SaveAliasRequest request);
}

public sealed class MatchingService(IWebHostEnvironment environment, IConfiguration configuration) : IMatchingService
{
    private SqliteConnection Open() => Database.Open(Database.PathFor(environment, configuration));

    public IReadOnlyList<SourceLineResponse> Lines()
    {
        using var db = Open();
        var aliases = new List<(string Supplier, string Pattern, long? Article, decimal Factor)>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT supplier_key,pattern,article_id,factor FROM article_alias ORDER BY length(pattern) DESC,id;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                aliases.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture)));
        }
        var result = new List<SourceLineResponse>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = """
                SELECT d.id,l.line_index,d.source,d.supplier_key,d.supplier_name,d.invoice_number,d.invoice_date,
                       d.currency,d.exchange_rate,d.is_credit,l.description,l.quantity,l.unit,l.unit_price,l.line_total,d.status,d.booked
                FROM source_document d JOIN source_line l ON l.document_id=d.id
                WHERE d.linked_invoice_id IS NULL OR NOT EXISTS
                  (SELECT 1 FROM source_document i WHERE i.source='invoice' AND i.source_id=d.linked_invoice_id)
                ORDER BY d.invoice_date DESC,d.id,l.line_index;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var supplierKey = reader.GetString(3);
                var description = reader.GetString(10);
                var match = aliases.FirstOrDefault(alias => alias.Supplier == supplierKey &&
                    description.Contains(alias.Pattern, StringComparison.OrdinalIgnoreCase));
                var matched = match.Pattern is not null;
                var kind = matched ? match.Article is null ? "ignored" : "material" :
                    IsFreight(description) ? "freight" : "unmatched";
                result.Add(new(reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2), supplierKey,
                    reader.GetString(4), Optional(reader, 5), Optional(reader, 6), Optional(reader, 7),
                    Number(reader, 8), reader.GetInt64(9) != 0, reader.GetString(15),
                    reader.IsDBNull(16) ? null : reader.GetInt64(16) != 0, description, Number(reader, 11),
                    Optional(reader, 12), Number(reader, 13), Number(reader, 14), kind,
                    matched ? match.Article : null, matched ? match.Factor : null));
            }
        }
        return result;
    }

    public IReadOnlyList<UnmatchedResponse> Unmatched() => Lines()
        .Where(line => line.Kind == "unmatched")
        .GroupBy(line => (line.SupplierKey, Description: line.Description.ToUpperInvariant()))
        .Select(group => new UnmatchedResponse(group.Key.SupplierKey, group.First().Supplier,
            group.First().Description, group.Count()))
        .OrderBy(item => item.Supplier).ThenBy(item => item.Description).ToList();

    public void SaveAlias(SaveAliasRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SupplierKey) || string.IsNullOrWhiteSpace(request.Pattern) || request.Factor <= 0)
            throw new RequestException(400, "Ange leverantör, radtext och en positiv omräkningsfaktor.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT COUNT(*) FROM source_document WHERE supplier_key=$supplier;";
        command.Parameters.AddWithValue("$supplier", request.SupplierKey);
        if ((long)command.ExecuteScalar()! == 0)
            throw new RequestException(400, "Leverantören finns inte bland underlagen.");
        command.Parameters.Clear();
        command.CommandText = "SELECT id,pattern FROM article_alias WHERE supplier_key=$supplier;";
        command.Parameters.AddWithValue("$supplier", request.SupplierKey);
        long? existing = null;
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                if (string.Equals(reader.GetString(1), request.Pattern.Trim(), StringComparison.OrdinalIgnoreCase))
                    existing = reader.GetInt64(0);
        command.Parameters.Clear();
        command.CommandText = existing is null
            ? "INSERT INTO article_alias (supplier_key,pattern,article_id,factor) VALUES ($supplier,$pattern,$article,$factor);"
            : "UPDATE article_alias SET supplier_key=$supplier,pattern=$pattern,article_id=$article,factor=$factor WHERE id=$id;";
        command.Parameters.AddWithValue("$supplier", request.SupplierKey);
        command.Parameters.AddWithValue("$pattern", request.Pattern.Trim());
        command.Parameters.AddWithValue("$article", (object?)request.ArticleId ?? DBNull.Value);
        command.Parameters.AddWithValue("$factor", request.Factor.ToString(CultureInfo.InvariantCulture));
        if (existing is not null)
            command.Parameters.AddWithValue("$id", existing.Value);
        try { command.ExecuteNonQuery(); }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        { throw new RequestException(400, "Artikeln finns inte eller kopplingen är ogiltig."); }
        tx.Commit();
    }

    private static bool IsFreight(string description) =>
        new[] { "frakt", "leverans", "expeditionsavgift" }
            .Any(word => description.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static string? Optional(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static decimal? Number(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : decimal.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);
}
