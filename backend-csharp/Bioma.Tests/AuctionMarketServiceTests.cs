using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public class AuctionMarketServiceTests
{
    // Joueurs de démo créés par BiomaDbSeeder (1 000 crédits chacun)
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ArfaoumoId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    // Un troisième joueur pour tester les surenchères entre deux acheteurs
    private static readonly Guid ThirdId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private static (AuctionMarketService Service, BiomaDbContext Db) Create(string dbName)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db).GetAwaiter().GetResult();

        db.Players.Add(new PlayerProfile
        {
            Id = ThirdId,
            Username = "Troisieme",
            Email = "troisieme@bioma.fr",
            VirtualCurrency = 1000
        });
        db.SaveChanges();

        return (new AuctionMarketService(db), db);
    }

    /// <summary>Donne à Ian un deuxième exemplaire d'une de ses cartes, pour qu'il ait un doublon à vendre.</summary>
    private static async Task<PlayerCard> GiveIanADuplicateAsync(BiomaDbContext db)
    {
        var original = await db.PlayerCards.FirstAsync(pc => pc.PlayerId == IanId && pc.State == CardState.Disponible);
        var duplicate = new PlayerCard
        {
            PlayerId = IanId,
            SpeciesCardId = original.SpeciesCardId,
            State = CardState.Disponible,
            IsInActiveDeck = true,
            ObtainedVia = "Gacha"
        };
        db.PlayerCards.Add(duplicate);
        await db.SaveChangesAsync();
        return duplicate;
    }

    private static async Task<Guid> ListDuplicateAsync(AuctionMarketService service, BiomaDbContext db, int price = 100)
    {
        var duplicate = await GiveIanADuplicateAsync(db);
        var result = await service.CreateListingAsync(IanId, duplicate.Id, price, 60);
        Assert.True(result.Success, result.Message);
        return (await db.AuctionListings.AsNoTracking().SingleAsync()).Id;
    }

    private static async Task<int> CreditsAsync(BiomaDbContext db, Guid playerId) =>
        (await db.Players.AsNoTracking().SingleAsync(p => p.Id == playerId)).VirtualCurrency;

    // ---------------------------------------------------------------- US-48

    [Fact]
    public async Task Listing_OnlyDuplicatesOrHybridsCanBeSold()
    {
        var (service, db) = Create(nameof(Listing_OnlyDuplicatesOrHybridsCanBeSold));
        var uniqueCard = await db.PlayerCards.FirstAsync(pc => pc.PlayerId == IanId);

        // Sans doublon, la carte ne peut pas être vendue
        Assert.DoesNotContain(await service.GetSellableCardsAsync(IanId), c => c.PlayerCardId == uniqueCard.Id);
        Assert.False((await service.CreateListingAsync(IanId, uniqueCard.Id, 100, 60)).Success);

        // Avec un doublon, les deux exemplaires deviennent vendables
        var duplicate = await GiveIanADuplicateAsync(db);
        Assert.Contains(await service.GetSellableCardsAsync(IanId), c => c.PlayerCardId == duplicate.Id);
    }

    [Fact]
    public async Task Listing_LocksTheCard_AndKeepsTheLastCopy()
    {
        var (service, db) = Create(nameof(Listing_LocksTheCard_AndKeepsTheLastCopy));
        var duplicate = await GiveIanADuplicateAsync(db);

        Assert.True((await service.CreateListingAsync(IanId, duplicate.Id, 100, 60)).Success);

        var listed = await db.PlayerCards.AsNoTracking().SingleAsync(pc => pc.Id == duplicate.Id);
        Assert.Equal(CardState.AuxEncheres, listed.State);
        Assert.False(listed.IsInActiveDeck);

        // Le dernier exemplaire de l'espèce ne peut plus être vendu
        var lastCopy = await db.PlayerCards.AsNoTracking()
            .FirstAsync(pc => pc.PlayerId == IanId && pc.SpeciesCardId == duplicate.SpeciesCardId && pc.Id != duplicate.Id);
        Assert.False((await service.CreateListingAsync(IanId, lastCopy.Id, 100, 60)).Success);
    }

    [Fact]
    public async Task Listing_RejectsInvalidPriceOrDuration()
    {
        var (service, db) = Create(nameof(Listing_RejectsInvalidPriceOrDuration));
        var duplicate = await GiveIanADuplicateAsync(db);

        Assert.False((await service.CreateListingAsync(IanId, duplicate.Id, 1, 60)).Success);
        Assert.False((await service.CreateListingAsync(IanId, duplicate.Id, 100, 7)).Success);
        Assert.Equal(0, await db.AuctionListings.CountAsync());
    }

    [Fact]
    public async Task Cancel_WithoutBids_GivesTheCardBack()
    {
        var (service, db) = Create(nameof(Cancel_WithoutBids_GivesTheCardBack));
        var listingId = await ListDuplicateAsync(service, db);

        Assert.True((await service.CancelListingAsync(IanId, listingId)).Success);

        var listing = await db.AuctionListings.AsNoTracking().SingleAsync();
        Assert.Equal(AuctionStatus.Annulee, listing.Status);
        Assert.Equal(CardState.Disponible, (await db.PlayerCards.AsNoTracking().SingleAsync(pc => pc.Id == listing.PlayerCardId)).State);
    }

    // ---------------------------------------------------------------- US-50 & US-51

    [Fact]
    public async Task Bid_HoldsCredits_AndRejectsInvalidBids()
    {
        var (service, db) = Create(nameof(Bid_HoldsCredits_AndRejectsInvalidBids));
        var listingId = await ListDuplicateAsync(service, db, price: 100);

        Assert.False((await service.PlaceBidAsync(IanId, listingId, 200)).Success);      // sa propre vente
        Assert.False((await service.PlaceBidAsync(ArfaoumoId, listingId, 50)).Success);  // sous le prix de départ
        Assert.False((await service.PlaceBidAsync(ArfaoumoId, listingId, 5000)).Success); // solde insuffisant

        Assert.True((await service.PlaceBidAsync(ArfaoumoId, listingId, 100)).Success);
        Assert.Equal(900, await CreditsAsync(db, ArfaoumoId));

        // Le minimum suivant est la meilleure enchère + l'incrément
        Assert.False((await service.PlaceBidAsync(ThirdId, listingId, 102)).Success);
        Assert.False((await service.PlaceBidAsync(ArfaoumoId, listingId, 200)).Success); // déjà en tête
    }

    [Fact]
    public async Task Outbid_RefundsThePreviousBidderImmediately()
    {
        var (service, db) = Create(nameof(Outbid_RefundsThePreviousBidderImmediately));
        var listingId = await ListDuplicateAsync(service, db, price: 100);

        await service.PlaceBidAsync(ArfaoumoId, listingId, 150);
        Assert.Equal(850, await CreditsAsync(db, ArfaoumoId));

        var result = await service.PlaceBidAsync(ThirdId, listingId, 200);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1000, await CreditsAsync(db, ArfaoumoId)); // remboursé tout de suite
        Assert.Equal(800, await CreditsAsync(db, ThirdId));
        Assert.True((await db.AuctionBids.AsNoTracking().SingleAsync(b => b.BidderPlayerId == ArfaoumoId)).IsRefunded);

        var listing = await db.AuctionListings.AsNoTracking().SingleAsync();
        Assert.Equal(200, listing.CurrentHighestBid);
        Assert.Equal(ThirdId, listing.HighestBidderPlayerId);
        Assert.False((await service.CancelListingAsync(IanId, listingId)).Success); // plus annulable
    }

    // ---------------------------------------------------------------- Clôture

    [Fact]
    public async Task Settle_GivesTheCardToTheWinner_AndPaysTheSeller()
    {
        var (service, db) = Create(nameof(Settle_GivesTheCardToTheWinner_AndPaysTheSeller));
        var listingId = await ListDuplicateAsync(service, db, price: 100);
        await service.PlaceBidAsync(ArfaoumoId, listingId, 300);
        int sellerBefore = await CreditsAsync(db, IanId);

        await EndListingNowAsync(db, listingId);
        Assert.Equal(1, await service.SettleExpiredAsync());

        var listing = await db.AuctionListings.AsNoTracking().SingleAsync();
        var card = await db.PlayerCards.AsNoTracking().SingleAsync(pc => pc.Id == listing.PlayerCardId);
        Assert.Equal(AuctionStatus.Terminee, listing.Status);
        Assert.Equal(ArfaoumoId, card.PlayerId);
        Assert.Equal(CardState.Disponible, card.State);
        Assert.Equal("Enchere", card.ObtainedVia);
        Assert.Equal(sellerBefore + 300, await CreditsAsync(db, IanId));
        Assert.Equal(700, await CreditsAsync(db, ArfaoumoId));

        // Une deuxième clôture ne refait rien (pas de double paiement)
        Assert.Equal(0, await service.SettleExpiredAsync());
        Assert.Equal(sellerBefore + 300, await CreditsAsync(db, IanId));
    }

    [Fact]
    public async Task Settle_WithoutBids_ReturnsTheCardToTheSeller()
    {
        var (service, db) = Create(nameof(Settle_WithoutBids_ReturnsTheCardToTheSeller));
        var listingId = await ListDuplicateAsync(service, db);

        await EndListingNowAsync(db, listingId);
        var market = await service.GetMarketAsync(IanId); // la lecture du marché clôture aussi les ventes terminées

        var listing = await db.AuctionListings.AsNoTracking().SingleAsync();
        var card = await db.PlayerCards.AsNoTracking().SingleAsync(pc => pc.Id == listing.PlayerCardId);
        Assert.Equal(AuctionStatus.Terminee, listing.Status);
        Assert.Equal(IanId, card.PlayerId);
        Assert.Equal(CardState.Disponible, card.State);
        Assert.Empty(market.MyListings);
        Assert.Single(market.History);
    }

    [Fact]
    public async Task Market_SeparatesMyListingsFromOthers()
    {
        var (service, db) = Create(nameof(Market_SeparatesMyListingsFromOthers));
        var listingId = await ListDuplicateAsync(service, db);
        await service.PlaceBidAsync(ArfaoumoId, listingId, 100);

        var forIan = await service.GetMarketAsync(IanId);
        Assert.Single(forIan.MyListings);
        Assert.Empty(forIan.OpenListings);

        var forArfaoumo = await service.GetMarketAsync(ArfaoumoId);
        var open = Assert.Single(forArfaoumo.OpenListings);
        Assert.True(open.IsHighestBidderMe);
        Assert.Equal(100 + AuctionMarketService.MinBidIncrement, open.MinimumNextBid);
        Assert.Single(forArfaoumo.MyBids);
        Assert.Equal(900, forArfaoumo.PlayerCurrency);
    }

    private static async Task EndListingNowAsync(BiomaDbContext db, Guid listingId)
    {
        db.ChangeTracker.Clear();
        var listing = await db.AuctionListings.SingleAsync(a => a.Id == listingId);
        listing.EndsAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}