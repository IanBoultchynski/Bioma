using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;

namespace Bioma.Application.Interfaces;

// ============================================================================
// CONTRATS D'APPLICATION POUR LES 13 ÉPIQUES (US-01 à US-66)
// ============================================================================

/// <summary>
/// Épique 1 : Utilisateurs & Profil (US-01 à US-06) + Paramètres (US-66).
/// </summary>
public interface IUserProfileService
{
    /// <summary>US-02 : Créer un profil utilisateur avec une identité unique dans le jeu.</summary>
    Task<AuthResponseDto> RegisterAsync(RegisterUserRequestDto request, CancellationToken ct = default);

    /// <summary>US-01 : Se connecter de manière sécurisée afin de protéger son compte et ses cartes.</summary>
    Task<AuthResponseDto> LoginAsync(LoginRequestDto request, CancellationToken ct = default);

    /// <summary>Liste des profils existants.</summary>
    Task<List<UserProfileSummaryDto>> GetAllProfilesAsync(CancellationToken ct = default);

    /// <summary>US-03 & US-06 : Consulter son profil complet, son deck actif, son inventaire et ses statistiques globales.</summary>
    Task<UserProfileDto?> GetProfileWithInventoryAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-06 : Consulter ses statistiques globales (nombre de cartes, victoires) afin de suivre sa progression globale.</summary>
    Task<PlayerGlobalStatsDto?> GetGlobalStatsAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-05 : Modifier son avatar de profil afin de personnaliser son compte.</summary>
    Task<UserProfileDto?> UpdateAvatarAsync(Guid playerId, string newAvatarUrl, CancellationToken ct = default);

    /// <summary>US-66 : activer ou désactiver les notifications afin de ne pas être dérangé.</summary>

    /// <summary>US-03 : Basculer une carte de l'inventaire dans ou hors du deck actif.</summary>
    Task<UserProfileDto?> ToggleCardInActiveDeckAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default);

    /// <summary>US-66 : Activer ou désactiver les notifications push du joueur.</summary>
    Task<UserProfileDto?> UpdatePushNotificationsAsync(Guid playerId, bool enabled, CancellationToken ct = default);

    /// <summary>US-32 à US-36 : Soin quotidien (+XP), évolution Juvénile → Adulte, boost stats et finition Polaroïd.</summary>
    Task<CardCareResultDto> GiveDailyCareAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default);

}

/// <summary>
/// Épique 2 : Capture IRL & Reconnaissance d'image via animal_id.py (US-07 à US-15).
/// </summary>
public interface ICaptureIrlService
{
    // US-07 : Ouverture du module Instantané (caméra)
    // US-08 : Enregistrement GPS et association au biome réel
    // US-09 : Identification automatique via CLIP (animal_id.py) et déblocage de carte
    // US-10 : Alerte si non reconnu (flou / luminosité insuffisante)
    // US-11 : Invitation à reprendre sous un meilleur angle en cas d'hésitation (seuil CLIP)
    // US-12 : Récupération des vraies statistiques scientifiques (poids, habitat)
    // US-13 : Retour pour l'animation d'impression style Polaroïd
    // US-14 : Attribution de monnaie virtuelle / XP si doublon photographié
    // US-15 : File d'attente hors-ligne et synchronisation différée
}

/// <summary>
/// Épique 3 : Expéditions Data & Globe 3D (US-16 à US-21, US-65).
/// </summary>
public interface IExpeditionService
{
    // US-16 : Données pour le globe 3D interactif
    // US-17 : Zones lumineuses (hotspots) de concentration d'espèces
    // US-18 : Envoi de cartes animales en expédition
    // US-19 : Vérification des saisons réelles d'apparition
    // US-20 : Résolution d'expédition, notification succès/échec et récompenses
    // US-21 : Annulation d'une expédition en cours pour récupérer l'animal
    // US-65 : Cohérence environnementale des visuels d'expédition avec le biome
}

/// <summary>
/// Épique 4 : Quiz Chronométré (US-22 à US-26).
/// </summary>
public interface IQuizService
{
    Task ResetDemoAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>Consulte l'état du quiz quotidien (1 session de 3 questions aléatoires par jour) et l'historique du joueur.</summary>
    Task<QuizDailyStatusDto> GetDailyStatusAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-22 &amp; US-23 : Génère une question aléatoire portant uniquement sur les cartes du catalogue et démarre le chronomètre serveur.</summary>
    Task<QuizQuestionViewDto?> StartRandomCatalogueQuestionAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-23, US-24, US-25 &amp; US-26 : Vérifie le temps côté serveur, valide la réponse et attribue monnaie + XP (ou échec si temps dépassé).</summary>
    Task<QuizAnswerResultDto> SubmitAnswerAsync(SubmitQuizAnswerDto request, CancellationToken ct = default);


}

