using Microsoft.AspNetCore.Http.HttpResults;

namespace Styckkoll.Api;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this WebApplication app)
    {
        app.MapGet("/api/articles", (ICatalogService service, CancellationToken _) =>
            TypedResults.Ok(service.Articles()))
            .WithName("ListArticles").WithSummary("Lista lokala materialartiklar");

        app.MapGet("/api/articles/{id:long}", Results<Ok<ArticleResponse>, NotFound> (
            long id, ICatalogService service, CancellationToken _) =>
        {
            var article = service.Articles().FirstOrDefault(item => item.Id == id);
            return article is null ? TypedResults.NotFound() : TypedResults.Ok(article);
        }).WithName("GetArticle").WithSummary("Hämta en materialartikel");

        app.MapPost("/api/articles", (CreateArticleRequest request, ICatalogService service, CancellationToken _) =>
        {
            var article = service.CreateArticle(request);
            return TypedResults.Created($"/api/articles/{article.Id}", article);
        }).WithName("CreateArticle").WithSummary("Skapa en materialartikel");

        app.MapGet("/api/products", (ICatalogService service, CancellationToken _) =>
            TypedResults.Ok(service.Products()))
            .WithName("ListProducts").WithSummary("Lista produkter och deras senaste recept");

        app.MapGet("/api/products/{id:long}", Results<Ok<ProductResponse>, NotFound> (
            long id, ICatalogService service, CancellationToken _) =>
        {
            var product = service.Products().FirstOrDefault(item => item.Id == id);
            return product is null ? TypedResults.NotFound() : TypedResults.Ok(product);
        }).WithName("GetProduct").WithSummary("Hämta en produkt och dess recept");

        app.MapPost("/api/products", (ProductRequest request, ICatalogService service, CancellationToken _) =>
        {
            var id = service.CreateProduct(request);
            return TypedResults.Created($"/api/products/{id}", service.Products().First(item => item.Id == id));
        }).WithName("CreateProduct").WithSummary("Skapa en produkt");

        app.MapPut("/api/products/{id:long}", (long id, ProductRequest request, ICatalogService service, CancellationToken _) =>
        {
            service.UpdateProduct(id, request);
            return TypedResults.Ok(service.Products().First(item => item.Id == id));
        }).WithName("UpdateProduct").WithSummary("Ändra en produkt");

        app.MapPut("/api/products/{id:long}/recipe", (long id, SaveRecipeRequest request, ICatalogService service, CancellationToken _) =>
        {
            service.SaveRecipe(id, request);
            return TypedResults.Ok(service.Products().First(item => item.Id == id));
        }).WithName("SaveRecipe").WithSummary("Spara ett receptutkast");

        app.MapPost("/api/products/{id:long}/recipes/{recipeId:long}/publish",
            (long id, long recipeId, ICatalogService service, CancellationToken _) =>
            {
                service.PublishRecipe(id, recipeId);
                return TypedResults.Ok(service.Products().First(item => item.Id == id));
            }).WithName("PublishRecipe").WithSummary("Publicera ett recept från och med idag");
    }
}
