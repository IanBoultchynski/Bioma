using Bioma.Application.DTOs;

namespace Bioma.Application.Interfaces;

/// <summary>
/// Service de raccourcis « Cheat Test » permettant de tester rapidement chaque fonctionnalité
/// (Auth, Crédits/Énergie, Tirages gratuits, Capture IRL, Globe 3D/Expéditions, Quiz,
/// Progression/Soins/Repos, Laboratoire CLIP, Arène 1v1, Social/Amis/Échanges/Cadeaux, Vitrine 3D).
/// </summary>
public interface ICheatTestService
{
    bool IsEnabled { get; }

    Task<CheatTestStatusDto> GetStatusAsync(CancellationToken ct = default);

    // 1. Auth & multi-comptes
    Task<CheatActionResultDto> QuickLoginOrCreateTesterAsync(string username, CancellationToken ct = default);
    Task<CheatActionResultDto> QuickSwitchPlayerAsync(Guid playerId, CancellationToken ct = default);

    // 2. Kit complet 1-clic
    Task<CheatActionResultDto> ApplyFullTestKitAsync(Guid playerId, CancellationToken ct = default);

    // 3. Économie, XP & Deck actif
    Task<CheatActionResultDto> GrantResourcesAsync(Guid playerId, int addCurrency = 5000, int setEnergy = 100, int addXp = 500, CancellationToken ct = default);
    Task<CheatActionResultDto> FillActiveDeckAsync(Guid playerId, CancellationToken ct = default);

    // 4. Tirages / Gacha & Pack biomes
    Task<CheatActionResultDto> RefillFreePullsAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> GrantAllBiomesCardPackAsync(Guid playerId, CancellationToken ct = default);

    // 5. Progression, Soins quotidiens & Repos post-fusion
    Task<CheatActionResultDto> EvolveAllCardsToAdultAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> ResetDailyCareCooldownsAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> WakeUpAllRestedCardsAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> PutOneCardToRestAsync(Guid playerId, CancellationToken ct = default);

    // 6. Laboratoire CLIP
    Task<CheatActionResultDto> PrepareLaboratoryTestAsync(Guid playerId, CancellationToken ct = default);

    // 7. Quiz chronométré
    Task<CheatActionResultDto> ResetDailyQuizQuotaAsync(Guid playerId, CancellationToken ct = default);

    // 8. Expéditions & Globe 3D
    Task<CheatActionResultDto> CompleteAllActiveExpeditionsAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> OpenAllHotspotsForCurrentSeasonAsync(CancellationToken ct = default);
    Task<CheatActionResultDto> RestoreDefaultHotspotSeasonsAsync(CancellationToken ct = default);

    // 9. Social, Amis, Échanges, Cadeaux & Vitrine 3D Visiteur
    Task<CheatActionResultDto> EnsureBotFriendAsync(Guid playerId, bool autoAccept = true, CancellationToken ct = default);
    Task<CheatActionResultDto> TriggerIncomingTradeOfferAsync(Guid playerId, CancellationToken ct = default);
    Task<CheatActionResultDto> TriggerIncomingGiftAsync(Guid playerId, CancellationToken ct = default);
}
