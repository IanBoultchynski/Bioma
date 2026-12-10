using Bioma.Application.Interfaces;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();

builder.Services.AddDbContext<BiomaDbContext>(options =>
{
    BiomaDbConfiguration.Configure(options, builder.Configuration, builder.Environment.ContentRootPath);
});

builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<IUserProfileService, UserProfileService>();
builder.Services.AddScoped<IProgressionService, ProgressionService>();
builder.Services.AddScoped<IGachaService, GachaService>();
builder.Services.AddScoped<IQuizService, QuizService>();
builder.Services.AddScoped<IShowcase3DService, Showcase3DService>();
builder.Services.AddScoped<ISocialTradeService, SocialTradeService>();
builder.Services.AddScoped<ILaboratoryService, LaboratoryService>();
builder.Services.AddScoped<ICaptureIrlService, CaptureIrlService>();
builder.Services.AddScoped<IExpeditionService, ExpeditionService>();
builder.Services.AddScoped<IBattleService, BattleService>();
builder.Services.AddScoped<ICheatTestService, CheatTestService>();

var pythonBaseUrl = builder.Configuration["PythonAiService:BaseUrl"] ?? "http://localhost:8000";
builder.Services.AddHttpClient<IPythonAiClient, PythonAiClient>(client =>
{
    client.BaseAddress = new Uri(pythonBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(90);
});

builder.Services.AddHttpClient<IBiomaGameService, BiomaGameService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaSimplifiedApp/1.0");
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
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

app.UseCors();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health", async (BiomaDbContext db) => Results.Ok(new
{
    status = "healthy",
    service = "Bioma.Api (Back-Office C# & Base de données)",
    databaseProvider = db.Database.ProviderName,
    playersCount = await db.Players.CountAsync(),
    speciesCardsCount = await db.Cards.CountAsync(),
    playerCardsCount = await db.PlayerCards.CountAsync(),
    hotspotsCount = await db.Hotspots.CountAsync(),
    quizQuestionsCount = await db.QuizQuestions.CountAsync(),
    connectors = new[] { "GBIF API v1", "iNaturalist API v1" }
}));

app.UseRouting();
app.Use(async (context, next) =>
{
    var action = context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>();
    if (action == null || (action.ControllerName == "UserProfile" && action.ActionName is "Login" or "Register" or "ForgotPassword" or "VerifyPasswordReset" or "ResetPassword")
        || (action.ControllerName == "CheatTest" && action.ActionName is "GetStatus" or "QuickLogin" or "SwitchPlayer")
        || (action.ControllerName == "BiomaControllers" && HttpMethods.IsGet(context.Request.Method)))
    {
        await next();
        return;
    }
    string authorization = context.Request.Headers.Authorization.ToString();
    if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        || !UserProfileService.ValidateAuthToken(authorization[7..], out var owner, out _))
    {
        context.Response.StatusCode = 401;
        return;
    }
    bool isPublicVisitorShowcaseRead = action.ControllerName == "Showcase" && HttpMethods.IsGet(context.Request.Method);
    if (!isPublicVisitorShowcaseRead && context.Request.RouteValues["playerId"] is { } id
        && (!Guid.TryParse(id.ToString(), out var routePlayerId) || routePlayerId != owner))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (!isPublicVisitorShowcaseRead && context.Request.RouteValues.ContainsKey("playerId"))
        context.Request.RouteValues["playerId"] = owner.ToString();
    context.User = new(new System.Security.Claims.ClaimsIdentity(
        [new(System.Security.Claims.ClaimTypes.NameIdentifier, owner.ToString())], "Bearer"));
    await next();
});
app.MapControllers();

app.Run();
