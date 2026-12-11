using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

/// <summary>
/// Profil enrichi : progression de collection, espèces débloquées, historique d'expéditions et profil public des amis.
/// </summary>
public sealed class ProfileInsightsServiceTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bioma-insights-{Guid.NewGuid():N}.db");
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ArfaoumoId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private BiomaDbContext Open() => new(new DbContextOptionsBuilder<BiomaDbContext>()
        .UseSqlite($"Data Source={_path};Pooling=False").Options);

    private ProfileInsightsService CreateService(BiomaDbContext db) => new(db, new UserProfileService(db));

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

    [Fact]
    public async Task PublicProfile_IsOnlyVisibleToFriends_AndNeverContainsTheEmail()
    {
        await using (var db = Open())
        {
            var refused = await CreateService(db).GetPublicProfileAsync(IanId, ArfaoumoId);
            Assert.False(refused.Success);
            Assert.Null(refused.Profile);

            db.Friendships.Add(new Friendship { RequesterPlayerId = IanId, AddresseePlayerId = ArfaoumoId, IsAccepted = true });
            await db.SaveChangesAsync();
        }

        await using (var db = Open())
        {
            var allowed = await CreateService(db).GetPublicProfileAsync(IanId, ArfaoumoId);
            Assert.True(allowed.Success, allowed.Message);
            Assert.Equal(ArfaoumoId, allowed.Profile!.PlayerId);
            Assert.True(allowed.Profile.TopCards.Count <= ProfileInsightsService.PublicTopCardsCount);

            // Le type exposé n'a aucune propriété d'e-mail
            Assert.DoesNotContain(typeof(Bioma.Application.DTOs.PublicProfileDto).GetProperties(), p => p.Name.Contains("Mail", StringComparison.OrdinalIgnoreCase));

            var email = (await db.Players.FindAsync(ArfaoumoId))!.Email;
            Assert.DoesNotContain(email, System.Text.Json.JsonSerializer.Serialize(allowed.Profile));
        }

        // Une demande non acceptée ne suffit pas
        await using (var db = Open())
        {
            var pending = await db.Friendships.FirstAsync();
            pending.IsAccepted = false;
            await db.SaveChangesAsync();
            Assert.False((await CreateService(db).GetPublicProfileAsync(IanId, ArfaoumoId)).Success);
        }
    }

    [Fact]
    public async Task Insights_CountOwnedSpecies_UnlockedSpecies_AndRecentExpeditions()
    {
        Guid lockedId;
        await using (var db = Open())
        {
            string lockedName = Enumerable.Range(0, 1000)
                .Select(i => $"Insightus testus{i}")
                .First(n => SpeciesUnlockRules.IsLocked(n, false, "iNaturalist"));

            var locked = new SpeciesCard
            {
                CommonName = "Espèce rare des tests",
                ScientificName = lockedName,
                SourceApi = "iNaturalist",
                ExternalId = "test-insights",
                Rarity = CardRarity.Legendaire,
                Biome = BiomeType.Toundra
            };
            db.Cards.Add(locked);
            lockedId = locked.Id;

            var card = await db.PlayerCards.FirstAsync(c => c.PlayerId == IanId);
            var hotspot = await db.Hotspots.FirstAsync();
            var now = DateTimeOffset.UtcNow;

            db.Expeditions.Add(new ExpeditionMission
            {
                PlayerId = IanId, PlayerCardId = card.Id, HotspotId = hotspot.Id,
                Status = ExpeditionStatus.Succes, RewardCurrency = 90, RewardXp = 50,
                DiscoveredSpeciesCardId = locked.Id, StartedAt = now.AddMinutes(-10), EndsAt = now.AddMinutes(-9)
            });
            db.Expeditions.Add(new ExpeditionMission
            {
                PlayerId = IanId, PlayerCardId = card.Id, HotspotId = hotspot.Id,
                Status = ExpeditionStatus.Echec, RewardCurrency = 15, RewardXp = 10,
                StartedAt = now.AddMinutes(-5), EndsAt = now.AddMinutes(-4)
            });
            await db.SaveChangesAsync();
        }

        await using var read = Open();
        var insights = await CreateService(read).GetInsightsAsync(IanId);

        Assert.True(insights.CatalogueSpecies >= 4);
        Assert.True(insights.OwnedSpecies >= 1);
        Assert.Equal(1, insights.UnlockedSpecies);
        Assert.True(insights.LockedSpecies >= 1);
        Assert.Equal(1, insights.ExpeditionsSucceeded);
        Assert.Equal(2, insights.ExpeditionsFinished);

        var unlocked = Assert.Single(insights.UnlockedSpeciesList);
        Assert.Equal(lockedId, unlocked.SpeciesCardId);
        Assert.False(unlocked.Owned);

        // La plus récente d'abord
        Assert.Equal(ExpeditionStatus.Echec, insights.RecentExpeditions[0].Status);
        Assert.Equal("Espèce rare des tests", insights.RecentExpeditions[1].UnlockedSpeciesName);

        var toundra = Assert.Single(insights.ByBiome, r => r.Key == nameof(BiomeType.Toundra));
        Assert.True(toundra.LockedTotal >= 1);
        Assert.Equal(1, toundra.Unlocked);
        Assert.Contains(insights.ByRarity, r => r.Key == nameof(CardRarity.Legendaire) && r.Unlocked == 1);
    }
}
