using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;

namespace Bioma.Application.Interfaces;

// ============================================================================
// CONTRATS D'APPLICATION POUR LES 13 ÉPIQUES (US-01 à US-66)
// ============================================================================

/// <summary>
/// Client HTTP vers le microservice Python IA (TukeCS/animal-classifier, CLIP &amp; DBSCAN).
/// </summary>
public interface IPythonAiClient
{
    Task<AiIdentifyResponseDto> IdentifyAnimalAsync(string imageBase64, double? latitude, double? longitude, string? hintAnimal, CancellationToken ct = default);
    Task<AiClipFusionResponseDto> ComputeClipFusionAsync(AiClipFusionRequestDto request, CancellationToken ct = default);
    string BuildBiomeExpeditionSvg(string speciesName, string scientificName, BiomeType biome, string hotspotName, Season season);
}

/// <summary>
/// Service d'envoi d'e-mails transactionnels (ex. réinitialisation de mot de passe).
/// </summary>
public interface IEmailSender
{
    bool IsConfigured { get; }
    Task<bool> SendPasswordResetEmailAsync(
        string toEmail,
        string username,
        string verificationCode,
        string resetUrl,
        int expiresInMinutes,
        CancellationToken ct = default);
}

/// <summary>
/// Épique 1 : Utilisateurs &amp; Profil (US-01 à US-06) + Progression (US-32 à US-36) + Paramètres (US-66).
/// </summary>
public interface IUserProfileService
{
    Task<AuthResponseDto> RegisterAsync(RegisterUserRequestDto request, CancellationToken ct = default);
    Task<AuthResponseDto> LoginAsync(LoginRequestDto request, CancellationToken ct = default);
    Task<PasswordResetActionResultDto> RequestPasswordResetAsync(ForgotPasswordRequestDto request, CancellationToken ct = default);
    Task<PasswordResetActionResultDto> VerifyPasswordResetAsync(VerifyPasswordResetRequestDto request, CancellationToken ct = default);
    Task<PasswordResetActionResultDto> ResetPasswordAsync(ResetPasswordRequestDto request, CancellationToken ct = default);
    Task<List<UserProfileSummaryDto>> GetAllProfilesAsync(CancellationToken ct = default);
    Task<UserProfileDto?> GetProfileWithInventoryAsync(Guid playerId, CancellationToken ct = default);
    Task<PlayerGlobalStatsDto?> GetGlobalStatsAsync(Guid playerId, CancellationToken ct = default);
    Task<UserProfileDto?> UpdateAvatarAsync(Guid playerId, string newAvatarUrl, CancellationToken ct = default);
    Task<UserProfileDto?> ToggleCardInActiveDeckAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default);
    Task<UserProfileDto?> SetActiveDeckAsync(Guid playerId, IReadOnlyList<Guid> playerCardIds, CancellationToken ct = default);
    Task<PlayerDecksStateDto> GetPlayerDecksAsync(Guid playerId, CancellationToken ct = default);
    Task<(PlayerDecksStateDto Decks, UserProfileDto? Profile)> SavePlayerDecksAsync(Guid playerId, int activeDeckIndex, List<PlayerDeckSlotDto> decks, CancellationToken ct = default);
    Task<UserProfileDto?> UpdatePushNotificationsAsync(Guid playerId, bool enabled, CancellationToken ct = default);
    Task<CardCareResultDto> GiveDailyCareAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default);
    Task<CardCareResultDto> WakeUpRestedCardAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default);
    Task<(bool Success, string Message)> DeleteAccountAsync(Guid playerId, string password, CancellationToken ct = default);
}

/// <summary>
/// Épique 2 : Capture IRL &amp; Reconnaissance d'image via TukeCS/animal-classifier (US-07 à US-15).
/// </summary>
public interface ICaptureIrlService
{
    Task<CapturePhotoResultDto> IdentifyAndCaptureAsync(CapturePhotoRequestDto request, CancellationToken ct = default);
    Task<OfflineCaptureSyncResultDto> SyncOfflineCapturesAsync(Guid playerId, List<CapturePhotoRequestDto> queuedCaptures, CancellationToken ct = default);
    Task<List<CaptureHistoryItemDto>> GetCaptureHistoryAsync(Guid playerId, CancellationToken ct = default);
}

