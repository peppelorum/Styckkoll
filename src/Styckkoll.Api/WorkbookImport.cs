using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

public static class WorkbookImport
{
    public static int Import(string workbookPath, string databasePath)
    {
        using var archive = ZipFile.OpenRead(workbookPath);
        var workbook = ReadSheets(archive);
        if (!workbook.TryGetValue("Kalkyl", out var calculation) ||
            !workbook.TryGetValue("Material", out var material))
            throw new InvalidDataException("Kalkylbladet måste innehålla flikarna Kalkyl och Material.");

        var heading = Required(material, "A1");
        var productName = heading.Split(',').Last().Trim();
        if (string.IsNullOrWhiteSpace(productName) || productName == heading)
            throw new InvalidDataException("Produktnamnet saknas i materialflikens rubrik.");
        var vat = Number(calculation, "B5");
        var price = Number(calculation, "B6") / (1 + vat);
        var euroRate = Number(calculation, "B10");
        if (vat < 0 || price < 0 || euroRate <= 0)
            throw new InvalidDataException("Kalkylens pris, moms eller valutakurs är ogiltig.");

        using var db = Database.Open(databasePath);
        using var tx = db.BeginTransaction();
        using (var exists = db.CreateCommand())
        {
            exists.Transaction = tx;
            exists.CommandText = "SELECT COUNT(*) FROM product WHERE name=$name;";
            exists.Parameters.AddWithValue("$name", productName);
            if ((long)exists.ExecuteScalar()! != 0)
                throw new InvalidOperationException("Produkten finns redan. Importen har inte ändrat något.");
        }

        var productId = InsertProduct(db, tx, productName, null, price);
        var recipes = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["Grundbox"] = InsertRecipe(db, tx, productId, Path.GetFileName(workbookPath))
        };
        for (var row = 32; row <= 34; row++)
        {
            var category = Required(calculation, $"B{row}");
            var optionName = Required(calculation, $"A{row}");
            var optionPrice = Number(calculation, $"C{row}") / (1 + vat);
            var optionId = InsertProduct(db, tx, productName + " – " + optionName, productId, optionPrice);
            recipes.Add(category, InsertRecipe(db, tx, optionId, Path.GetFileName(workbookPath)));
        }

