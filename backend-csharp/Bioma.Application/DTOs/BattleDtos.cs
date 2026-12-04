using Bioma.Domain.Enums;

namespace Bioma.Application.DTOs;

/// <summary>
/// Carte du deck actif présentée pour la préparation et la résolution d'une bataille 1v1 (US-56, US-57).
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
    string PolaroidFinish
);

/// <summary>
/// Adversaire disponible pour un duel 1v1 en ligne ou classé (US-55, US-58).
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
    bool IsOnline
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
/// Détail d'un échange/tour lors du duel tactique (US-57, US-59, US-60).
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
/// Requête pour rechercher un adversaire en ligne et lancer un duel tactique 1v1 (US-55 à US-58).
/// </summary>
public record StartBattleRequestDto(
    Guid PlayerId,
    Guid? OpponentId = null,
    BiomeType? ArenaBiome = null,
    List<Guid>? SelectedCardIds = null
);

/// <summary>
/// Résultat complet d'un duel 1v1 avec déroulé pour l'animation et impact Elo (US-57 à US-59).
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
    DateTimeOffset PlayedAt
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
/// Vue d'ensemble du module Bataille 1v1 : deck actif, adversaires en ligne, historique et classement Elo.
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
    List<BattleLeaderboardEntryDto> Leaderboard
);
