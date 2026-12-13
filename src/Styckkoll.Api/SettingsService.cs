using System.Globalization;

namespace Styckkoll.Api;

/// <summary>Inställningar för prisbevakning och tidpunkt för senaste synk.</summary>
public sealed record SettingsResponse(decimal AlertKrPerProduct, decimal AlertPctOfMargin, string? LastSync, bool IsDemo);
/// <summary>Nya larmgränser.</summary>
public sealed record SaveSettingsRequest(decimal AlertKrPerProduct, decimal AlertPctOfMargin);

public interface ISettingsService
{
    SettingsResponse Get();
    SettingsResponse Save(SaveSettingsRequest request);
}

public sealed class SettingsService(IWebHostEnvironment environment, IConfiguration configuration) : ISettingsService
{
    public SettingsResponse Get()
    {
        using var db = Database.Open(Database.PathFor(environment, configuration));
        using var command = db.CreateCommand();
        command.CommandText = "SELECT key,value FROM settings WHERE key IN ('alert_kr_per_product','alert_pct_of_margin','last_supplier_sync','data_origin');";
        using var reader = command.ExecuteReader();
        var values = new Dictionary<string, string>();
        while (reader.Read())
            values.Add(reader.GetString(0), reader.GetString(1));
        return new(values.TryGetValue("alert_kr_per_product", out var amount)
                ? decimal.Parse(amount, CultureInfo.InvariantCulture) : 10,
            values.TryGetValue("alert_pct_of_margin", out var percent)
                ? decimal.Parse(percent, CultureInfo.InvariantCulture) : 1,
            values.GetValueOrDefault("last_supplier_sync"), values.GetValueOrDefault("data_origin") == "demo");
    }

    public SettingsResponse Save(SaveSettingsRequest request)
    {
        if (request.AlertKrPerProduct < 0 || request.AlertPctOfMargin < 0)
            throw new RequestException(400, "Larmgränserna kan inte vara negativa.");
        using var db = Database.Open(Database.PathFor(environment, configuration));
        using var transaction = db.BeginTransaction();
        foreach (var (key, value) in new[]
                 {
                     ("alert_kr_per_product", request.AlertKrPerProduct),
                     ("alert_pct_of_margin", request.AlertPctOfMargin)
                 })
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value.ToString(CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
        return Get();
    }
}
