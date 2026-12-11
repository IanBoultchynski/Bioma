using Bioma.Application.Interfaces;
using Bioma.Client;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options => options.DetailedErrors = true)
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 10 * 1024 * 1024);

builder.Services.AddScoped<UserSessionState>();
builder.Services.AddScoped<SocialNotificationState>();
builder.Services.AddScoped<CheatTestUiState>();

builder.Services.AddDbContext<BiomaDbContext>(options =>
{
    BiomaDbConfiguration.Configure(options, builder.Configuration, builder.Environment.ContentRootPath);
}, contextLifetime: ServiceLifetime.Transient, optionsLifetime: ServiceLifetime.Transient);

builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddTransient<IUserProfileService, UserProfileService>();
builder.Services.AddTransient<IProgressionService, ProgressionService>();
builder.Services.AddTransient<IGachaService, GachaService>();
builder.Services.AddTransient<IQuizService, QuizService>();
builder.Services.AddTransient<IShowcase3DService, Showcase3DService>();
builder.Services.AddTransient<ISocialTradeService, SocialTradeService>();
builder.Services.AddTransient<ILaboratoryService, LaboratoryService>();
builder.Services.AddTransient<ICaptureIrlService, CaptureIrlService>();
builder.Services.AddTransient<IExpeditionService, ExpeditionService>();
builder.Services.AddTransient<IBattleService, BattleService>();
builder.Services.AddTransient<ICheatTestService, CheatTestService>();
builder.Services.AddTransient<IAuctionMarketService, AuctionMarketService>();
builder.Services.AddTransient<IProfileInsightsService, ProfileInsightsService>();

// US-12 & US-64 : complète en arrière-plan les vraies données scientifiques des espèces
// (description Wikipédia, poids moyen Wikidata, milieu de vie GBIF)
builder.Services.AddHttpClient<SpeciesScienceEnricher>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaSpeciesScience/1.0 (projet etudiant BUT Informatique)");
});
builder.Services.AddHostedService<SpeciesScienceBackgroundService>();
builder.Services.AddHostedService<PythonAiStartupWakeService>();

var pythonBaseUrl = builder.Configuration["PythonAiService:BaseUrl"] ?? "http://localhost:8000";
builder.Services.AddHttpClient<IPythonAiClient, PythonAiClient>(client =>
{
    client.BaseAddress = new Uri(pythonBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(90);
});

builder.Services.AddHttpClient("ImageProxy", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaVitrine3D/1.0");
});

builder.Services.AddHttpClient<IBiomaGameService, BiomaGameService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaSimplifiedApp/1.0");
});

if (!builder.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("BIOMA_SIGNING_KEY") is not { Length: >= 32 })
    throw new InvalidOperationException("Set BIOMA_SIGNING_KEY to a deployment secret of at least 32 characters.");

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BiomaDbContext>();
    await BiomaDbSeeder.SeedAsync(db, builder.Environment.IsDevelopment() && db.Database.IsSqlite()
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BIOMA_DEMO_PASSWORD")),
        builder.Configuration["Database:SyncCatalogue"] != "false");
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "Bioma.Client (Frontend Blazor)"
}));

app.MapGet("/css/{file}", async (string file, IWebHostEnvironment env) =>
{
    var safeFile = Path.GetFileName(file);
    var candidates = new[]
    {
        Path.Combine(env.ContentRootPath, "wwwroot", "css", safeFile),
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "css", safeFile)
    };

    var path = candidates.FirstOrDefault(File.Exists);
    if (path is null)
    {
        return Results.NotFound();
    }

    var css = await File.ReadAllTextAsync(path);
    return Results.Content(css, "text/css; charset=utf-8");
});

app.MapGet("/media/{file}", (string file, IWebHostEnvironment env) =>
{
    var safeFile = Path.GetFileName(file);
    var candidates = new[]
    {
        Path.Combine(env.ContentRootPath, "wwwroot", "media", safeFile),
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "media", safeFile)
    };

    var path = candidates.FirstOrDefault(File.Exists);
    if (path is null)
    {
        return Results.NotFound();
    }

    string contentType = Path.GetExtension(safeFile).ToLowerInvariant() switch
    {
        ".webm" => "video/webm",
        ".png"  => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        _ => "application/octet-stream"
    };

    return Results.File(path, contentType, enableRangeProcessing: true);
});

