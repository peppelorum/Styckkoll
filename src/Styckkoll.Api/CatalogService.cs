using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

/// <summary>En materialartikel i det lokala registret.</summary>
public sealed record ArticleResponse(long Id, string Name, string Unit, bool Stocked);
/// <summary>En receptkomponent med eventuell offert i kronor per enhet.</summary>
public sealed record RecipeLineResponse(long ArticleId, string Name, string Unit, decimal Quantity, decimal WastePercent,
    bool Included, string? SourceStatus, decimal? OfferUnitPriceSek, string? Supplier);
/// <summary>En produkt och dess senaste recept eller utkast.</summary>
public sealed record ProductResponse(long Id, string Name, long? ParentProductId, string? AccountedArticleId,
    decimal? ListPriceSek, string ConsumeOn, long? RecipeId, int? Version, string? ValidFrom,
    IReadOnlyList<RecipeLineResponse> Lines);
/// <summary>Uppgifter för att skapa en materialartikel.</summary>
public sealed record CreateArticleRequest(string Name, string Unit, bool Stocked);
/// <summary>Uppgifter för en produkt.</summary>
public sealed record ProductRequest(string Name, long? ParentProductId, string? AccountedArticleId,
    decimal? ListPriceSek, string ConsumeOn);
/// <summary>En materialrad i ett receptutkast.</summary>
public sealed record SaveRecipeLineRequest(long ArticleId, decimal Quantity, decimal WastePercent, bool Included,
    string? SourceStatus);
/// <summary>Ersätter raderna i ett receptutkast.</summary>
public sealed record SaveRecipeRequest(IReadOnlyList<SaveRecipeLineRequest> Lines);

public interface ICatalogService
{
    IReadOnlyList<ArticleResponse> Articles();
    IReadOnlyList<ProductResponse> Products();
    IReadOnlyList<ProductResponse> CurrentProducts();
    ArticleResponse CreateArticle(CreateArticleRequest request);
    long CreateProduct(ProductRequest request);
    void UpdateProduct(long id, ProductRequest request);
    long SaveRecipe(long productId, SaveRecipeRequest request);
    void PublishRecipe(long productId, long recipeId);
}

public sealed class CatalogService(IWebHostEnvironment environment, IConfiguration configuration) : ICatalogService
{
    private SqliteConnection Open() => Database.Open(Database.PathFor(environment, configuration));