/// <summary>
/// Épique 3 : Expéditions Data &amp; Globe 3D (US-16 à US-21, US-65).
/// </summary>
public interface IExpeditionService
{
    Task<ExpeditionGlobeOverviewDto> GetGlobeOverviewAsync(Guid playerId, CancellationToken ct = default);
    Task<ExpeditionActionResultDto> StartExpeditionAsync(StartExpeditionRequestDto request, CancellationToken ct = default);
    Task<ExpeditionActionResultDto> ClaimExpeditionAsync(Guid playerId, Guid missionId, Guid? requestId = null, CancellationToken ct = default);
    Task<ExpeditionActionResultDto> CancelExpeditionAsync(Guid playerId, Guid missionId, Guid? requestId = null, CancellationToken ct = default);
}

/// <summary>
/// Épique 4 : Quiz Chronométré (US-22 à US-26).
/// </summary>
public interface IQuizService
{
    Task ResetDemoAsync(Guid playerId, CancellationToken ct = default);
    Task<QuizDailyStatusDto> GetDailyStatusAsync(Guid playerId, CancellationToken ct = default);
    Task<QuizQuestionViewDto?> StartRandomCatalogueQuestionAsync(Guid playerId, CancellationToken ct = default);
    Task<QuizAnswerResultDto> SubmitAnswerAsync(SubmitQuizAnswerDto request, CancellationToken ct = default);
}

/// <summary>
/// Épique 5 : Tirage / Gacha (US-27 à US-31).
/// </summary>
public interface IGachaService
{
    Task<GachaBannerDto> GetBannerAsync(Guid playerId, CancellationToken ct = default, string? packCode = null);
    Task<GachaPullResultDto> PullAsync(Guid playerId, int count, CancellationToken ct = default, Guid? requestId = null, string? packCode = null);
    Task<GachaPullResultDto> PullFreeAsync(Guid playerId, int count = 1, CancellationToken ct = default, Guid? requestId = null, string? packCode = null);
}

/// <summary>
/// Épique 6 : Progression &amp; Évolution (US-32 à US-36).
/// </summary>
public interface IProgressionService
{
    bool GrantCardExperience(PlayerCard card, int xpGain);
}

/// <summary>
/// Épique 7 : Le Laboratoire &amp; Fusion Hybride guidée par CLIP (US-37 à US-46).
/// </summary>
public interface ILaboratoryService
{
    Task<LaboratoryOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);
    Task<LaboratoryFusionResultDto> FuseCardsAsync(LaboratoryFusionRequestDto request, CancellationToken ct = default);
}

/// <summary>
/// Épique 8 : Marché aux Enchères en Temps Réel (US-47 à US-51).
/// </summary>
public interface IAuctionMarketService
{
    /// <summary>US-47 &amp; US-49 : annonces ouvertes, mes ventes, mes enchères et historique, avec prix et date de fin (clôture les ventes terminées au passage).</summary>
    Task<AuctionMarketDto> GetMarketAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-48 : cartes que le joueur peut mettre en vente (doublons et hybrides disponibles).</summary>
    Task<List<AuctionCardDto>> GetSellableCardsAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-48 : mettre une carte aux enchères avec un prix de départ et une durée.</summary>
    Task<AuctionActionResultDto> CreateListingAsync(Guid playerId, Guid playerCardId, int startingPrice, int durationMinutes, CancellationToken ct = default);

    /// <summary>US-48 : annuler sa vente tant que personne n'a enchéri.</summary>
    Task<AuctionActionResultDto> CancelListingAsync(Guid playerId, Guid listingId, CancellationToken ct = default);

    /// <summary>US-50 &amp; US-51 : surenchérir (crédits mis de côté) et rembourser immédiatement le précédent meilleur enchérisseur.</summary>
    Task<AuctionActionResultDto> PlaceBidAsync(Guid playerId, Guid listingId, int amount, CancellationToken ct = default);

