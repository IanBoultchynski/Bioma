using Bioma.Domain.Enums;

namespace Bioma.Application.DTOs;

// ============================================================================
// ÉPIQUE 2 : CAPTURE IRL & MODE HORS-LIGNE (US-07 à US-15)
// ============================================================================
public record CapturePhotoRequestDto(
    Guid PlayerId,
    string ImageBase64,
    double? Latitude = null,
    double? Longitude = null,
    string? HintAnimal = null,
    string? ClientRequestId = null,
    bool WasSyncedFromOfflineQueue = false
);

public record CaptureCandidateDto(
    string Animal,
    string CommonName,
    string ScientificName,
    double Confidence
);

public record CapturePhotoResultDto(
    bool Success,
    string Status, // "CONFIRMED", "RETAKE_ANGLE", "UNRECOGNIZED"
    string Message,
    double Confidence,
    double AmbiguityMargin,
    string DetectedBiome,
    string DetectedBiomeLabel,
    bool IsDuplicate,
    int BonusCurrencyAwarded,
    int BonusXpAwarded,
    PlayerCardDto? CapturedCard,
    List<CaptureCandidateDto> Candidates,
    UserProfileDto? UpdatedProfile = null,
    string? ClientRequestId = null
);

public record CaptureHistoryItemDto(
    Guid Id,
    string PredictedSpecies,
    double ConfidenceScore,
    string DetectedBiomeLabel,
    bool IsRecognized,
    bool RequiresRetakeAngle,
    bool WasSyncedFromOfflineQueue,
    bool IsDuplicateReward,
    int BonusCurrencyAwarded,
    int BonusXpAwarded,
    DateTimeOffset CapturedAt
);

public record OfflineCaptureSyncResultDto(
    int TotalSubmitted,
    int ConfirmedCount,
    int RejectedOrRetakeCount,
    List<CapturePhotoResultDto> Results,
    UserProfileDto? UpdatedProfile
);

// ============================================================================
// ÉPIQUE 3 & 12 : EXPÉDITIONS DATA, GLOBE 3D & COHÉRENCE BIOME (US-16 à US-21, US-65)
// ============================================================================
public record HotspotDto(
    Guid Id,
    string Name,
    string CountryOrRegion,
    double Latitude,
    double Longitude,
    BiomeType Biome,
    string BiomeLabel,
    Season ActiveSeason,
    string ActiveSeasonLabel,
    bool IsOpenInCurrentSeason,
    int SpeciesDensityScore
);

public record ExpeditionMissionDto(
    Guid Id,
    Guid PlayerCardId,
    string CardCommonName,
    string CardImageUrl,
    BiomeType CardBiome,
    Guid HotspotId,
    string HotspotName,
    string CountryOrRegion,
    BiomeType HotspotBiome,
    string HotspotBiomeLabel,
    ExpeditionStatus Status,
    bool IsReadyToClaim,
    int RewardCurrency,
    int RewardXp,
    string? DiscoveredSpeciesName,
    string? SouvenirImageUrl,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt
);

public record ExpeditionGlobeOverviewDto(
    Season CurrentSeason,
    string CurrentSeasonLabel,
    List<HotspotDto> Hotspots,
    List<PlayerCardDto> AvailableCards,
    List<ExpeditionMissionDto> ActiveMissions,
    List<ExpeditionMissionDto> CompletedMissions
);

public record StartExpeditionRequestDto(
    Guid PlayerId,
    Guid PlayerCardId,
    Guid HotspotId,
    int DurationSeconds = 45,
    Guid? RequestId = null
);

public record ExpeditionActionResultDto(
    bool Success,
    string Message,
    ExpeditionMissionDto? Mission,
    PlayerCardDto? DiscoveredCard,
    UserProfileDto? UpdatedProfile
);

// ============================================================================
// ÉPIQUE 10 : BATAILLES 1V1 SCIENTIFIQUES & CLASSEMENT ELO (US-55 à US-60)
// ============================================================================
public record BattleOpponentDto(
    Guid PlayerId,
    string Username,
    string AvatarUrl,
    int EloRating,
    int TotalVictories,
    int TotalDefeats,
    bool IsBot,
    List<PlayerCardDto> DeckPreview
);

public record BattleRoundLogDto(
    int RoundNumber,
    string PlayerCardName,
    double PlayerWeightKg,
    int PlayerDangerScore,
    string PlayerBiomeLabel,
    bool PlayerHasBiomeBonus,
    double PlayerPowerScore,
    string OpponentCardName,
    double OpponentWeightKg,
    int OpponentDangerScore,
    string OpponentBiomeLabel,
    bool OpponentHasBiomeBonus,
    double OpponentPowerScore,
    string WinnerSide, // "PLAYER", "OPPONENT", "DRAW"
    string ScientificSummary
);

public record BattleMatchHistoryDto(
    Guid MatchId,
    string OpponentUsername,
    BiomeType ArenaBiome,
    string ArenaBiomeLabel,
    BattleOutcome Outcome,
    int EloDelta,
    string SummaryText,
    DateTimeOffset PlayedAt
);

public record BattleArenaOverviewDto(
    int PlayerElo,
    int TotalVictories,
    int TotalDefeats,
    int MaxDeckSize,
    List<PlayerCardDto> ActiveDeck,
    List<PlayerCardDto> EligibleDeckCards,
    List<BattleOpponentDto> AvailableOpponents,
    List<BattleMatchHistoryDto> MatchHistory
);

public record StartBattleRequestDto(
    Guid PlayerId,
    Guid? OpponentPlayerId = null,
    BiomeType? PreferredArenaBiome = null,
    Guid? RequestId = null
);

public record BattleMatchResultDto(
    bool Success,
    string Message,
    Guid? MatchId,
    string OpponentUsername,
    string OpponentAvatarUrl,
    BiomeType ArenaBiome,
    string ArenaBiomeLabel,
    BattleOutcome Outcome,
    int EloBefore,
    int EloAfter,
    int EloDelta,
    int RewardCurrency,
    int RewardXp,
    List<BattleRoundLogDto> Rounds,
    UserProfileDto? UpdatedProfile
);

// ============================================================================
// CONTRAT CLIENT MICROSERVICE PYTHON (VISION & CLIP)
// ============================================================================
public record AiIdentifyResponseDto(
    bool Success,
    string Status,
    string Message,
    double Confidence,
    double AmbiguityMargin,
    string? Animal,
    string? CommonName,
    string? ScientificName,
    string? Family,
    string Rarity,
    string DetectedBiome,
    double WeightKg,
    int DangerScore,
    int BaseAttack,
    int BaseDefense,
    int BaseSpeed,
    string Habitat,
    string Biology,
    string ImageUrl,
    List<CaptureCandidateDto> Candidates
);

public record AiClipFusionRequestDto(
    string ParentAName,
    string ParentAScientific,
    string ParentABiome,
    double ParentAWeightKg,
    int ParentADanger,
    string ParentBName,
    string ParentBScientific,
    string ParentBBiome,
    double ParentBWeightKg,
    int ParentBDanger,
    string HybridName,
    string HybridScientific,
    bool UseCatalystBoost,
    bool SimulateOverload,
    string RequestSeed
);

public record AiClipFusionResponseDto(
    bool Success,
    bool IsOverloaded,
    double ClipSynergyScore,
    double ClipCoherenceScore,
    double ClipStatMultiplier,
    double TotalStatMultiplier,
    string SynergyExplanation,
    string GeneratedImageUrl
);
