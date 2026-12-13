using System.Text.Json.Serialization;
using Styckkoll.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:3000");
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<AccountedExceptionHandler>();
builder.Services.AddExceptionHandler<RequestExceptionHandler>();
builder.Services.AddScoped<ISyncService, SyncService>();
builder.Services.AddScoped<ICatalogService, CatalogService>();
builder.Services.AddScoped<IMatchingService, MatchingService>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<Reports>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddHttpClient<IAccountedClient, AccountedClient>(client =>
{
    client.BaseAddress = new Uri("https://app.accounted.se/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

var app = builder.Build();
var databasePath = Database.PathFor(app.Environment, app.Configuration);
Database.Initialize(databasePath);
if (args is ["--import-workbook", var workbookPath])
{
    var count = WorkbookImport.Import(workbookPath, databasePath);
    Console.WriteLine($"Importerade {count} materialrader som receptutkast.");
    return;
}
if (args is ["--seed-demo"])
{
    DemoSeed.Seed(databasePath);
    Console.WriteLine("Demodata har skapats i den valda databasen.");
    return;
}
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method) ||
        HttpMethods.IsPatch(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method))
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (context.Request.Headers["Sec-Fetch-Site"] == "cross-site" ||
            (origin.Length > 0 && origin != "http://127.0.0.1:3000" && origin != "http://localhost:3000"))
        {
            await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Främmande ursprung tillåts inte.")
                .ExecuteAsync(context);
            return;
        }
        if (!context.Request.HasJsonContentType())
        {
            await Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Begäran måste använda JSON.")
                .ExecuteAsync(context);
            return;
        }
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.MapAccountedEndpoints();
app.MapCatalogEndpoints();
app.MapMatchingEndpoints();
app.MapInventoryEndpoints();
app.MapGet("/api/settings", (ISettingsService settings, CancellationToken _) => TypedResults.Ok(settings.Get()))
    .WithName("GetSettings").WithSummary("Visa larmgränser och senaste synk");
app.MapPut("/api/settings", (SaveSettingsRequest request, ISettingsService settings, CancellationToken _) =>
        TypedResults.Ok(settings.Save(request)))
    .WithName("SaveSettings").WithSummary("Ändra larmgränser");
app.MapGet("/api/reports", (Reports reports) => TypedResults.Ok(reports.Calculate()))
    .WithName("Reports").WithSummary("Beräkna prisändringar och materialkostnader");
app.Run();