    /// <summary>Clôture les ventes terminées : carte au gagnant et crédits au vendeur, ou retour de la carte au vendeur.</summary>
    Task<int> SettleExpiredAsync(CancellationToken ct = default);
}

/// <summary>
/// Épique 9 : Social &amp; Échanges (US-52 à US-54).
/// </summary>
public interface ISocialTradeService
{
    Task<SocialNotificationSummaryDto> GetNotificationSummaryAsync(Guid playerId, DateTimeOffset? giftsSeenUntil, CancellationToken ct = default);
    Task<SocialOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);
    Task<List<PlayerSuggestionDto>> SearchPlayersAsync(Guid playerId, string query, int limit = 6, CancellationToken ct = default);
    Task<SocialActionResultDto> SendFriendRequestAsync(Guid playerId, string username, CancellationToken ct = default);
    Task<SocialActionResultDto> RespondToFriendRequestAsync(Guid playerId, Guid friendshipId, bool accept, CancellationToken ct = default);
    Task<SocialActionResultDto> RemoveFriendAsync(Guid playerId, Guid otherPlayerId, CancellationToken ct = default);
    Task<List<TradeCardDto>> GetTradeableCardsAsync(Guid viewerId, Guid ownerId, CancellationToken ct = default);
    Task<SocialActionResultDto> ProposeTradeAsync(Guid playerId, Guid friendId, Guid offeredPlayerCardId, Guid requestedPlayerCardId, CancellationToken ct = default);
    Task<SocialActionResultDto> RespondToTradeAsync(Guid playerId, Guid tradeOfferId, bool accept, CancellationToken ct = default, Guid? requestId = null);
    Task<SocialActionResultDto> CancelTradeAsync(Guid playerId, Guid tradeOfferId, CancellationToken ct = default);
    Task<SocialActionResultDto> SendGiftAsync(Guid playerId, Guid friendId, Guid playerCardId, CancellationToken ct = default, Guid? requestId = null);
}

/// <summary>
/// Épique 10 : Batailles 1v1 Scientifiques PV tour par tour, présence en ligne, IA d'entraînement &amp; Classement Elo (US-55 à US-60).
/// </summary>
public interface IBattleService
{
    Task HeartbeatOnlineAsync(Guid playerId, CancellationToken ct = default);
    Task<BattleOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);
    Task<List<BattleOpponentDto>> SearchOpponentsAsync(Guid playerId, string? query = null, int limit = 10, CancellationToken ct = default);
    Task<BattleResultDto> StartBattleAsync(StartBattleRequestDto request, CancellationToken ct = default);
    Task<BiomeDuelSetupDto> PrepareBiomeDuelAsync(Guid playerId, Guid? opponentId = null, CancellationToken ct = default);
    Task<BattleResultDto> ResolveBiomeDuelAsync(ResolveBiomeDuelRequestDto request, CancellationToken ct = default);
    Task<List<BattleHistoryItemDto>> GetMatchHistoryAsync(Guid playerId, int limit = 20, CancellationToken ct = default);
    Task<List<BattleLeaderboardEntryDto>> GetLeaderboardAsync(Guid? currentPlayerId = null, int limit = 20, CancellationToken ct = default);
}

/// <summary>
/// Épique 11 : Vitrine 3D / Terrarium Virtuel (US-61 à US-63).
/// </summary>
public interface IShowcase3DService
{
    Task<PlayerBiomesOverviewDto> GetPlayerBiomesOverviewAsync(Guid playerId, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> CreateBiomeAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> SetActiveBiomeAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> DeleteBiomeAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);
    Task<ShowcaseViewDto?> GetPlayerShowcaseAsync(Guid playerId, BiomeType? selectedBiome = null, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> PlaceCardOnPedestalAsync(Guid playerId, BiomeType biome, int localSlotIndex, Guid playerCardId, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> RemoveCardFromPedestalAsync(Guid playerId, BiomeType biome, int localSlotIndex, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> UpdatePedestalPositionAsync(Guid playerId, BiomeType biome, int localSlotIndex, double posX, double posY, double posZ, CancellationToken ct = default);
    Task<ShowcaseActionResultDto> ResetPedestalPositionsAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);
}
