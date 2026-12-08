namespace Bioma.Application.DTOs;

/// <summary>
/// US-02 : Requête de création d'un profil utilisateur avec identité unique.
/// </summary>
public record RegisterUserRequestDto(
    string Username,
    string Email,
    string Password,
    string? AvatarUrl = null
);

/// <summary>
/// US-01 : Requête de connexion sécurisée d'un joueur.
/// </summary>
public record LoginRequestDto(
    string UsernameOrEmail,
    string Password
);

/// <summary>
/// Demande de réinitialisation de mot de passe par e-mail.
/// </summary>
public record ForgotPasswordRequestDto(
    string Email,
    string? ResetBaseUrl = null
);

/// <summary>
/// Validation d'un code à 6 chiffres ou d'un jeton de lien reçu par e-mail.
/// </summary>
public record VerifyPasswordResetRequestDto(
    string? Email,
    string? Code,
    string? Token
);

/// <summary>
/// Réinitialisation effective du mot de passe après validation par e-mail.
/// </summary>
public record ResetPasswordRequestDto(
    string? Email,
    string? Code,
    string? Token,
    string NewPassword,
    string ConfirmPassword
);

/// <summary>
/// Résultat d'une étape du flux de réinitialisation de mot de passe.
/// </summary>
public record PasswordResetActionResultDto(
    bool Success,
    string Message,
    int RetryAfterSeconds = 0
);

/// <summary>
/// US-05 : Requête de modification de l'avatar de profil.
/// </summary>
public record UpdateAvatarRequestDto(
    string AvatarUrl
);

/// <summary>
/// US-03 : Carte possédée par un joueur dans son inventaire ou son deck actif.
/// </summary>
public record PlayerCardDto(
    Guid Id,
    Guid SpeciesCardId,
    string CommonName,
    string ScientificName,
    string Family,
    string Rarity,
    string Biome,
    string ImageUrl,
    string? CustomNickname,
    int Level,
    int ExperiencePoints,
    string Stage,
    string State,
    bool IsInActiveDeck,
    int CurrentAttack,
    int CurrentDefense,
    int CurrentSpeed,
    double WeightKg,
    string PolaroidFinish,
    string ObtainedVia,
    DateTimeOffset AcquiredAt,
    string RarityLabel = "Commune",
    long NaturalOccurrencesCount = 0,
    double DropRatePercent = 60.0,
    string BiomeLabel = "Forêt de Sapins (Taïga)",
    string ObservationSource = "Estimation",
    DateTimeOffset? LastDailyCareAt = null,
    string BiologicalDescription = "",
    string HabitatDescription = "",
    DateTimeOffset? RestUntil = null,
    int DangerScore = 25
);

/// <summary>
/// Résultat d'une action de progression ou de soin quotidien sur une carte (US-32 à US-36).
/// </summary>
public record CardCareResultDto(
    bool Success,
    string Message,
    bool EvolvedToAdult,
    UserProfileDto? Profile
);

/// <summary>
/// US-06 : Statistiques globales d'un joueur (nombre de cartes, victoires, progression).
/// </summary>
public record PlayerGlobalStatsDto(
    int TotalCardsOwned,
    int UniqueSpeciesCount,
    int ActiveDeckCount,
    int AdultCardsCount,
    int TotalVictories,
    int TotalDefeats,
    double WinRatePercent,
    int EloRating,
    int Level,
    int ExperiencePoints,
    int VirtualCurrency,
    int Energy,
    DateTimeOffset LastCloudSyncAt
);

/// <summary>
/// Résumé léger d'un profil utilisateur (pour sélection ou liste).
/// </summary>
public record UserProfileSummaryDto(
    Guid Id,
    string Username,
    string Email,
    string AvatarUrl,
    int Level,
    int VirtualCurrency,
    int TotalCards,
    int TotalVictories
);

/// <summary>
/// Profil complet du joueur incluant statistiques globales (US-06), deck actif et inventaire (US-03).
/// </summary>
public record UserProfileDto(
    Guid Id,
    string Username,
    string Email,
    string AvatarUrl,
    bool PushNotificationsEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastCloudSyncAt,
    PlayerGlobalStatsDto Stats,
    List<PlayerCardDto> ActiveDeck,
    List<PlayerCardDto> Inventory
);

/// <summary>
/// Réponse d'authentification (US-01, US-02).
/// </summary>
public record AuthResponseDto(
    bool Success,
    string Message,
    string? AuthToken,
    UserProfileDto? Profile
);

/// <summary>
/// Un deck nommé composé de 8 emplacements fixes (null = emplacement vide/trou).
/// </summary>
public record PlayerDeckSlotDto(
    int Index,
    string Name,
    List<Guid?> CardIds
);

/// <summary>
/// État des 8 decks nommables d'un joueur et index du deck actif (0 à 7).
/// </summary>
public record PlayerDecksStateDto(
    int ActiveDeckIndex,
    List<PlayerDeckSlotDto> Decks
);
