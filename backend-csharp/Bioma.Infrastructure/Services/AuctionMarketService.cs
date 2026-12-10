using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 8 : Marché aux Enchères (US-47 à US-51).
/// - US-47 : consultation de l'hôtel des ventes (annonces ouvertes, mes ventes, mes enchères, historique)
/// - US-48 : mise aux enchères d'une carte en double ou d'un hybride (la carte est bloquée pendant la vente)
/// - US-49 : prix et temps restant renvoyés à chaque lecture (la page les actualise en direct)
/// - US-50 : surenchère, avec un montant minimum et les crédits mis de côté immédiatement
/// - US-51 : remboursement immédiat du précédent meilleur enchérisseur
///
/// Les ventes terminées sont clôturées automatiquement à la lecture du marché ou lors d'une enchère :
/// la carte part chez le gagnant et le vendeur reçoit les crédits, ou la carte revient au vendeur s'il n'y a eu aucune enchère.
///
/// Concurrence : chaque opération se fait dans une transaction qui verrouille d'abord la ligne de l'annonce,
/// puis celles des joueurs concernés (toujours dans le même ordre), comme le fait déjà le Tirage.
/// </summary>
public class AuctionMarketService : IAuctionMarketService
{
    public const int MinStartingPrice = 10;
    public const int MaxStartingPrice = 100_000;
    public const int MinBidIncrement = 5;

    /// <summary>Durées de vente proposées, en minutes (5 min pour les démonstrations).</summary>
    public static readonly IReadOnlyList<int> AllowedDurationsMinutes = new[] { 5, 60, 360, 1440 };

    private const int HistorySize = 10;

    private readonly BiomaDbContext _db;

    public AuctionMarketService(BiomaDbContext db)
    {
        _db = db;
    }

    // ========================================================================
    // US-47 & US-49 : CONSULTATION DU MARCHÉ
    // ========================================================================

