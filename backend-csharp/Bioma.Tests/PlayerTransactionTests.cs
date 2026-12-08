using Bioma.Application.DTOs;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public sealed class PlayerTransactionTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bioma-{Guid.NewGuid():N}.db");
    private static readonly Guid Player = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private BiomaDbContext Open() => new(new DbContextOptionsBuilder<BiomaDbContext>()
        .UseSqlite($"Data Source={_path};Pooling=False").Options);

    public async Task InitializeAsync()
    {
        await using var db = Open();
        await BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false);
    }

    public Task DisposeAsync()
    {
        File.Delete(_path);
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDrawsAndRetriesPreserveBalanceAndInventory(bool free)
    {
        async Task<GachaPullResultDto> Draw(Guid id)
        {
            await using var db = Open();
            var service = new GachaService(db);
            return free ? await service.PullFreeAsync(Player, 10, requestId: id)
                        : await service.PullAsync(Player, 10, requestId: id);
        }
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var results = await Task.WhenAll(ids.Select(id => Task.Run(() => Draw(id))));
        var winner = Assert.Single(results, r => r.Success);
        var retry = await Draw(ids[Array.IndexOf(results, winner)]);
        Assert.Equal(winner.Cards.Select(c => c.PlayerCardId), retry.Cards.Select(c => c.PlayerCardId));
        await using var check = Open();
        Assert.Equal(10, await check.GachaPulls.CountAsync());
        Assert.Equal(winner.RemainingCurrency, (await check.Players.FindAsync(Player))!.VirtualCurrency);
        Assert.Equal(10, await check.PlayerCards.CountAsync(c => c.ObtainedVia == "Gacha"));
    }

    [Fact]
    public async Task MissingRareTierDoesNotChargeForTenDraws()
    {
        await using var db = Open();
        await db.Cards.ExecuteUpdateAsync(c => c.SetProperty(x => x.Rarity, CardRarity.Commune));
        var before = (await db.Players.FindAsync(Player))!.VirtualCurrency;
        Assert.False((await new GachaService(db).PullAsync(Player, 10)).Success);
        Assert.Equal(before, (await db.Players.FindAsync(Player))!.VirtualCurrency);
        Assert.Empty(await db.GachaPulls.ToListAsync());
    }

    [Fact]
    public async Task ExistingDatabaseUpgradesWithoutLosingCardsOrBalances()
    {
        int cardsBefore;
        int currencyBefore;
        await using (var old = Open())
        {
            cardsBefore = await old.PlayerCards.CountAsync();
            currencyBefore = (await old.Players.FindAsync(Player))!.VirtualCurrency;
            await old.Database.ExecuteSqlRawAsync("""DROP TABLE "PlayerOperations" """);
            await old.Database.ExecuteSqlRawAsync("""ALTER TABLE "SpeciesCards" DROP COLUMN "ObservationCount" """);
            await old.Database.ExecuteSqlRawAsync("""ALTER TABLE "SpeciesCards" DROP COLUMN "ObservationSource" """);
        }
        await using var upgraded = Open();
        await BiomaDbSeeder.SeedAsync(upgraded, syncCatalogue: false);
        await BiomaDbSeeder.SeedAsync(upgraded, syncCatalogue: false);
        Assert.Equal(cardsBefore, await upgraded.PlayerCards.CountAsync());
        Assert.Equal(currencyBefore, (await upgraded.Players.FindAsync(Player))!.VirtualCurrency);
        var pull = await new GachaService(upgraded).PullFreeAsync(Player);
        Assert.True(pull.Success);
        Assert.Equal("Estimation", Assert.Single(pull.Cards).ObservationSource);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task DailyQuizResumesScoresOnceAndReopensAtMidnight()
    {
        var clock = new Clock();
        await using var first = Open();
        await using var second = Open();
        var a = new QuizService(first, new Random(1), clock);
        var b = new QuizService(second, new Random(2), clock);
        var starts = await Task.WhenAll(Task.Run(() => a.StartRandomCatalogueQuestionAsync(Player)),
                                        Task.Run(() => b.StartRandomCatalogueQuestionAsync(Player)));
        Assert.Equal(starts[0]!.SessionToken, starts[1]!.SessionToken);
        for (int i = 0; i < 3; i++)
        {
            var q = (await b.StartRandomCatalogueQuestionAsync(Player))!;
            var op = await first.PlayerOperations.AsNoTracking().SingleAsync(o => o.Id == $"quiz/{Player}");
            using var ticketJson = System.Text.Json.JsonDocument.Parse(op.Payload);
            var index = ticketJson.RootElement.GetProperty("QuestionEntity").GetProperty("CorrectChoiceIndex").GetInt32();
            Assert.Equal(4, q.Choices.Distinct().Count());
            Assert.InRange(index, 0, 3);
            var answer = new SubmitQuizAnswerDto(Player, q.SessionToken, q.QuestionId, i == 1 ? (index + 1) % 4 : index);
            if (i == 0)
            {
                var other = await a.SubmitAnswerAsync(answer with { PlayerId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb") });
                Assert.Equal(0, other.EarnedCurrency);
            }
            if (i == 2) clock.Now = q.DeadlineUtc;
            var outcomes = await Task.WhenAll(Task.Run(() => a.SubmitAnswerAsync(answer)), Task.Run(() => b.SubmitAnswerAsync(answer)));
            Assert.All(outcomes, r =>
            {
                Assert.Equal(i == 0, r.IsCorrect);
                Assert.Equal(i == 2, r.IsTimeOut);
                Assert.Equal(i == 0 ? q.RewardCurrency : 0, r.EarnedCurrency);
                Assert.Equal(0, r.EarnedXp);
            });
        }
        Assert.Null(await a.StartRandomCatalogueQuestionAsync(Player));
        Assert.Equal(3, await first.QuizAttempts.CountAsync());
        Assert.Equal(1, await first.QuizAttempts.CountAsync(x => x.IsCorrect));
        clock.Now = new DateTimeOffset(clock.Now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        Assert.NotNull(await b.StartRandomCatalogueQuestionAsync(Player));
    }
}
