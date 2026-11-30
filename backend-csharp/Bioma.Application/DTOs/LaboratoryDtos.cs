namespace Bioma.Application.DTOs;

/// <summary>
/// Vue d'ensemble du Laboratoire pour un joueur (US-37 à US-46).
/// </summary>
public record LaboratoryOverviewDto(
    int VirtualCurrency,
    int Energy,
    int BaseCostCurrency,
    int CatalystExtraCostCurrency,
    List<PlayerCardDto> EligibleAdultCards,
    List<LaboratoryFusionHistoryDto> RecentFusions
);

/// <summary>
/// Requête de fusion de deux cartes adultes (US-38 à US-42).
/// </summary>
public record LaboratoryFusionRequestDto(
    Guid PlayerId,
    Guid ParentCardAId,
    Guid ParentCardBId,
    bool UseCatalystBoost,
    bool SimulateOverload = false
);

/// <summary>
/// Historique d'une fusion effectuée au Laboratoire.
/// </summary>
public record LaboratoryFusionHistoryDto(
    Guid Id,
    string HybridName,
    bool UsedCatalystBoost,
    int CurrencySpent,
    bool RefundedOnOverload,
    DateTimeOffset CreatedAt
);

/// <summary>
/// Résultat d'une tentative de fusion au Laboratoire (US-42, US-44, US-45, US-46).
/// </summary>
public record LaboratoryFusionResultDto(
    bool Success,
    bool RefundedOnOverload,
    string Message,
    PlayerCardDto? HybridCard,
    UserProfileDto? UpdatedProfile
);