    public async Task<AuctionMarketDto> GetMarketAsync(Guid playerId, CancellationToken ct = default)
    {
        await SettleExpiredAsync(ct);
        _db.ChangeTracker.Clear();

        var active = await _db.AuctionListings
            .AsNoTracking()
            .Include(a => a.PlayerCard)
                .ThenInclude(pc => pc!.SpeciesCard)
            .Where(a => a.Status == AuctionStatus.Active)
            .ToListAsync(ct);

        var closedForMe = await _db.AuctionListings
            .AsNoTracking()
            .Include(a => a.PlayerCard)
                .ThenInclude(pc => pc!.SpeciesCard)
            .Where(a => a.Status != AuctionStatus.Active &&
                        (a.SellerPlayerId == playerId || a.HighestBidderPlayerId == playerId))
            .ToListAsync(ct);

        var history = closedForMe
            .OrderByDescending(a => a.EndsAt)
            .Take(HistorySize)
            .ToList();

        var listingIds = active.Select(a => a.Id).Concat(history.Select(a => a.Id)).ToList();

        var bidCounts = await _db.AuctionBids
            .AsNoTracking()
            .Where(b => listingIds.Contains(b.AuctionListingId))
            .GroupBy(b => b.AuctionListingId)
            .Select(g => new { ListingId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ListingId, x => x.Count, ct);

        var myBidListingIds = (await _db.AuctionBids
                .AsNoTracking()
                .Where(b => b.BidderPlayerId == playerId)
                .Select(b => b.AuctionListingId)
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var playerIds = active.Concat(history)
            .SelectMany(a => new[] { a.SellerPlayerId, a.HighestBidderPlayerId ?? Guid.Empty })
            .Append(playerId)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        // Seules les informations publiques des joueurs sont chargées (jamais l'e-mail)
        var players = await _db.Players
            .AsNoTracking()
            .Where(p => playerIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Username, p.VirtualCurrency })
            .ToDictionaryAsync(p => p.Id, ct);

        string NameOf(Guid? id) => id is Guid g && players.TryGetValue(g, out var p) ? p.Username : "Joueur supprimé";

        AuctionListingDto ToDto(AuctionListing a) => new(
            a.Id,
            ToCardDto(a.PlayerCard),
            a.SellerPlayerId,
            NameOf(a.SellerPlayerId),
            a.StartingPrice,
            CurrentPrice(a),
            MinimumNextBid(a),
            bidCounts.TryGetValue(a.Id, out var count) ? count : 0,
            a.HighestBidderPlayerId is null ? null : NameOf(a.HighestBidderPlayerId),
            a.SellerPlayerId == playerId,
            a.HighestBidderPlayerId == playerId,
            a.Status,
            a.EndsAt);

        var activeSorted = active.OrderBy(a => a.EndsAt).ToList();

        return new AuctionMarketDto(
            activeSorted.Where(a => a.SellerPlayerId != playerId).Select(ToDto).ToList(),
            activeSorted.Where(a => a.SellerPlayerId == playerId).Select(ToDto).ToList(),
            activeSorted.Where(a => myBidListingIds.Contains(a.Id)).Select(ToDto).ToList(),
            history.Select(ToDto).ToList(),
            players.TryGetValue(playerId, out var me) ? me.VirtualCurrency : 0);
    }

    // ========================================================================
    // US-48 : MISE EN VENTE
    // ========================================================================

    /// <summary>
    /// Cartes que le joueur peut mettre en vente : ses hybrides, et ses cartes dont il garde au moins
    /// un autre exemplaire (doublons). Elles doivent être disponibles (pas en expédition, au repos, etc.).
    /// </summary>
    public async Task<List<AuctionCardDto>> GetSellableCardsAsync(Guid playerId, CancellationToken ct = default)
    {
        var cards = await _db.PlayerCards
            .AsNoTracking()
            .Include(pc => pc.SpeciesCard)
            .Where(pc => pc.PlayerId == playerId &&
                         pc.State != CardState.Consommee &&
                         pc.State != CardState.AuxEncheres)
            .ToListAsync(ct);

        var copiesBySpecies = cards
            .GroupBy(c => c.SpeciesCardId)
            .ToDictionary(g => g.Key, g => g.Count());

        return cards
            .Where(c => c.State == CardState.Disponible && IsSellable(c, copiesBySpecies))
            .OrderByDescending(c => c.SpeciesCard?.Rarity ?? CardRarity.Commune)
            .ThenBy(c => c.SpeciesCard?.CommonName)
            .Select(ToCardDto)
            .ToList();
    }

    public async Task<AuctionActionResultDto> CreateListingAsync(Guid playerId, Guid playerCardId, int startingPrice, int durationMinutes, CancellationToken ct = default)
    {
        if (startingPrice < MinStartingPrice || startingPrice > MaxStartingPrice)
        {
            return Fail($"Le prix de départ doit être compris entre {MinStartingPrice} et {MaxStartingPrice:N0} crédits.");
        }

        if (!AllowedDurationsMinutes.Contains(durationMinutes))
        {
            return Fail("Durée de vente invalide.");
        }

        _db.ChangeTracker.Clear();
        await using var transaction = await BeginTransactionAsync(ct);
        await LockPlayersAsync(new[] { playerId }, ct);

        var card = await _db.PlayerCards
            .Include(pc => pc.SpeciesCard)
            .FirstOrDefaultAsync(pc => pc.Id == playerCardId &&
                                       pc.PlayerId == playerId &&
                                       pc.State == CardState.Disponible, ct);

        if (card is null)
        {
            return Fail("Cette carte n'est plus disponible dans votre inventaire.");
        }

        var otherCopies = await _db.PlayerCards
            .AsNoTracking()
            .CountAsync(pc => pc.PlayerId == playerId &&
                              pc.SpeciesCardId == card.SpeciesCardId &&
                              pc.Id != card.Id &&
                              pc.State != CardState.Consommee &&
                              pc.State != CardState.AuxEncheres, ct);

        if (card.SpeciesCard?.IsHybrid != true && otherCopies == 0)
        {
            return Fail("Seuls les doublons et les hybrides peuvent être mis aux enchères : gardez au moins un exemplaire de chaque espèce.");
        }

        var now = DateTimeOffset.UtcNow;

        // La carte est bloquée pendant la vente : elle sort du deck actif et de la Vitrine 3D
        card.State = CardState.AuxEncheres;
        card.IsInActiveDeck = false;
        await RemoveFromPedestalsAsync(card.Id, ct);

        _db.AuctionListings.Add(new AuctionListing
        {
            SellerPlayerId = playerId,
            PlayerCardId = card.Id,
            StartingPrice = startingPrice,
            CurrentHighestBid = 0,
            HighestBidderPlayerId = null,
            Status = AuctionStatus.Active,
            CreatedAt = now,
            EndsAt = now.AddMinutes(durationMinutes)
        });

        await _db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return Ok($"{CardName(card)} est en vente à partir de {startingPrice:N0} crédits.");
    }

    public async Task<AuctionActionResultDto> CancelListingAsync(Guid playerId, Guid listingId, CancellationToken ct = default)
    {
        _db.ChangeTracker.Clear();
        await using var transaction = await BeginTransactionAsync(ct);
        await LockListingAsync(listingId, ct);

        var listing = await _db.AuctionListings.FirstOrDefaultAsync(a =>
            a.Id == listingId &&
            a.SellerPlayerId == playerId &&
            a.Status == AuctionStatus.Active, ct);

        if (listing is null)
        {
            return Fail("Cette vente n'existe plus.");
        }

        if (listing.HighestBidderPlayerId is not null)
        {
            return Fail("Impossible d'annuler : quelqu'un a déjà enchéri sur cette carte.");
        }

        var card = await _db.PlayerCards.FirstOrDefaultAsync(pc => pc.Id == listing.PlayerCardId, ct);
        if (card is not null && card.State == CardState.AuxEncheres)
        {
            card.State = CardState.Disponible;
        }

        listing.Status = AuctionStatus.Annulee;

        await _db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return Ok("Vente annulée : la carte est de retour dans votre inventaire.");
    }

    // ========================================================================
    // US-50 & US-51 : SURENCHÈRE ET REMBOURSEMENT
    // ========================================================================

    public async Task<AuctionActionResultDto> PlaceBidAsync(Guid playerId, Guid listingId, int amount, CancellationToken ct = default)
    {
        _db.ChangeTracker.Clear();
        await using var transaction = await BeginTransactionAsync(ct);
        await LockListingAsync(listingId, ct);

        var listing = await _db.AuctionListings.FirstOrDefaultAsync(a => a.Id == listingId, ct);
        if (listing is null || listing.Status != AuctionStatus.Active)
        {
            return Fail("Cette vente est terminée.");
        }

        var now = DateTimeOffset.UtcNow;
        if (listing.EndsAt <= now)
        {
            // La vente vient de se terminer : on la clôture au passage
            await LockPlayersAsync(PlayersOf(listing), ct);
            await CloseListingAsync(listing, now, ct);
            await _db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Fail("Trop tard : cette vente vient de se terminer.");
        }

        if (listing.SellerPlayerId == playerId)
        {
            return Fail("Vous ne pouvez pas enchérir sur votre propre carte.");
        }

        if (listing.HighestBidderPlayerId == playerId)
        {
            return Fail("Vous êtes déjà le meilleur enchérisseur sur cette carte.");
        }

        int minimum = MinimumNextBid(listing);
        if (amount < minimum)
        {
            return Fail($"L'enchère minimum est de {minimum:N0} crédits.");
        }

        Guid? previousBidderId = listing.HighestBidderPlayerId;
        int previousAmount = listing.CurrentHighestBid;

        var lockedPlayers = new List<Guid> { playerId };
        if (previousBidderId is Guid prevId) lockedPlayers.Add(prevId);
        await LockPlayersAsync(lockedPlayers, ct);

        var bidder = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (bidder is null)
        {
            return Fail("Joueur introuvable.");
        }

        if (bidder.VirtualCurrency < amount)
        {
            return Fail($"Solde insuffisant : il vous faut {amount:N0} crédits, vous en avez {bidder.VirtualCurrency:N0}.");
        }

        // US-51 : le précédent meilleur enchérisseur est remboursé tout de suite
        if (previousBidderId is Guid previousId)
        {
            var previousBidder = await _db.Players.FirstOrDefaultAsync(p => p.Id == previousId, ct);
            if (previousBidder is not null)
            {
                previousBidder.VirtualCurrency += previousAmount;
            }

            var previousBids = await _db.AuctionBids
                .Where(b => b.AuctionListingId == listing.Id && b.BidderPlayerId == previousId && !b.IsRefunded)
                .ToListAsync(ct);

            foreach (var bid in previousBids)
            {
                bid.IsRefunded = true;
            }
        }

        // US-50 : les crédits du nouvel enchérisseur sont mis de côté jusqu'à la fin de la vente
        bidder.VirtualCurrency -= amount;
        listing.CurrentHighestBid = amount;
        listing.HighestBidderPlayerId = playerId;

        _db.AuctionBids.Add(new AuctionBid
        {
            AuctionListingId = listing.Id,
            BidderPlayerId = playerId,
            BidAmount = amount,
            IsRefunded = false,
            PlacedAt = now
        });

        await _db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return Ok($"Enchère de {amount:N0} crédits placée. Si quelqu'un vous dépasse, vous serez remboursé immédiatement.");
    }

    // ========================================================================
    // CLÔTURE DES VENTES TERMINÉES
    // ========================================================================

    /// <summary>
    /// Clôture toutes les ventes dont la date de fin est passée. Renvoie le nombre de ventes clôturées.
    /// </summary>
    public async Task<int> SettleExpiredAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;

        var expiredIds = await _db.AuctionListings
            .AsNoTracking()
            .Where(a => a.Status == AuctionStatus.Active && a.EndsAt <= now)
            .Select(a => a.Id)
            .ToListAsync(ct);

        int settled = 0;
        foreach (var listingId in expiredIds)
        {
            _db.ChangeTracker.Clear();
            await using var transaction = await BeginTransactionAsync(ct);
            await LockListingAsync(listingId, ct);

            // On relit l'annonce après le verrou : un autre serveur l'a peut-être déjà clôturée
            var listing = await _db.AuctionListings.FirstOrDefaultAsync(a => a.Id == listingId, ct);
            if (listing is null || listing.Status != AuctionStatus.Active || listing.EndsAt > now)
            {
                continue;
            }

            await LockPlayersAsync(PlayersOf(listing), ct);
            await CloseListingAsync(listing, now, ct);
            await _db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            settled++;
        }

        return settled;
    }

