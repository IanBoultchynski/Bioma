using Bioma.Application.DTOs;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public class BiomaGameServiceTests
{
    private static BiomaGameService CreateService(string dbName)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db).GetAwaiter().GetResult();

        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        return new BiomaGameService(db, httpClient);
    }

    [Fact]
    public async Task SearchApisAsync_ReturnsGbifAndInaturalistObservations()
    {
        var service = CreateService(nameof(SearchApisAsync_ReturnsGbifAndInaturalistObservations));

        var result = await service.SearchApisAsync("Vulpes vulpes", limitPerSource: 2);

        Assert.NotNull(result);
        Assert.True(result.GbifCount > 0);
        Assert.True(result.InaturalistCount > 0);
        Assert.Contains(result.Observations, o => o.SourceApi == "GBIF");
        Assert.Contains(result.Observations, o => o.SourceApi == "iNaturalist");
    }

    [Fact]
    public async Task SaveAndDeleteCard_PersistsInBackOfficeDatabase()
    {
        var service = CreateService(nameof(SaveAndDeleteCard_PersistsInBackOfficeDatabase));

        var initialCards = await service.GetSavedCardsAsync();
        int initialCount = initialCards.Count;

        var newObs = new ExternalObservationDto(
            "gbif-999",
            "GBIF",
            "Lynx lynx",
            "Lynx boréal",
            "Felidae",
            "Animalia",
            46.5,
            6.2,
            "Jura, France",
            "2025-05-01",
            "https://images.unsplash.com/photo-1546182990-dffeafbe841d?auto=format&fit=crop&w=600&q=80"
        );

        var saved = await service.SaveObservationToBackOfficeAsync(newObs);
        var afterSave = await service.GetSavedCardsAsync();
        Assert.Equal(initialCount + 1, afterSave.Count);

        var deleted = await service.DeleteCardAsync(saved.Id);
        Assert.True(deleted);
    }

    [Fact]
    public async Task DeleteCardAsync_OnRelationalSqlite_CleansUpRestrictedForeignKeysSafely()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"bioma-del-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<BiomaDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False")
                .Options;

            await using var db = new BiomaDbContext(options);
            await BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false);

            var ianId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
            var arfId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
            var foxCard = await db.Cards.FirstAsync(c => c.ScientificName == "Vulpes vulpes");
            var ianFox = await db.PlayerCards.FirstAsync(pc => pc.PlayerId == ianId && pc.SpeciesCardId == foxCard.Id);
            var hotspot = await db.Hotspots.FirstAsync();

            // Ajoute toutes les dépendances à contrainte FK Restrict / SetNull
            db.GachaPulls.Add(new Bioma.Domain.Entities.GachaPullRecord
            {
                PlayerId = ianId,
                PlayerCardId = ianFox.Id,
                Rarity = foxCard.Rarity,
                CurrencySpent = 0
            });
            db.Expeditions.Add(new Bioma.Domain.Entities.ExpeditionMission
            {
                PlayerId = ianId,
                PlayerCardId = ianFox.Id,
                HotspotId = hotspot.Id,
                DiscoveredSpeciesCardId = foxCard.Id,
                EndsAt = DateTimeOffset.UtcNow.AddMinutes(5)
            });
            db.ShowcasePedestals.Add(new Bioma.Domain.Entities.ShowcasePedestal
            {
                OwnerPlayerId = ianId,
                SlotIndex = 10000,
                DisplayedPlayerCardId = ianFox.Id
            });
            db.TradeOffers.Add(new Bioma.Domain.Entities.TradeOffer
            {
                SenderPlayerId = ianId,
                ReceiverPlayerId = arfId,
                OfferedPlayerCardId = ianFox.Id
            });
            await db.SaveChangesAsync();

            var service = new BiomaGameService(db, new HttpClient { Timeout = TimeSpan.FromSeconds(2) });
            var deleted = await service.DeleteCardAsync(foxCard.Id);

            Assert.True(deleted);
            Assert.False(await db.Cards.AnyAsync(c => c.Id == foxCard.Id));
            Assert.False(await db.PlayerCards.AnyAsync(pc => pc.SpeciesCardId == foxCard.Id));
            var pedestal = await db.ShowcasePedestals.FirstAsync(p => p.OwnerPlayerId == ianId && p.SlotIndex == 10000);
            Assert.Null(pedestal.DisplayedPlayerCardId);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
