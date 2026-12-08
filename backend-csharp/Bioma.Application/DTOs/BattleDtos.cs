using Bioma.Domain.Enums;

namespace Bioma.Application.DTOs;

/// <summary>
/// Carte du deck actif ou de l'inventaire présentée pour la préparation et la résolution d'une bataille 1v1 (US-56, US-57).
/// </summary>
public record BattleDeckCardDto(
    Guid PlayerCardId,
    Guid SpeciesCardId,
    string CommonName,
    string ScientificName,
    string ImageUrl,
    string Rarity,
    string RarityLabel,
    BiomeType Biome,
    string BiomeLabel,
    string Stage,
    int Level,
    int CurrentAttack,
    int CurrentDefense,
    int CurrentSpeed,
    double WeightKg,
    int DangerScore,
    string PolaroidFinish,
    bool IsInActiveDeck = true
);

/// <summary>
/// Adversaire disponible pour un duel 1v1 en ligne, classé ou IA d'entraînement (US-55, US-58).
/// </summary>
public record BattleOpponentDto(
    Guid PlayerId,
    string Username,
    string AvatarUrl,
    int Level,
    int EloRating,
    int TotalVictories,
    int TotalDefeats,
    int ActiveDeckCount,
    List<string> ActiveDeckPreviewNames,
    bool IsFriend,
    bool IsOnline,
    bool IsBot = false
);

/// <summary>
/// Entrée du classement Elo des joueurs (US-58).
/// </summary>
public record BattleLeaderboardEntryDto(
    int Rank,
    Guid PlayerId,
    string Username,
    string AvatarUrl,
    int Level,
    int EloRating,
    int TotalVictories,
    int TotalDefeats,
    double WinRatePercent,
    bool IsCurrentPlayer
);

/// <summary>
/// Détail d'un échange/tour lors du duel tactique PV tour par tour (US-57, US-59, US-60).
/// </summary>
public record BattleRoundLogDto(
    int RoundNumber,
    string AttackerSide,
    string AttackerName,
    string DefenderName,
    string ActionLabel,
    int DamageDealt,
    int RemainingHpAfter,
    bool BiomeBonusApplied,
    bool WeightAdvantageApplied,
    bool DangerCritical,
    string Narrative
);

/// <summary>
/// Résumé d'un des deux joueurs engagés dans un match 1v1 (US-57, US-58, US-59).
/// </summary>
public record BattleCombatantSummaryDto(
    string Side,
    Guid PlayerId,
    string Username,
    string AvatarUrl,
    int EloBefore,
    int EloAfter,
    int EloDelta,
    List<BattleDeckCardDto> Cards,
    int EffectivePower,
    int BiomeMatchesCount,
    double AverageDangerScore,
    double TotalWeightKg
);

/// <summary>
/// Requête idempotente pour lancer un duel tactique 1v1 (US-55 à US-58).
/// </summary>
public record StartBattleRequestDto(
    Guid PlayerId,
    Guid? OpponentId = null,
    BiomeType? ArenaBiome = null,
    List<Guid>? SelectedCardIds = null,
    Guid? RequestId = null
);

/// <summary>
/// Résultat complet d'un duel 1v1 avec déroulé tour par tour, impact Elo et récompenses (US-57 à US-59).
/// </summary>
public record BattleResultDto(
    bool Success,
    string Message,
    Guid? MatchId,
    BiomeType ArenaBiome,
    string ArenaBiomeLabel,
    BattleOutcome Outcome,
    BattleCombatantSummaryDto? PlayerSide,
    BattleCombatantSummaryDto? OpponentSide,
    List<BattleRoundLogDto> Rounds,
    string ScientificSummary,
    DateTimeOffset PlayedAt,
    int RewardCurrency = 0,
    int RewardXp = 0
);

/// <summary>
/// Élément de l'historique des matchs du joueur (US-60).
/// </summary>
public record BattleHistoryItemDto(
    Guid MatchId,
    DateTimeOffset PlayedAt,
    Guid OpponentId,
    string OpponentUsername,
    string OpponentAvatarUrl,
    BiomeType ArenaBiome,
    string ArenaBiomeLabel,
    BattleOutcome Outcome,
    int EloDelta,
    string SummaryText,
    string ScientificSummary,
    List<string> PlayerCardNames,
    List<string> OpponentCardNames,
    List<BattleRoundLogDto> Rounds
);

/// <summary>
/// Vue d'ensemble du module Bataille 1v1 : deck actif, inventaire disponible, adversaires, historique et classement Elo.
/// </summary>
public record BattleOverviewDto(
    Guid PlayerId,
    string Username,
    int EloRating,
    int TotalVictories,
    int TotalDefeats,
    double WinRatePercent,
    List<BattleDeckCardDto> ActiveDeck,
    List<BattleOpponentDto> OnlineOpponents,
    List<BattleHistoryItemDto> History,
    List<BattleLeaderboardEntryDto> Leaderboard,
    List<BattleDeckCardDto>? EligibleInventoryCards = null
);

/// <summary>
/// Un des 3 terrains (Biomes) d'un Duel sur 3 Biomes (style Marvel Snap), avec sa règle spéciale.
/// </summary>
public record BiomeDuelLaneDto(
    int LaneIndex,
    BiomeType Biome,
    string BiomeLabel,
    string RuleKey,
    string RuleTitle,
    string RuleDescription
);

/// <summary>
/// Configuration initiale d'un Duel sur 3 Biomes : 3 terrains tirés + mains des 2 joueurs.
/// </summary>
public record BiomeDuelSetupDto(
    bool Success,
    string Message,
    Guid OpponentId,
    string OpponentUsername,
    string OpponentAvatarUrl,
    int OpponentElo,
    bool IsBot,
    List<BiomeDuelLaneDto> Lanes,
    List<BattleDeckCardDto> PlayerCards,
    List<BattleDeckCardDto> OpponentCards
);

/// <summary>
/// Placement d'une carte sur l'un des 3 biomes pendant un tour.
/// </summary>
public record BiomeDuelPlacementDto(
    int TurnNumber,
    int LaneIndex,
    Guid CardId
);

/// <summary>
/// Requête de résolution et persistance côté serveur d'un Duel sur 3 Biomes terminé.
/// </summary>
public record ResolveBiomeDuelRequestDto(
    Guid PlayerId,
    Guid? OpponentId,
    bool IsBot,
    List<BiomeDuelLaneDto> Lanes,
    List<BiomeDuelPlacementDto> PlayerPlacements,
    List<BiomeDuelPlacementDto> OpponentPlacements,
    List<BattleDeckCardDto>? BotOpponentCards = null
);