    /// <summary>
    /// Termine une vente : s'il y a un gagnant, la carte lui revient et le vendeur reçoit les crédits
    /// (déjà mis de côté au moment de l'enchère). Sinon, la carte revient simplement au vendeur.
    /// </summary>
    private async Task CloseListingAsync(AuctionListing listing, DateTimeOffset now, CancellationToken ct)
    {
        var card = await _db.PlayerCards.FirstOrDefaultAsync(pc => pc.Id == listing.PlayerCardId, ct);

        if (listing.HighestBidderPlayerId is Guid winnerId && listing.CurrentHighestBid > 0)
        {
            var seller = await _db.Players.FirstOrDefaultAsync(p => p.Id == listing.SellerPlayerId, ct);
            if (seller is not null)
            {
                seller.VirtualCurrency += listing.CurrentHighestBid;
            }

            if (card is not null)
            {
                card.PlayerId = winnerId;
                card.State = CardState.Disponible;
                card.IsInActiveDeck = false;
                card.ObtainedVia = "Enchere";
                card.AcquiredAt = now;
            }
        }
        else if (card is not null && card.State == CardState.AuxEncheres)
        {
            card.State = CardState.Disponible;
        }

        listing.Status = AuctionStatus.Terminee;
    }

    // ========================================================================
    // OUTILS
    // ========================================================================