        var count = 0;
        for (var row = 5; row <= 10000; row++)
        {
            if (!material.TryGetValue($"B{row}", out var category) || !recipes.TryGetValue(category, out var recipe))
                continue;
            var name = Required(material, $"A{row}");
            var unit = Required(material, $"E{row}");
            var quantity = Number(material, $"F{row}");
            var waste = Number(material, $"G{row}") * 100;
            var status = Required(material, $"M{row}");
            var included = status switch
            {
                "Vald" or "Tillfällig" or "Uppskattning" => 1,
                "Borttagen" or "Bortvald" => 0,
                _ => throw new InvalidDataException($"Okänd materialstatus på rad {row}.")
            };
            if (quantity <= 0 || waste < 0)
                throw new InvalidDataException($"Ogiltig åtgång eller spill på rad {row}.");
            var article = InsertArticle(db, tx, name, unit);
            Execute(db, tx, """
                INSERT INTO recipe_line (recipe_id,article_id,quantity,waste_pct,source_status,included,note)
                VALUES ($recipe,$article,$quantity,$waste,$status,$included,$note);
                """, ("$recipe", recipe), ("$article", article), ("$quantity", Format(quantity)),
                ("$waste", Format(waste)), ("$status", status), ("$included", included),
                ("$note", Optional(material, $"O{row}")));

            var packageQuantity = Number(material, $"D{row}");
            var currency = Required(material, $"J{row}");
            decimal? packagePrice = OptionalNumber(material, $"I{row}");
            if (packagePrice is null && OptionalNumber(material, $"H{row}") is { } inclusive)
                packagePrice = inclusive / (1 + vat);
            if (packageQuantity <= 0 || packagePrice < 0)
                throw new InvalidDataException($"Ogiltigt förpackningspris på rad {row}.");
            Execute(db, tx, """
                INSERT INTO article_offer
                  (article_id,supplier_name,package_quantity,package_price_ex_vat,currency,estimated,source,note,exchange_rate)
                VALUES ($article,$supplier,$quantity,$price,$currency,1,$source,$note,$rate);
                """, ("$article", article), ("$supplier", Optional(material, $"C{row}")),
                ("$quantity", Format(packageQuantity)), ("$price", packagePrice is null ? null : Format(packagePrice.Value)),
                ("$currency", currency), ("$source", Optional(material, $"N{row}") ?? Path.GetFileName(workbookPath)),
                ("$note", Optional(material, $"O{row}")),
                ("$rate", currency == "EUR" ? Format(euroRate) : currency == "SEK" ? "1" : null));
            count++;
        }
        if (count == 0)
            throw new InvalidDataException("Inga materialrader hittades i kalkylbladet.");
        tx.Commit();
        return count;
    }

    private static long InsertProduct(SqliteConnection db, SqliteTransaction tx, string name, long? parent, decimal price) =>
        Scalar(db, tx, "INSERT INTO product (name,parent_product_id,list_price_sek) VALUES ($name,$parent,$price) RETURNING id;",
            ("$name", name), ("$parent", parent), ("$price", Format(price)));

    private static long InsertRecipe(SqliteConnection db, SqliteTransaction tx, long product, string source) =>
        Scalar(db, tx, "INSERT INTO recipe (product_id,version,source) VALUES ($product,1,$source) RETURNING id;",
            ("$product", product), ("$source", source));

    private static long InsertArticle(SqliteConnection db, SqliteTransaction tx, string name, string unit)
    {
        Execute(db, tx, "INSERT INTO article (name,unit) VALUES ($name,$unit) ON CONFLICT(name) DO NOTHING;",
            ("$name", name), ("$unit", unit));
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT id,unit FROM article WHERE name=$name;";
        command.Parameters.AddWithValue("$name", name);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetString(1) != unit)
            throw new InvalidDataException("En befintlig artikel har en annan enhet än kalkylbladet.");
        return reader.GetInt64(0);
    }

    private static long Scalar(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(db, tx, sql, values);
        return (long)command.ExecuteScalar()!;
    }

    private static void Execute(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(db, tx, sql, values);
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql, (string Name, object? Value)[] values)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    private static string? Optional(Dictionary<string, string> sheet, string cell) =>
        sheet.TryGetValue(cell, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
    private static string Required(Dictionary<string, string> sheet, string cell) =>
        Optional(sheet, cell) ?? throw new InvalidDataException($"Kalkylbladet saknar cell {cell}.");
    private static decimal Number(Dictionary<string, string> sheet, string cell) =>
        OptionalNumber(sheet, cell) ?? throw new InvalidDataException($"Kalkylbladet saknar ett tal i cell {cell}.");
    private static decimal? OptionalNumber(Dictionary<string, string> sheet, string cell)
    {
        var value = Optional(sheet, cell);
        if (value is null)
            return null;
        return decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number : throw new InvalidDataException($"Ogiltigt tal i cell {cell}.");
    }

    private static Dictionary<string, Dictionary<string, string>> ReadSheets(ZipArchive archive)
    {
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace package = "http://schemas.openxmlformats.org/package/2006/relationships";
        var book = Load(archive, "xl/workbook.xml");
        var relations = Load(archive, "xl/_rels/workbook.xml.rels").Root!
            .Elements(package + "Relationship")
            .ToDictionary(item => (string)item.Attribute("Id")!, item => (string)item.Attribute("Target")!);
        var stringsEntry = archive.GetEntry("xl/sharedStrings.xml");
        var strings = stringsEntry is null ? [] : Load(archive, "xl/sharedStrings.xml")
            .Descendants(main + "si").Select(item => string.Concat(item.Descendants(main + "t").Select(text => text.Value))).ToArray();
        var sheets = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var sheet in book.Descendants(main + "sheet"))
        {
            var name = (string)sheet.Attribute("name")!;
            var target = relations[(string)sheet.Attribute(relation + "id")!].TrimStart('/');
            if (!target.StartsWith("xl/", StringComparison.Ordinal))
                target = "xl/" + target;
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var cell in Load(archive, target).Descendants(main + "c"))
            {
                var address = (string?)cell.Attribute("r");
                var value = (string?)cell.Element(main + "v");
                var type = (string?)cell.Attribute("t");
                if (type == "s" && value is not null)
                    value = strings[int.Parse(value, CultureInfo.InvariantCulture)];
                else if (type == "inlineStr")
                    value = string.Concat(cell.Descendants(main + "t").Select(text => text.Value));
                if (address is not null && value is not null)
                    cells.Add(address, value);
            }
            sheets.Add(name, cells);
        }
        return sheets;
    }

    private static XDocument Load(ZipArchive archive, string name)
    {
        using var stream = (archive.GetEntry(name) ?? throw new InvalidDataException($"Kalkylbladet saknar {name}.")).Open();
        return XDocument.Load(stream);
    }
}