/// <summary>
/// Épique 5 : Tirage / Gacha (US-27 à US-31).
/// </summary>
public interface IGachaService
{
    // US-27, US-28, US-30, US-31 : prix, solde et probabilités affichés avant de tirer
    Task<GachaBannerDto> GetBannerAsync(Guid playerId, CancellationToken ct = default);

    // US-27 à US-31 : tirage ×1 ou ×10, débit de la monnaie, ajout à l'inventaire
    Task<GachaPullResultDto> PullAsync(Guid playerId, int count, CancellationToken ct = default, Guid? requestId = null);

    // Système de tirage gratuit rechargeable (stock max 10, +1 carte toutes les 10 minutes)
    Task<GachaPullResultDto> PullFreeAsync(Guid playerId, int count = 1, CancellationToken ct = default, Guid? requestId = null);

}

/// <summary>
/// Épique 6 : Progression & Évolution (US-32 à US-36).
/// </summary>
public interface IProgressionService
{
    // US-32 : Gain d'XP des animaux via quiz et expéditions
    // US-33 : Évolution du stade Juvénile vers Adulte au seuil d'XP
    // US-34 : Amélioration des statistiques de combat après évolution
    // US-35 : Déblocage de la finition visuelle distincte du cadre Polaroïd
    // US-36 : Soins virtuels quotidiens (+bonus d'XP)
}

/// <summary>
/// Épique 7 : Le Laboratoire & Fusion Hybride (US-37 à US-46).
/// </summary>
public interface ILaboratoryService
{
    /// <summary>US-37 &amp; US-38 : Récupère les cartes Adultes éligibles et l'historique du Laboratoire.</summary>
    Task<LaboratoryOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-38 à US-46 : Fusionne deux cartes Adultes distinctes en une créature hybride.</summary>
    Task<LaboratoryFusionResultDto> FuseCardsAsync(LaboratoryFusionRequestDto request, CancellationToken ct = default);
}

/// <summary>
/// Épique 8 : Marché aux Enchères en Temps Réel (US-47 à US-51).
/// </summary>
public interface IAuctionMarketService
{
    // US-47 : Consultation de l'hôtel des ventes
    // US-48 : Mise aux enchères des doublons ou hybrides
    // US-49 : Flux temps réel (prix et temps restant)
    // US-50 : Placement d'une surenchère
    // US-51 : Remboursement immédiat du précédent enchérisseur
}

/// <summary>
/// Épique 9 : Social & Échanges (US-52 à US-54).
/// </summary>
public interface ISocialTradeService
{
    /// <summary>US-52 à US-54 : compteurs de la pastille du menu (demandes, échanges et nouveaux cadeaux reçus).</summary>
    Task<SocialNotificationSummaryDto> GetNotificationSummaryAsync(Guid playerId, DateTimeOffset? giftsSeenUntil, CancellationToken ct = default);

    /// <summary>US-52 à US-54 : amis, demandes en attente, échanges reçus/envoyés et historique.</summary>
    Task<SocialOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-52 : proposer des joueurs dont le pseudo contient le texte tapé (jamais par e-mail).</summary>
    Task<List<PlayerSuggestionDto>> SearchPlayersAsync(Guid playerId, string query, int limit = 6, CancellationToken ct = default);

    /// <summary>US-52 : envoyer une demande d'ami par pseudo.</summary>
    Task<SocialActionResultDto> SendFriendRequestAsync(Guid playerId, string username, CancellationToken ct = default);
    /// <summary>US-52 : accepter ou refuser une demande d'ami reçue.</summary>
    Task<SocialActionResultDto> RespondToFriendRequestAsync(Guid playerId, Guid friendshipId, bool accept, CancellationToken ct = default);

    /// <summary>US-52 : retirer un ami ou annuler une demande envoyée.</summary>
    Task<SocialActionResultDto> RemoveFriendAsync(Guid playerId, Guid otherPlayerId, CancellationToken ct = default);

    /// <summary>US-53 & US-54 : cartes disponibles d'un joueur (soi-même ou un ami).</summary>
    Task<List<TradeCardDto>> GetTradeableCardsAsync(Guid viewerId, Guid ownerId, CancellationToken ct = default);

    /// <summary>US-53 : proposer un échange d'une carte contre une carte à un ami.</summary>
    Task<SocialActionResultDto> ProposeTradeAsync(Guid playerId, Guid friendId, Guid offeredPlayerCardId, Guid requestedPlayerCardId, CancellationToken ct = default);

