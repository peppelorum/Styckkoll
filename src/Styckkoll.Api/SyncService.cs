using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

public interface ISyncService
{
    Task<SyncResponse> Sync(CancellationToken cancellationToken);
}

/// <summary>Sammanfattning av en genomförd läsning från Accounted.</summary>
public sealed record SyncResponse(int SupplierInvoices, int InboxItems, int CustomerInvoices, DateTimeOffset SyncedAt);

public sealed class SyncService(IAccountedClient client, IWebHostEnvironment environment, IConfiguration configuration) : ISyncService
{
    public async Task<SyncResponse> Sync(CancellationToken cancellationToken)
    {
        var path = Database.PathFor(environment, configuration);
        DateTimeOffset? previous = null;
        using (var connection = Database.Open(path))
            if (Setting(connection, "data_origin") == "demo")
                throw new RequestException(409, "Demodata kan inte synkas med Accounted. Välj en separat databas.");
        var companyId = await client.GetCompanyId(cancellationToken);
        using (var connection = Database.Open(path))
        {
            var storedCompany = Setting(connection, "accounted_company_id");
            if (storedCompany is not null && storedCompany != companyId)
                throw new RequestException(409, "Databasen tillhör ett annat företag eller innehåller demodata. Välj en separat databas.");
            var value = Setting(connection, "last_supplier_sync");
            if (value is not null)
                previous = DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture).AddMinutes(-1);
        }

        var started = DateTimeOffset.UtcNow;
        var invoices = await client.GetSupplierInvoicesSince(previous, cancellationToken);
        var inbox = await client.GetInboxItems(cancellationToken);
        var customerInvoices = await client.GetCustomerInvoices(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        using var db = Database.Open(path);
        using var transaction = db.BeginTransaction();
        foreach (var invoice in invoices)
            SaveInvoice(db, transaction, invoice);
        foreach (var item in inbox)
            SaveInboxItem(db, transaction, item);
        SaveCustomerInvoices(db, transaction, customerInvoices);
        RebuildSales(db, transaction);
        SetSetting(db, transaction, "accounted_company_id", companyId);
        SetSetting(db, transaction, "last_supplier_sync", started.ToString("O", CultureInfo.InvariantCulture));
        transaction.Commit();
        return new(invoices.Count, inbox.Count, customerInvoices.Count, started);
    }