    /// <summary>Prix affiché : le prix de départ tant que personne n'a enchéri, sinon la meilleure enchère.</summary>
    public static int CurrentPrice(AuctionListing listing) =>
        listing.HighestBidderPlayerId is null ? listing.StartingPrice : listing.CurrentHighestBid;

    /// <summary>Montant minimum de la prochaine enchère.</summary>
    public static int MinimumNextBid(AuctionListing listing) =>
        listing.HighestBidderPlayerId is null ? listing.StartingPrice : listing.CurrentHighestBid + MinBidIncrement;

    private static IEnumerable<Guid> PlayersOf(AuctionListing listing) =>
        listing.HighestBidderPlayerId is Guid winner
            ? new[] { listing.SellerPlayerId, winner }
            : new[] { listing.SellerPlayerId };

    private static bool IsSellable(PlayerCard card, IReadOnlyDictionary<Guid, int> copiesBySpecies) =>
        card.SpeciesCard?.IsHybrid == true ||
        (copiesBySpecies.TryGetValue(card.SpeciesCardId, out var copies) && copies > 1);

    private async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct) =>
        _db.Database.IsRelational() ? await _db.Database.BeginTransactionAsync(ct) : null;

    /// <summary>Verrouille la ligne de l'annonce jusqu'à la fin de la transaction (deux enchères ne peuvent pas se croiser).</summary>
    private async Task LockListingAsync(Guid listingId, CancellationToken ct)
    {
        if (!_db.Database.IsRelational()) return;
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"AuctionListings\" SET \"Id\" = \"Id\" WHERE \"Id\" = {listingId}", ct);
    }

    /// <summary>Verrouille les lignes des joueurs, toujours dans le même ordre pour éviter les interblocages.</summary>
    private async Task LockPlayersAsync(IEnumerable<Guid> playerIds, CancellationToken ct)
    {
        if (!_db.Database.IsRelational()) return;
        foreach (var id in playerIds.Distinct().OrderBy(id => id))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Players\" SET \"Id\" = \"Id\" WHERE \"Id\" = {id}", ct);
        }
    }

    private async Task RemoveFromPedestalsAsync(Guid playerCardId, CancellationToken ct)
    {
        var pedestals = await _db.ShowcasePedestals
            .Where(p => p.DisplayedPlayerCardId == playerCardId)
            .ToListAsync(ct);

        foreach (var pedestal in pedestals)
        {
            pedestal.DisplayedPlayerCardId = null;
        }
    }

    private static string CardName(PlayerCard card) =>
        card.SpeciesCard?.CommonName ?? card.CustomNickname ?? "Carte";

    private static AuctionCardDto ToCardDto(PlayerCard? card)
    {
        if (card is null)
        {
            return new AuctionCardDto(Guid.Empty, "Carte introuvable", string.Empty, string.Empty,
                GachaService.RarityLabel(CardRarity.Commune), 1, LifeStage.Juvenile.ToString(), false, 0, 0, 0);
        }

        return new AuctionCardDto(
            card.Id,
            CardName(card),
            card.SpeciesCard?.ScientificName ?? string.Empty,
            card.SpeciesCard?.ImageUrl ?? string.Empty,
            GachaService.RarityLabel(card.SpeciesCard?.Rarity ?? CardRarity.Commune),
            card.Level,
            card.Stage == LifeStage.Adulte ? "Adulte" : "Juvénile",
            card.SpeciesCard?.IsHybrid == true,
            card.CurrentAttack,
            card.CurrentDefense,
            card.CurrentSpeed);
    }

    private static AuctionActionResultDto Ok(string message) => new(true, message);

    private static AuctionActionResultDto Fail(string message) => new(false, message);
}