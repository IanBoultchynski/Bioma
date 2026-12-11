using Bioma.Domain.Enums;

namespace Bioma.Application.DTOs;

/// <summary>
/// Une ligne de progression de collection (un biome ou une rareté) :
/// espèces possédées sur le total du catalogue, et espèces bloquées débloquées par expédition.
/// </summary>
public record CollectionProgressRowDto(
    string Key,
    string Label,
    int Owned,
    int Total,
    int LockedTotal = 0,
    int Unlocked = 0
);

/// <summary>
/// Espèce bloquée qu'une expédition a débloquée pour les tirages.
/// </summary>
public record UnlockedSpeciesDto(
    Guid SpeciesCardId,
    string CommonName,
    string ScientificName,
    string ImageUrl,
    CardRarity Rarity,
    string RarityLabel,
    string BiomeLabel,
    string HotspotName,
    DateTimeOffset UnlockedAt,
    bool Owned
);

/// <summary>
/// Une expédition terminée, pour l'historique du profil.
/// </summary>
public record ExpeditionHistoryItemDto(
    Guid MissionId,
    string CardCommonName,
    string CardImageUrl,
    string HotspotName,
    string HotspotBiomeLabel,
    ExpeditionStatus Status,
    string StatusLabel,
    int RewardCurrency,
    int RewardXp,
    string? UnlockedSpeciesName,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt
);

/// <summary>
/// Progression de collection, espèces débloquées et historique d'expéditions d'un joueur.
/// </summary>
public record ProfileInsightsDto(
    int CatalogueSpecies,
    int OwnedSpecies,
    int LockedSpecies,
    int UnlockedSpecies,
    int ExpeditionsSucceeded,
    int ExpeditionsFinished,
    List<CollectionProgressRowDto> ByBiome,
    List<CollectionProgressRowDto> ByRarity,
    List<UnlockedSpeciesDto> UnlockedSpeciesList,
    List<ExpeditionHistoryItemDto> RecentExpeditions
);

/// <summary>
/// Profil d'un ami en lecture seule. Ne contient jamais l'adresse e-mail.
/// </summary>
public record PublicProfileDto(
    Guid PlayerId,
    string Username,
    string AvatarUrl,
    int Level,
    int EloRating,
    DateTimeOffset CreatedAt,
    int TotalCards,
    int UniqueSpecies,
    int Victories,
    int Defeats,
    double WinRatePercent,
    List<PlayerCardDto> TopCards,
    ProfileInsightsDto Insights
);

public record PublicProfileResultDto(
    bool Success,
    string Message,
    PublicProfileDto? Profile
);
