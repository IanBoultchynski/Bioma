using Bioma.Domain.Enums;

namespace Bioma.Application.DTOs;

/// <summary>
/// Carte affichée sur le Marché aux enchères (US-47, US-48).
/// </summary>
public record AuctionCardDto(
    Guid PlayerCardId,
    string CommonName,
    string ScientificName,
    string ImageUrl,
    string RarityLabel,
    int Level,
    string Stage,
    bool IsHybrid,
    int Attack,
    int Defense,
    int Speed
);

/// <summary>
/// Une annonce du Marché aux enchères, vue par le joueur connecté (US-47, US-49, US-50).
/// CurrentPrice vaut le prix de départ tant que personne n'a enchéri.
/// </summary>
public record AuctionListingDto(
    Guid Id,
    AuctionCardDto Card,
    Guid SellerPlayerId,
    string SellerUsername,
    int StartingPrice,
    int CurrentPrice,
    int MinimumNextBid,
    int BidCount,
    string? HighestBidderUsername,
    bool IsMine,
    bool IsHighestBidderMe,
    AuctionStatus Status,
    DateTimeOffset EndsAt
);

/// <summary>
/// Tout ce qu'affiche la page Marché (US-47 à US-51).
/// </summary>
public record AuctionMarketDto(
    List<AuctionListingDto> OpenListings,
    List<AuctionListingDto> MyListings,
    List<AuctionListingDto> MyBids,
    List<AuctionListingDto> History,
    int PlayerCurrency
);

/// <summary>
/// Résultat d'une action sur le Marché (mise en vente, enchère, annulation).
/// </summary>
public record AuctionActionResultDto(
    bool Success,
    string Message
);