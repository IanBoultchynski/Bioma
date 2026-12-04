using Bioma.Application.DTOs;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Bioma.Tests;

public sealed class CheatTestServiceTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bioma-cheat-{Guid.NewGuid():N}.db");

    private BiomaDbContext Open() => new(new DbContextOptionsBuilder<BiomaDbContext>()
        .UseSqlite($"Data Source={_path};Pooling=False").Options);

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero); // Hiver
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Offline");
    }

    private static CheatTestService CreateCheat(BiomaDbContext db, TimeProvider clock, bool enabled = true)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CheatTest:Enabled"] = enabled ? "true" : "false" })
            .Build();
        var userService = new UserProfileService(db, clock);
        var socialService = new SocialTradeService(db);
        var showcaseService = new Showcase3DService(db);
        return new CheatTestService(db, userService, socialService, showcaseService, config, clock);
    }

    public async Task InitializeAsync()
    {
        await using var db = Open();
        await BiomaDbSeeder.SeedAsync(db, demo: false, syncCatalogue: false);
    }

    public Task DisposeAsync()
    {
        if (File.Exists(_path)) File.Delete(_path);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task QuickLogin_FullKit_And_SwitchPlayer_WorkEndToEnd()
    {
        var clock = new FakeClock();
        await using var db = Open();
        var cheat = CreateCheat(db, clock);

        var loginA = await cheat.QuickLoginOrCreateTesterAsync("TesteurA");
        Assert.True(loginA.Success);
        Assert.NotNull(loginA.UpdatedProfile);
        Assert.False(string.IsNullOrWhiteSpace(loginA.AuthToken));
        Assert.True(UserProfileService.ValidateAuthToken(loginA.AuthToken!, out var parsedId, out var parsedName));
        Assert.Equal(loginA.UpdatedProfile!.Id, parsedId);
        Assert.Equal("TesteurA", parsedName);

        var kit = await cheat.ApplyFullTestKitAsync(parsedId);
        Assert.True(kit.Success);
        Assert.NotNull(kit.UpdatedProfile);
        Assert.True(kit.UpdatedProfile!.Stats.VirtualCurrency >= 5000);
        Assert.Equal(100, kit.UpdatedProfile.Stats.Energy);
        Assert.True(kit.UpdatedProfile.Stats.AdultCardsCount >= 10);
        Assert.Equal(ProgressionService.MaxActiveDeckSize, kit.UpdatedProfile.ActiveDeck.Count);
        Assert.NotNull(kit.RelatedPlayerId);

        var loginB = await cheat.QuickLoginOrCreateTesterAsync("TesteurB");
        Assert.True(loginB.Success);
        var switched = await cheat.QuickSwitchPlayerAsync(parsedId);
        Assert.True(switched.Success);
        Assert.Equal(parsedId, switched.UpdatedProfile!.Id);
    }

    [Fact]
    public async Task GachaFreePullRefill_And_QuizReset_UnlockLimitsImmediately()
    {
        var clock = new FakeClock();
        await using var db = Open();
        var cheat = CreateCheat(db, clock);
        var gacha = new GachaService(db, new Random(42));
        var quiz = new QuizService(db, new Random(42), clock);

        var login = await cheat.QuickLoginOrCreateTesterAsync("TesteurQuota");
        var playerId = login.UpdatedProfile!.Id;

        // Consomme 5 tirages gratuits
        var pull = await gacha.PullFreeAsync(playerId, 5, requestId: Guid.NewGuid());
        Assert.True(pull.Success);
        var bannerBefore = await gacha.GetBannerAsync(playerId);
        Assert.Equal(5, bannerBefore.FreePullsAvailable);

        // Recharge 10/10 via Cheat Test
        var refill = await cheat.RefillFreePullsAsync(playerId);
        Assert.True(refill.Success);
        var bannerAfter = await gacha.GetBannerAsync(playerId);
        Assert.Equal(GachaService.MaxFreePullsStock, bannerAfter.FreePullsAvailable);

        // Complète les 3 questions quotidiennes du Quiz
        for (int i = 0; i < QuizService.DailyMaxQuestions; i++)
        {
            var q = await quiz.StartRandomCatalogueQuestionAsync(playerId);
            Assert.NotNull(q);
            await quiz.SubmitAnswerAsync(new SubmitQuizAnswerDto(playerId, q!.SessionToken, q.QuestionId, 0));
        }

        var statusBefore = await quiz.GetDailyStatusAsync(playerId);
        Assert.False(statusBefore.CanPlayToday);

        var reset = await cheat.ResetDailyQuizQuotaAsync(playerId);
        Assert.True(reset.Success);
        var statusAfter = await quiz.GetDailyStatusAsync(playerId);
        Assert.True(statusAfter.CanPlayToday);
        Assert.Equal(0, statusAfter.QuestionsAnsweredToday);
    }

    [Fact]
    public async Task Expeditions_CompleteAndSeasonToggle_And_SocialBotFlows_Work()
    {
        var clock = new FakeClock();
        await using var db = Open();
        var cheat = CreateCheat(db, clock);
        var userService = new UserProfileService(db, clock);
        var aiClient = new PythonAiClient(new HttpClient(new OfflineHandler()) { BaseAddress = new Uri("http://localhost:8000") });
        var expService = new ExpeditionService(db, userService, aiClient, clock);
        var socialService = new SocialTradeService(db);

        var login = await cheat.QuickLoginOrCreateTesterAsync("TesteurExpSocial");
        var playerId = login.UpdatedProfile!.Id;

        // Ouvre tous les hotspots puis restaure
        var openAll = await cheat.OpenAllHotspotsForCurrentSeasonAsync();
        Assert.True(openAll.Success);
        var globeOpen = await expService.GetGlobeOverviewAsync(playerId);
        Assert.All(globeOpen.Hotspots, h => Assert.True(h.IsOpenInCurrentSeason));

        // Lance une expédition de 120s et termine-la instantanément via Cheat Test
        var cardId = globeOpen.AvailableCards.First().Id;
        var hsId = globeOpen.Hotspots.First().Id;
        var start = await expService.StartExpeditionAsync(new StartExpeditionRequestDto(playerId, cardId, hsId, 120, Guid.NewGuid()));
        Assert.True(start.Success);

        var fastComplete = await cheat.CompleteAllActiveExpeditionsAsync(playerId);
        Assert.True(fastComplete.Success);
        var claim = await expService.ClaimExpeditionAsync(playerId, start.Mission!.Id, Guid.NewGuid());
        Assert.True(claim.Success);

        var restore = await cheat.RestoreDefaultHotspotSeasonsAsync();
        Assert.True(restore.Success);
        var globeRestored = await expService.GetGlobeOverviewAsync(playerId);
        Assert.Contains(globeRestored.Hotspots, h => !h.IsOpenInCurrentSeason);

        // Social : demande d'ami entrante, offre d'échange entrante, cadeau entrant
        var reqRes = await cheat.EnsureBotFriendAsync(playerId, autoAccept: false);
        Assert.True(reqRes.Success);
        var social1 = await socialService.GetOverviewAsync(playerId);
        Assert.Contains(social1.PendingRequests, r => r.IsIncoming);

        var tradeRes = await cheat.TriggerIncomingTradeOfferAsync(playerId);
        Assert.True(tradeRes.Success);
        var social2 = await socialService.GetOverviewAsync(playerId);
        Assert.NotEmpty(social2.IncomingOffers);

        var giftRes = await cheat.TriggerIncomingGiftAsync(playerId);
        Assert.True(giftRes.Success);
        var notif = await socialService.GetNotificationSummaryAsync(playerId, null);
        Assert.True(notif.NewGifts >= 1);
    }

    [Fact]
    public async Task CareCooldown_RestState_And_DisabledFlag_WorkProperly()
    {
        var clock = new FakeClock();
        await using var db = Open();
        var userService = new UserProfileService(db, clock);
        var cheat = CreateCheat(db, clock, enabled: true);

        var login = await cheat.QuickLoginOrCreateTesterAsync("TesteurSoin");
        var playerId = login.UpdatedProfile!.Id;
        var cardId = login.UpdatedProfile.Inventory.First().Id;

        var care1 = await userService.GiveDailyCareAsync(playerId, cardId);
        Assert.True(care1.Success);
        var care2Blocked = await userService.GiveDailyCareAsync(playerId, cardId);
        Assert.False(care2Blocked.Success);

        await cheat.ResetDailyCareCooldownsAsync(playerId);
        var care3 = await userService.GiveDailyCareAsync(playerId, cardId);
        Assert.True(care3.Success);

        var restRes = await cheat.PutOneCardToRestAsync(playerId);
        Assert.True(restRes.Success);
        Assert.Contains(restRes.UpdatedProfile!.Inventory, c => c.State == nameof(CardState.AuRepos));

        var wakeRes = await cheat.WakeUpAllRestedCardsAsync(playerId);
        Assert.True(wakeRes.Success);
        Assert.DoesNotContain(wakeRes.UpdatedProfile!.Inventory, c => c.State == nameof(CardState.AuRepos));

        // Vérifie la désactivation par configuration
        var disabledCheat = CreateCheat(db, clock, enabled: false);
        Assert.False(disabledCheat.IsEnabled);
        var blocked = await disabledCheat.GrantResourcesAsync(playerId);
        Assert.False(blocked.Success);
    }
}
