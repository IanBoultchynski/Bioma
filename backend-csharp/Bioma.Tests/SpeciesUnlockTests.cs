using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

/// <summary>
/// Espèces bloquées : une part de chaque biome n'est obtenable au tirage
/// qu'après avoir été débloquée par une expédition réussie.
/// </summary>
public sealed class SpeciesUnlockTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bioma-unlock-{Guid.NewGuid():N}.db");
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private BiomaDbContext Open() => new(new DbContextOptionsBuilder<BiomaDbContext>()
        .UseSqlite($"Data Source={_path};Pooling=False").Options);

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Microservice Python hors-ligne (test local).");
    }

    private static PythonAiClient CreateOfflineAiClient() => new(new HttpClient(new OfflineHandler()) { BaseAddress = new Uri("http://localhost:8000") });

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero); // Hiver
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Hasard truqué : renvoie toujours 0 (le déblocage réussit et choisit la première espèce).</summary>
    private sealed class AlwaysZeroRandom : Random
    {
        public override int Next(int maxValue) => 0;
        public override int Next(int minValue, int maxValue) => minValue;
    }

    /// <summary>Hasard truqué : renvoie toujours la valeur maximale (le jet de déblocage échoue).</summary>
    private sealed class AlwaysMaxRandom : Random
    {
        public override int Next(int maxValue) => Math.Max(0, maxValue - 1);
        public override int Next(int minValue, int maxValue) => Math.Max(minValue, maxValue - 1);
    }

    public async Task InitializeAsync()
    {
        await using var db = Open();
        await BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false);
    }

    public Task DisposeAsync()
    {
        if (File.Exists(_path)) File.Delete(_path);
        return Task.CompletedTask;
    }

    private static string FindScientificName(bool locked, string prefix)
    {
        for (int i = 0; i < 1000; i++)
        {
            string name = $"{prefix} testus{i}";
            if (SpeciesUnlockRules.IsLocked(name, false, "iNaturalist") == locked) return name;
        }
        throw new InvalidOperationException("Aucun nom trouvé.");
    }

    private static SpeciesCard NewSpecies(string sciName, string commonName, CardRarity rarity, BiomeType biome) => new()
    {
        CommonName = commonName,
        ScientificName = sciName,
        Family = "Testidae",
        SourceApi = "iNaturalist",
        ExternalId = $"test-{sciName}",
        Rarity = rarity,
        Biome = biome,
        CreatedAt = DateTimeOffset.UtcNow
    };

    [Fact]
    public void Lock_IsStable_SparesStartersAndHybrids_AndTouchesAboutOneFifth()
    {
        Assert.Equal(SpeciesUnlockRules.StableBucket("Panthera tigris"), SpeciesUnlockRules.StableBucket("  panthera TIGRIS "));
        Assert.False(SpeciesUnlockRules.IsLocked("Vulpes vulpes", false, "iNaturalist"));
        Assert.False(SpeciesUnlockRules.IsLocked("Panthera leo", false, "iNaturalist"));
        Assert.False(SpeciesUnlockRules.IsLocked(FindScientificName(true, "Hybridus"), true, "Laboratoire"));

        int locked = Enumerable.Range(0, 2000).Count(i => SpeciesUnlockRules.IsLocked($"Species number{i}", false, "GBIF"));
        Assert.InRange(locked, 300, 500); // environ 20 % de 2000
    }

    [Fact]
    public async Task Gacha_NeverDrawsLockedSpecies_UntilAnExpeditionUnlocksIt()
    {
        Guid lockedId;
        await using (var db = Open())
        {
            var locked = NewSpecies(FindScientificName(true, "Bloquus"), "Espèce bloquée", CardRarity.Rare, BiomeType.Toundra);
            db.Cards.Add(locked);
            var player = await db.Players.FirstAsync(p => p.Id == IanId);
            player.VirtualCurrency = 1_000_000;
            await db.SaveChangesAsync();
            lockedId = locked.Id;
        }

        // Avant déblocage : 10 tirages ×10, jamais l'espèce bloquée
        await using (var db = Open())
        {
            var gacha = new GachaService(db, new Random(7));
            var banner = await gacha.GetBannerAsync(IanId);
            Assert.True(banner.LockedSpeciesCount >= 1);

            for (int i = 0; i < 10; i++)
            {
                var res = await gacha.PullAsync(IanId, GachaService.MultiPullCount);
                Assert.True(res.Success, res.Message);
                Assert.DoesNotContain(res.Cards, c => c.SpeciesCardId == lockedId);
            }
        }

        // Une expédition réussie a débloqué l'espèce
        await using (var db = Open())
        {
            var card = await db.PlayerCards.FirstAsync(c => c.PlayerId == IanId);
            var hotspot = await db.Hotspots.FirstAsync();
            db.Expeditions.Add(new ExpeditionMission
            {
                PlayerId = IanId,
                PlayerCardId = card.Id,
                HotspotId = hotspot.Id,
                Status = ExpeditionStatus.Succes,
                DiscoveredSpeciesCardId = lockedId,
                EndsAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Après déblocage : l'espèce peut sortir
        await using (var db = Open())
        {
            var gacha = new GachaService(db, new Random(7));
            bool seen = false;
            for (int i = 0; i < 10 && !seen; i++)
            {
                var res = await gacha.PullAsync(IanId, GachaService.MultiPullCount);
                Assert.True(res.Success, res.Message);
                seen = res.Cards.Any(c => c.SpeciesCardId == lockedId);
            }
            Assert.True(seen);
        }
    }

    [Fact]
    public async Task Expedition_UnlocksALockedSpecies_ThenADuplicateDoesNothing()
    {
        var clock = new FakeClock();
        var ai = CreateOfflineAiClient();

        Guid hotspotId, cardId, lockedId;
        await using (var db = Open())
        {
            var hotspot = await db.Hotspots.FirstAsync(h => h.ActiveSeason == Season.Hiver);
            hotspotId = hotspot.Id;

            var locked = NewSpecies(FindScientificName(true, "Glacius"), "Espèce des glaces", CardRarity.Legendaire, hotspot.Biome);
            db.Cards.Add(locked);
            lockedId = locked.Id;

            // Carte assez rapide et résistante pour réussir l'expédition
            var card = await db.PlayerCards.FirstAsync(c => c.PlayerId == IanId && c.State == CardState.Disponible);
            card.CurrentSpeed = 60;
            card.CurrentDefense = 60;
            cardId = card.Id;
            await db.SaveChangesAsync();
        }

        async Task<ExpeditionActionResultDto> RunExpedition(Random rng)
        {
            ExpeditionActionResultDto started;
            await using (var c = Open())
            {
                started = await new ExpeditionService(c, new UserProfileService(c, clock), ai, clock, rng)
                    .StartExpeditionAsync(new StartExpeditionRequestDto(IanId, cardId, hotspotId, 15, Guid.NewGuid()));
            }
            Assert.True(started.Success, started.Message);
            clock.Now = clock.Now.AddHours(2);

            await using var claimDb = Open();
            return await new ExpeditionService(claimDb, new UserProfileService(claimDb, clock), ai, clock, rng)
                .ClaimExpeditionAsync(IanId, started.Mission!.Id);
        }

        // Jet raté : XP et crédits, mais aucun déblocage
        var missed = await RunExpedition(new AlwaysMaxRandom());
        Assert.True(missed.Success);
        Assert.Null(missed.UnlockedSpeciesName);
        Assert.False(missed.UnlockWasDuplicate);

        // Jet réussi : l'espèce bloquée du biome est débloquée, sans carte offerte
        int cardsBefore;
        await using (var db = Open()) cardsBefore = await db.PlayerCards.CountAsync(c => c.PlayerId == IanId);

        var unlocked = await RunExpedition(new AlwaysZeroRandom());
        Assert.True(unlocked.Success);
        Assert.Equal("Espèce des glaces", unlocked.UnlockedSpeciesName);
        Assert.Null(unlocked.DiscoveredCard);

        await using (var db = Open())
        {
            Assert.Equal(cardsBefore, await db.PlayerCards.CountAsync(c => c.PlayerId == IanId));
            var names = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(db, IanId, CancellationToken.None);
            Assert.Contains((await db.Cards.FindAsync(lockedId))!.ScientificName, names);
        }

        // Même espèce retrouvée : il ne se passe rien de plus
        var duplicate = await RunExpedition(new AlwaysZeroRandom());
        Assert.True(duplicate.Success);
        Assert.True(duplicate.UnlockWasDuplicate);
        Assert.Null(duplicate.UnlockedSpeciesName);

        await using (var db = Open())
        {
            Assert.Equal(1, await db.Expeditions.CountAsync(e => e.PlayerId == IanId && e.DiscoveredSpeciesCardId == lockedId));
        }
    }
}