    private static void SaveInvoice(SqliteConnection db, SqliteTransaction tx, SupplierInvoiceResponse response)
    {
        var value = response.Invoice;
        var id = Required(value, "id");
        var supplierId = Required(value, "supplier_id");
        var documentId = SaveDocument(db, tx, "invoice", id, "id:" + supplierId, response.SupplierName,
            Text(value, "supplier_invoice_number"), Text(value, "invoice_date"), Text(value, "currency"),
            Number(value, "exchange_rate"), Boolean(value, "is_credit_note"), Text(value, "credited_invoice_id"),
            null, Text(value, "status") ?? "unknown", BookingStatus(value));
        if (!value.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new AccountedException("Leverantörsfakturan saknar en fullständig radlista.");
        SaveLines(db, tx, documentId, items, false);
    }

    private static void SaveInboxItem(SqliteConnection db, SqliteTransaction tx, JsonElement value)
    {
        var id = Required(value, "inbox_item_id");
        var supplier = Text(value, "vendor_name") ?? "Okänd leverantör";
        var supplierId = Text(value, "matched_supplier_id");
        var supplierKey = supplierId is null ? "name:" + supplier.ToUpperInvariant() : "id:" + supplierId;
        var extracted = Property(value, "extracted_data");
        var invoice = Property(extracted, "invoice");
        var kind = Text(extracted, "documentKind");
        if (Boolean(extracted, "sellerIsOwnCompany"))
        {
            using var delete = db.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM source_document WHERE source='inbox' AND source_id=$id;";
            Add(delete, "$id", id);
            delete.ExecuteNonQuery();
            return;
        }
        var documentId = SaveDocument(db, tx, "inbox", id, supplierKey, supplier,
            Text(invoice, "invoiceNumber"), Text(value, "invoice_date"), Text(value, "currency"),
            null, kind == "credit_note", null, Text(value, "created_supplier_invoice_id"),
            Text(value, "status") ?? "unknown", null);
        var items = Property(extracted, "lineItems");
        if (items.ValueKind == JsonValueKind.Array)
            SaveLines(db, tx, documentId, items, true);
        else
            DeleteLines(db, tx, documentId);
    }

    private static long SaveDocument(SqliteConnection db, SqliteTransaction tx, string source, string sourceId,
        string supplierKey, string supplierName, string? number, string? date, string? currency, string? rate,
        bool isCredit, string? creditedId, string? linkedId, string status, bool? booked)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO source_document
              (source, source_id, supplier_key, supplier_name, invoice_number, invoice_date, currency,
               exchange_rate, is_credit, credited_invoice_id, linked_invoice_id, status, booked)
            VALUES ($source,$id,$supplierKey,$supplierName,$number,$date,$currency,$rate,$credit,$credited,$linked,$status,$booked)
            ON CONFLICT(source, source_id) DO UPDATE SET
              supplier_key=excluded.supplier_key, supplier_name=excluded.supplier_name,
              invoice_number=excluded.invoice_number, invoice_date=excluded.invoice_date,
              currency=excluded.currency, exchange_rate=excluded.exchange_rate, is_credit=excluded.is_credit,
              credited_invoice_id=excluded.credited_invoice_id, linked_invoice_id=excluded.linked_invoice_id,
              status=excluded.status, booked=excluded.booked
            RETURNING id;
            """;
        Add(command, "$source", source); Add(command, "$id", sourceId); Add(command, "$supplierKey", supplierKey);
        Add(command, "$supplierName", supplierName); Add(command, "$number", number); Add(command, "$date", date);
        Add(command, "$currency", currency); Add(command, "$rate", rate); Add(command, "$credit", isCredit ? 1 : 0);
        Add(command, "$credited", creditedId); Add(command, "$linked", linkedId); Add(command, "$status", status);
        Add(command, "$booked", booked is null ? null : booked.Value ? 1 : 0);
        return (long)command.ExecuteScalar()!;
    }

    private static void SaveLines(SqliteConnection db, SqliteTransaction tx, long documentId, JsonElement lines, bool inbox)
    {
        DeleteLines(db, tx, documentId);
        var index = 0;
        foreach (var line in lines.EnumerateArray())
        {
            using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO source_line (document_id,line_index,description,quantity,unit,unit_price,line_total)
                VALUES ($id,$index,$description,$quantity,$unit,$price,$total);
                """;
            Add(command, "$id", documentId); Add(command, "$index", index++);
            Add(command, "$description", Required(line, "description"));
            Add(command, "$quantity", Number(line, "quantity")); Add(command, "$unit", Text(line, "unit"));
            Add(command, "$price", Number(line, inbox ? "unitPrice" : "unit_price"));
            Add(command, "$total", Number(line, inbox ? "lineTotal" : "line_total") ?? Number(line, "amount"));
            command.ExecuteNonQuery();
        }
    }

    private static void DeleteLines(SqliteConnection db, SqliteTransaction tx, long documentId)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "DELETE FROM source_line WHERE document_id = $id;";
        Add(command, "$id", documentId);
        command.ExecuteNonQuery();
    }

    private static void SaveCustomerInvoices(SqliteConnection db, SqliteTransaction tx, IReadOnlyList<JsonElement> invoices)
    {
        using (var delete = db.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM customer_invoice;";
            delete.ExecuteNonQuery();
        }
        foreach (var invoice in invoices)
        {
            using var insert = db.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO customer_invoice(id,raw_json) VALUES($id,$json);";
            Add(insert, "$id", Required(invoice, "id"));
            Add(insert, "$json", invoice.GetRawText());
            insert.ExecuteNonQuery();
        }
        SetSetting(db, tx, "customer_snapshot_complete", "1");
    }

    internal static void RebuildSales(SqliteConnection db, SqliteTransaction tx)
    {
        using (var state = db.CreateCommand())
        {
            state.Transaction = tx;
            state.CommandText = "SELECT value FROM settings WHERE key='customer_snapshot_complete';";
            if (state.ExecuteScalar() is null)
            {
                state.CommandText = "SELECT COUNT(*) FROM sale;";
                if ((long)state.ExecuteScalar()! != 0)
                    throw new RequestException(409, "Synka kundfakturor innan produktkopplingen ändras.");
                return;
            }
        }
        var invoices = new List<JsonElement>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "SELECT raw_json FROM customer_invoice;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                using var document = JsonDocument.Parse(reader.GetString(0));
                invoices.Add(document.RootElement.Clone());
            }
        }
        using (var delete = db.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM sale;";
            delete.ExecuteNonQuery();
        }
        foreach (var invoice in invoices)
        {
            var invoiceId = Required(invoice, "id");
            if (Text(invoice, "document_type") != "invoice")
                continue;
            var items = Property(invoice, "items");
            if (items.ValueKind != JsonValueKind.Array)
                throw new AccountedException("En kundfaktura saknar en fullständig radlista.");
            var index = 0;
            var paid = Text(invoice, "status") == "paid";
            var paidAt = Text(invoice, "paid_at");
            var paidDate = DateTimeOffset.TryParse(paidAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var paidTime)
                ? DateOnly.FromDateTime(paidTime.DateTime).ToString("yyyy-MM-dd") : null;
            var currency = Text(invoice, "currency");
            var rateText = Number(invoice, "exchange_rate");
            decimal? rate = currency == "SEK" ? 1 : rateText is null ? null : decimal.Parse(rateText, CultureInfo.InvariantCulture);
            foreach (var item in items.EnumerateArray())
            {
                var lineId = invoiceId + ":" + index++;
                var articleId = Text(item, "article_id");
                var quantity = Number(item, "quantity");
                var date = Text(invoice, "invoice_date");
                if (articleId is null || quantity is null || date is null)
                    continue;
                var priceText = Number(item, "unit_price");
                decimal? price = priceText is not null && rate is > 0
                    ? decimal.Parse(priceText, CultureInfo.InvariantCulture) * rate.Value : null;
                using var insert = db.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO sale (id, invoice_id, product_id, quantity, unit_price_sek, sale_date, paid, paid_date)
                    SELECT $line,$invoice,id,$quantity,$price,$date,$paid,$paidDate FROM product WHERE accounted_article_id=$article;
                    """;
                Add(insert, "$line", lineId); Add(insert, "$invoice", invoiceId); Add(insert, "$quantity", quantity);
                Add(insert, "$price", price?.ToString(CultureInfo.InvariantCulture));
                Add(insert, "$date", date); Add(insert, "$paid", paid ? 1 : 0); Add(insert, "$paidDate", paidDate);
                Add(insert, "$article", articleId);
                insert.ExecuteNonQuery();
            }
        }
    }

    private static string? Setting(SqliteConnection db, string key)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key=$key;";
        Add(command, "$key", key);
        return command.ExecuteScalar() as string;
    }

    private static void SetSetting(SqliteConnection db, SqliteTransaction tx, string key, string value)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "INSERT INTO settings (key,value) VALUES ($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        Add(command, "$key", key); Add(command, "$value", value);
        command.ExecuteNonQuery();
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) ? item : default;

    private static string? Text(JsonElement value, string name)
    {
        var item = Property(value, name);
        return item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    }

    private static string Required(JsonElement value, string name) =>
        !string.IsNullOrWhiteSpace(Text(value, name)) ? Text(value, name)! :
        throw new AccountedException($"Obligatoriskt fält saknas i Accounteds svar: {name}.");

    private static bool Boolean(JsonElement value, string name) =>
        Property(value, name).ValueKind == JsonValueKind.True;

    private static bool? BookingStatus(JsonElement value)
    {
        var entry = Property(value, "registration_journal_entry_id");
        return entry.ValueKind switch
        {
            JsonValueKind.String => !string.IsNullOrWhiteSpace(entry.GetString()),
            JsonValueKind.Null => false,
            _ => null
        };
    }

    private static string? Number(JsonElement value, string name)
    {
        var item = Property(value, name);
        if (item.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return null;
        var raw = item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText();
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw new AccountedException($"Ogiltigt tal i Accounteds svar: {name}.");
        return number.ToString(CultureInfo.InvariantCulture);
    }
}