app.MapGet("/models/biomes/{file}", (string file, IWebHostEnvironment env) =>
{
    var safeFile = Path.GetFileName(file);
    var candidates = new[]
    {
        Path.Combine(env.ContentRootPath, "wwwroot", "models", "biomes", safeFile),
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "models", "biomes", safeFile),
        Path.Combine(Showcase3DService.ResolveBiomesDirectory(), safeFile)
    };

    var path = candidates.FirstOrDefault(File.Exists);
    if (path is null)
    {
        return Results.NotFound();
    }

    string contentType = Path.GetExtension(safeFile).ToLowerInvariant() switch
    {
        ".glb"   => "model/gltf-binary",
        ".gltf"  => "model/gltf+json",
        ".blend" => "application/octet-stream",
        ".png"   => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp"  => "image/webp",
        ".svg"   => "image/svg+xml",
        _        => "application/octet-stream"
    };

    return Results.File(path, contentType, enableRangeProcessing: true);
});

app.MapGet("/js/{file}", async (string file, IWebHostEnvironment env) =>
{
    var safeFile = Path.GetFileName(file);
    var candidates = new[]
    {
        Path.Combine(env.ContentRootPath, "wwwroot", "js", safeFile),
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "js", safeFile)
    };

    var path = candidates.FirstOrDefault(File.Exists);
    if (path is null)
    {
        return Results.NotFound();
    }

    var js = await File.ReadAllTextAsync(path);
    return Results.Content(js, "application/javascript; charset=utf-8");
});

app.MapGet("/api/showcase/image-proxy", async (string url, IHttpClientFactory httpFactory) =>
{
    if (string.IsNullOrWhiteSpace(url) ||
        !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        return Results.BadRequest();
    }

    if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
    {
        return Results.BadRequest();
    }

    var cached = ShowcaseImageCache.GetOrNull(url);
    if (cached is not null)
    {
        return Results.File(cached.Value.Bytes, cached.Value.ContentType);
    }

    try
    {
        var client = httpFactory.CreateClient("ImageProxy");
        using var resp = await client.GetAsync(uri);
        if (!resp.IsSuccessStatusCode)
        {
            return Results.NotFound();
        }

        var contentType = resp.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return Results.BadRequest();
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync();
        if (bytes.Length == 0 || bytes.Length > 8 * 1024 * 1024)
        {
            return Results.BadRequest();
        }

        ShowcaseImageCache.Set(url, bytes, contentType);
        return Results.File(bytes, contentType);
    }
    catch
    {
        return Results.NotFound();
    }
});

app.MapStaticAssets();
app.UseStaticFiles();

if (app.Environment.IsDevelopment())
{
    var fallbackBlazorJs = Environment.GetEnvironmentVariable("BIOMA_BLAZOR_WEB_JS_PATH");
    if (!string.IsNullOrWhiteSpace(fallbackBlazorJs) && File.Exists(fallbackBlazorJs))
    {
        app.MapGet("/_framework/blazor.web.js", () => Results.File(fallbackBlazorJs, "application/javascript; charset=utf-8"));
    }
}

app.UseAntiforgery();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

file static class ShowcaseImageCache
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (byte[] Bytes, string ContentType)> Cache = new();

    public static (byte[] Bytes, string ContentType)? GetOrNull(string url) =>
        Cache.TryGetValue(url, out var entry) ? entry : null;

    public static void Set(string url, byte[] bytes, string contentType)
    {
        if (Cache.Count > 250)
        {
            Cache.Clear();
        }
        Cache[url] = (bytes, contentType);
    }
}

file sealed class PythonAiStartupWakeService : BackgroundService
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly string _pythonBaseUrl;

    public PythonAiStartupWakeService(IHttpClientFactory httpFactory, IConfiguration config)
    {
        _httpFactory = httpFactory;
        _pythonBaseUrl = (config["PythonAiService:BaseUrl"] ?? "http://localhost:8000").TrimEnd('/');
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Réveil unique au démarrage de Blazor (sans boucle infinie -> laisse Azure repasser en veille à 0 crédit)
        try
        {
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(25);
            using var _ = await client.GetAsync($"{_pythonBaseUrl}/health", stoppingToken);
        }
        catch
        {
            // Ignoré en local hors-ligne ou pendant un redémarrage
        }
    }
}