    public IReadOnlyList<ArticleResponse> Articles()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id,name,unit,stocked FROM article ORDER BY name;";
        using var reader = command.ExecuteReader();
        var result = new List<ArticleResponse>();
        while (reader.Read())
            result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3) != 0));
        return result;
    }

    public IReadOnlyList<ProductResponse> Products() => ReadProducts(false);

    public IReadOnlyList<ProductResponse> CurrentProducts() => ReadProducts(true);

    private IReadOnlyList<ProductResponse> ReadProducts(bool publishedOnly)
    {
        using var db = Open();
        var products = new List<(long Id, string Name, long? Parent, string? Accounted, decimal? Price, string Consume)>();
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT id,name,parent_product_id,accounted_article_id,list_price_sek,consume_on FROM product ORDER BY name;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                products.Add((reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), Decimal(reader, 4), reader.GetString(5)));
        }

        var result = new List<ProductResponse>();
        foreach (var product in products)
        {
            long? recipeId = null;
            int? version = null;
            string? validFrom = null;
            using (var command = db.CreateCommand())
            {
                command.CommandText = publishedOnly
                    ? "SELECT id,version,valid_from FROM recipe WHERE product_id=$id AND valid_from IS NOT NULL AND valid_from <= $today ORDER BY valid_from DESC,version DESC LIMIT 1;"
                    : "SELECT id,version,valid_from FROM recipe WHERE product_id=$id ORDER BY version DESC LIMIT 1;";
                command.Parameters.AddWithValue("$id", product.Id);
                if (publishedOnly)
                    command.Parameters.AddWithValue("$today", DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"));
                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    recipeId = reader.GetInt64(0);
                    version = reader.GetInt32(1);
                    validFrom = reader.IsDBNull(2) ? null : reader.GetString(2);
                }
            }
            var lines = new List<RecipeLineResponse>();
            if (recipeId is not null)
            {
                using var command = db.CreateCommand();
                command.CommandText = """
                    SELECT a.id,a.name,a.unit,r.quantity,r.waste_pct,r.included,r.source_status,
                           o.package_quantity,o.package_price_ex_vat,o.exchange_rate,o.supplier_name
                    FROM recipe_line r JOIN article a ON a.id=r.article_id
                    LEFT JOIN article_offer o ON o.id=(SELECT id FROM article_offer WHERE article_id=a.id ORDER BY id DESC LIMIT 1)
                    WHERE r.recipe_id=$id ORDER BY a.name;
                    """;
                command.Parameters.AddWithValue("$id", recipeId.Value);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var package = Decimal(reader, 7);
                    var price = Decimal(reader, 8);
                    var rate = Decimal(reader, 9);
                    var unitPrice = package is > 0 && price is not null && rate is not null
                        ? price * rate / package : null;
                    lines.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                        Decimal(reader, 3)!.Value, Decimal(reader, 4)!.Value, reader.GetInt64(5) != 0,
                        reader.IsDBNull(6) ? null : reader.GetString(6), unitPrice,
                        reader.IsDBNull(10) ? null : reader.GetString(10)));
                }
            }
            result.Add(new(product.Id, product.Name, product.Parent, product.Accounted, product.Price,
                product.Consume, recipeId, version, validFrom, lines));
        }
        return result;
    }

    public ArticleResponse CreateArticle(CreateArticleRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Unit))
            throw new RequestException(400, "Ange artikelns namn och enhet.");
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO article (name,unit,stocked) VALUES ($name,$unit,$stocked) RETURNING id;";
        command.Parameters.AddWithValue("$name", request.Name.Trim());
        command.Parameters.AddWithValue("$unit", request.Unit.Trim());
        command.Parameters.AddWithValue("$stocked", request.Stocked ? 1 : 0);
        try
        {
            var id = (long)command.ExecuteScalar()!;
            return new(id, request.Name.Trim(), request.Unit.Trim(), request.Stocked);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new RequestException(409, "Artikeln finns redan eller är ogiltig.");
        }
    }

    public long CreateProduct(ProductRequest request)
    {
        Validate(request);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        EnsureUniqueAccountedArticle(db, tx, request.AccountedArticleId, null);
        command.CommandText = """
            INSERT INTO product (name,parent_product_id,accounted_article_id,list_price_sek,consume_on)
            VALUES ($name,$parent,$accounted,$price,$consume) RETURNING id;
            """;
        ProductParameters(command, request);
        try
        {
            var id = (long)command.ExecuteScalar()!;
            if (!string.IsNullOrWhiteSpace(request.AccountedArticleId))
                SyncService.RebuildSales(db, tx);
            tx.Commit();
            return id;
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        { throw new RequestException(409, "Produkten finns redan eller har en ogiltig koppling."); }
    }

    public void UpdateProduct(long id, ProductRequest request)
    {
        Validate(request);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT accounted_article_id FROM product WHERE id=$id;";
        command.Parameters.AddWithValue("$id", id);
        object? previous = command.ExecuteScalar();
        if (previous is null)
            throw new RequestException(404, "Produkten finns inte.");
        command.Parameters.Clear();
        EnsureUniqueAccountedArticle(db, tx, request.AccountedArticleId, id);
        command.CommandText = """
            UPDATE product SET name=$name,parent_product_id=$parent,accounted_article_id=$accounted,
              list_price_sek=$price,consume_on=$consume WHERE id=$id;
            """;
        ProductParameters(command, request);
        command.Parameters.AddWithValue("$id", id);
        try
        {
            if (command.ExecuteNonQuery() != 1)
                throw new RequestException(404, "Produkten finns inte.");
            if (!string.Equals(previous is DBNull ? null : (string)previous,
                    string.IsNullOrWhiteSpace(request.AccountedArticleId) ? null : request.AccountedArticleId.Trim(),
                    StringComparison.Ordinal))
                SyncService.RebuildSales(db, tx);
            tx.Commit();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        { throw new RequestException(409, "Produkten finns redan eller har en ogiltig koppling."); }
    }

    public long SaveRecipe(long productId, SaveRecipeRequest request)
    {
        if (request.Lines is null || request.Lines.Count == 0 ||
            request.Lines.Any(line => line.Quantity <= 0 || line.WastePercent < 0) ||
            request.Lines.Select(line => line.ArticleId).Distinct().Count() != request.Lines.Count)
            throw new RequestException(400, "Ange unika artiklar, positiv åtgång och ett spill som inte är negativt.");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT id,valid_from,version FROM recipe WHERE product_id=$product ORDER BY version DESC LIMIT 1;";
        command.Parameters.AddWithValue("$product", productId);
        long? id = null;
        var version = 0;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                version = reader.GetInt32(2);
                if (reader.IsDBNull(1))
                    id = reader.GetInt64(0);
            }
        }
        if (id is null)
        {
            command.Parameters.Clear();
            command.CommandText = "INSERT INTO recipe (product_id,version) VALUES ($product,$version) RETURNING id;";
            command.Parameters.AddWithValue("$product", productId);
            command.Parameters.AddWithValue("$version", version + 1);
            try { id = (long)command.ExecuteScalar()!; }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            { throw new RequestException(404, "Produkten finns inte."); }
        }
        command.Parameters.Clear();
        command.CommandText = "DELETE FROM recipe_line WHERE recipe_id=$recipe;";
        command.Parameters.AddWithValue("$recipe", id.Value);
        command.ExecuteNonQuery();
        foreach (var line in request.Lines)
        {
            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO recipe_line (recipe_id,article_id,quantity,waste_pct,included,source_status)
                VALUES ($recipe,$article,$quantity,$waste,$included,$status);
                """;
            command.Parameters.AddWithValue("$recipe", id.Value);
            command.Parameters.AddWithValue("$article", line.ArticleId);
            command.Parameters.AddWithValue("$quantity", Format(line.Quantity));
            command.Parameters.AddWithValue("$waste", Format(line.WastePercent));
            command.Parameters.AddWithValue("$included", line.Included ? 1 : 0);
            command.Parameters.AddWithValue("$status", (object?)line.SourceStatus ?? DBNull.Value);
            try { command.ExecuteNonQuery(); }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            { throw new RequestException(400, "En receptartikel finns inte eller är ogiltig."); }
        }
        tx.Commit();
        return id.Value;
    }

    public void PublishRecipe(long productId, long recipeId)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            UPDATE recipe SET valid_from=$date
            WHERE id=$recipe AND product_id=$product AND valid_from IS NULL
              AND EXISTS(SELECT 1 FROM recipe_line WHERE recipe_id=$recipe AND included=1);
            """;
        command.Parameters.AddWithValue("$date", DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"));
        command.Parameters.AddWithValue("$recipe", recipeId);
        command.Parameters.AddWithValue("$product", productId);
        try
        {
            if (command.ExecuteNonQuery() != 1)
                throw new RequestException(404, "Ett utkast med minst en inkluderad rad krävs.");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        { throw new RequestException(409, "Det finns redan ett recept som gäller från idag."); }
    }

    private static void Validate(ProductRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.ListPriceSek < 0 ||
            request.ConsumeOn is not ("both" or "build" or "paid_order"))
            throw new RequestException(400, "Ange namn, giltigt pris och förbrukningssätt.");
    }

    private static void EnsureUniqueAccountedArticle(SqliteConnection db, SqliteTransaction tx, string? articleId, long? productId)
    {
        if (string.IsNullOrWhiteSpace(articleId))
            return;
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT COUNT(*) FROM product WHERE accounted_article_id=$article AND ($product IS NULL OR id<>$product);";
        command.Parameters.AddWithValue("$article", articleId.Trim());
        command.Parameters.AddWithValue("$product", (object?)productId ?? DBNull.Value);
        if ((long)command.ExecuteScalar()! != 0)
            throw new RequestException(409, "Säljartikeln är redan kopplad till en annan produkt.");
    }

    private static void ProductParameters(SqliteCommand command, ProductRequest request)
    {
        command.Parameters.AddWithValue("$name", request.Name.Trim());
        command.Parameters.AddWithValue("$parent", (object?)request.ParentProductId ?? DBNull.Value);
        command.Parameters.AddWithValue("$accounted", string.IsNullOrWhiteSpace(request.AccountedArticleId)
            ? DBNull.Value : request.AccountedArticleId.Trim());
        command.Parameters.AddWithValue("$price", request.ListPriceSek is { } price ? Format(price) : DBNull.Value);
        command.Parameters.AddWithValue("$consume", request.ConsumeOn);
    }

    private static decimal? Decimal(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : decimal.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}

public sealed class RequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