    /// <summary>US-53 : accepter (avec revérification complète) ou refuser un échange reçu.</summary>
    Task<SocialActionResultDto> RespondToTradeAsync(Guid playerId, Guid tradeOfferId, bool accept, CancellationToken ct = default);

    /// <summary>US-53 : annuler une proposition d'échange envoyée.</summary>
    Task<SocialActionResultDto> CancelTradeAsync(Guid playerId, Guid tradeOfferId, CancellationToken ct = default);

    /// <summary>US-54 : offrir directement une carte à un ami.</summary>
    Task<SocialActionResultDto> SendGiftAsync(Guid playerId, Guid friendId, Guid playerCardId, CancellationToken ct = default);
}

/// <summary>
/// Épique 10 : Batailles 1v1 (US-55 à US-60).
/// </summary>
public interface IBattleService
{
    /// <summary>US-55, US-58, US-60 : Charge le deck actif, les adversaires en ligne, l'historique et le classement Elo.</summary>
    Task<BattleOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-55 : Signale la présence en ligne du joueur pour le matchmaking 1v1.</summary>
    Task HeartbeatOnlineAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-55 : Recherche des adversaires en ligne ou classés par pseudo (sans exposer d'e-mail).</summary>
    Task<List<BattleOpponentDto>> SearchOpponentsAsync(Guid playerId, string? query = null, int limit = 10, CancellationToken ct = default);

    /// <summary>US-55 à US-59 : Matchmaking et résolution tactique 1v1 (poids, dangerosité, biome) avec mise à jour Elo.</summary>
    Task<BattleResultDto> StartBattleAsync(StartBattleRequestDto request, CancellationToken ct = default);

    /// <summary>US-60 : Consulte l'historique des précédents matchs du joueur.</summary>
    Task<List<BattleHistoryItemDto>> GetMatchHistoryAsync(Guid playerId, int limit = 20, CancellationToken ct = default);

    /// <summary>US-58 : Consulte le classement Elo des joueurs.</summary>
    Task<List<BattleLeaderboardEntryDto>> GetLeaderboardAsync(Guid? currentPlayerId = null, int limit = 20, CancellationToken ct = default);
}

/// <summary>
/// Épique 11 : Vitrine 3D / Terrarium Virtuel (US-61 à US-63).
/// </summary>
public interface IShowcase3DService
{
    /// <summary>US-61 : Liste les biomes créés par le joueur (vide au départ) ainsi que les biomes disponibles à créer.</summary>
    Task<PlayerBiomesOverviewDto> GetPlayerBiomesOverviewAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>US-61 : Crée un nouveau biome dans la Vitrine 3D du joueur (uniquement parmi les biomes disponibles).</summary>
    Task<ShowcaseActionResultDto> CreateBiomeAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);

    /// <summary>US-61 : Supprime un biome créé de la Vitrine 3D du joueur.</summary>
    Task<ShowcaseActionResultDto> DeleteBiomeAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);

    /// <summary>US-61 &amp; US-63 : Charge un biome créé dans la Vitrine 3D d'un joueur, ses socles 3D et les cartes compatibles avec ce biome.</summary>
    Task<ShowcaseViewDto?> GetPlayerShowcaseAsync(Guid playerId, BiomeType? selectedBiome = null, CancellationToken ct = default);

    /// <summary>US-62 : Expose une carte du joueur sur un socle 3D du biome actif (uniquement si l'animal est associé à ce biome).</summary>
    Task<ShowcaseActionResultDto> PlaceCardOnPedestalAsync(Guid playerId, BiomeType biome, int localSlotIndex, Guid playerCardId, CancellationToken ct = default);

    /// <summary>US-62 : Retire la carte exposée sur un socle 3D.</summary>
    Task<ShowcaseActionResultDto> RemoveCardFromPedestalAsync(Guid playerId, BiomeType biome, int localSlotIndex, CancellationToken ct = default);

    /// <summary>US-62 : Modifie la position 3D (X, Y, Z) d'un socle directement sur le terrain du biome.</summary>
    Task<ShowcaseActionResultDto> UpdatePedestalPositionAsync(Guid playerId, BiomeType biome, int localSlotIndex, double posX, double posY, double posZ, CancellationToken ct = default);

    /// <summary>US-62 : Réinitialise les coordonnées des socles 3D du biome à leurs emplacements de clairière par défaut.</summary>
    Task<ShowcaseActionResultDto> ResetPedestalPositionsAsync(Guid playerId, BiomeType biome, CancellationToken ct = default);
}
