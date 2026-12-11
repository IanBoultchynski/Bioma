using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 3 &amp; 12 : Expéditions Data sur Globe 3D, Saisonnalité Réelle, Annulation &amp; Visuels Cohérents au Biome (US-16 à US-21, US-65).
/// Sécurisé contre l'envoi double d'une même carte, le double encaissement de récompense et la course Annulation vs Fin.
/// </summary>
public sealed class ExpeditionService : IExpeditionService
{
    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;
    private readonly IPythonAiClient _aiClient;
    private readonly TimeProvider _clock;
    private readonly Random _rng;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ExpeditionService(
        BiomaDbContext db,
        IUserProfileService userService,
        IPythonAiClient aiClient,
        TimeProvider? clock = null,
        Random? rng = null)
    {
        _db = db;
        _userService = userService;
        _aiClient = aiClient;
        _clock = clock ?? TimeProvider.System;
        _rng = rng ?? Random.Shared;
    }

    public static Season ResolveCurrentSeason(DateTimeOffset utcNow) => utcNow.UtcDateTime.Month switch
    {
        3 or 4 or 5 => Season.Printemps,
        6 or 7 or 8 => Season.Ete,
        9 or 10 or 11 => Season.Automne,
        _ => Season.Hiver
    };

    public static string SeasonLabel(Season season) => season switch
    {
        Season.Printemps => "Printemps",
        Season.Ete => "Été",
        Season.Automne => "Automne",
        Season.Hiver => "Hiver",
        _ => season.ToString()
    };

    private sealed record ExpeditionReceipt(
        bool Success,
        string Message,
        Guid? MissionId,
        Guid? DiscoveredPlayerCardId,
        string? UnlockedSpeciesName = null,
        string? UnlockedSpeciesImageUrl = null,
        bool UnlockWasDuplicate = false
    );

    public static (int Seconds, string DifficultyLabel) GetAutoDurationForHotspot(int speciesDensityScore) =>
        speciesDensityScore >= 93 ? (45, "Difficile")
        : speciesDensityScore >= 87 ? (30, "Intermédiaire")
        : (15, "Facile");

    public async Task<ExpeditionGlobeOverviewDto> GetGlobeOverviewAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow();
            var currentSeason = ResolveCurrentSeason(now);

            var hotspots = await _db.Hotspots
                .AsNoTracking()
                .OrderByDescending(h => h.ActiveSeason == currentSeason)
                .ThenByDescending(h => h.SpeciesDensityScore)
                .ToListAsync(ct);

            // Espèces bloquées (une part de chaque biome) et celles que le joueur a déjà débloquées
            var lockedCatalogue = await SpeciesUnlockRules.LoadLockedCatalogueAsync(_db, ct);
            var unlockedNames = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(_db, playerId, ct);
            var lockedByBiome = lockedCatalogue
                .GroupBy(c => c.Biome)
                .ToDictionary(
                    g => g.Key,
                    g => (Total: g.Count(), Unlocked: g.Count(c => unlockedNames.Contains(c.ScientificName))));

            var hotspotDtos = hotspots.Select(h => new HotspotDto(
                h.Id,
                h.Name,
                h.CountryOrRegion,
                h.Latitude,
                h.Longitude,
                h.Biome,
                Showcase3DService.GetBiomeLabel(h.Biome),
                h.ActiveSeason,
                SeasonLabel(h.ActiveSeason),
                h.ActiveSeason == currentSeason,
                h.SpeciesDensityScore,
                lockedByBiome.TryGetValue(h.Biome, out var lk) ? lk.Total : 0,
                lockedByBiome.TryGetValue(h.Biome, out var uk) ? uk.Unlocked : 0)).ToList();

            var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
            var availableCards = profile?.Inventory
                .Where(c => c.State.Equals(nameof(CardState.Disponible), StringComparison.OrdinalIgnoreCase))
                .ToList() ?? new List<PlayerCardDto>();

            var missions = await _db.Expeditions
                .AsNoTracking()
                .Include(m => m.PlayerCard)
                    .ThenInclude(pc => pc!.SpeciesCard)
                .Include(m => m.Hotspot)
                .Where(m => m.PlayerId == playerId)
                .OrderByDescending(m => m.StartedAt)
                .Take(20)
                .ToListAsync(ct);

            var discoveredIds = missions
                .Where(m => m.DiscoveredSpeciesCardId.HasValue)
                .Select(m => m.DiscoveredSpeciesCardId!.Value)
                .Distinct()
                .ToList();

            var discoveredNames = await _db.Cards
                .AsNoTracking()
                .Where(c => discoveredIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.CommonName, ct);

            var missionDtos = missions.Select(m => MapMissionDto(m, now, discoveredNames)).ToList();

            return new ExpeditionGlobeOverviewDto(
                currentSeason,
                SeasonLabel(currentSeason),
                hotspotDtos,
                availableCards,
                missionDtos.Where(m => m.Status == ExpeditionStatus.EnCours).ToList(),
                missionDtos.Where(m => m.Status != ExpeditionStatus.EnCours).ToList(),
                lockedCatalogue.Count,
                lockedCatalogue.Count(c => unlockedNames.Contains(c.ScientificName)),
                SpeciesUnlockRules.UnlockChancePercent);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExpeditionActionResultDto> StartExpeditionAsync(StartExpeditionRequestDto request, CancellationToken ct = default)
    {
        string? opId = request.RequestId.HasValue
            ? $"exp-start/{request.PlayerId}/{request.RequestId.Value}"
            : null;

        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct);

            if (opId is not null)
            {
                var cached = await PlayerTransactions.TryGetReceiptAsync<ExpeditionReceipt>(_db, opId, ct);
                if (cached is not null)
                {
                    return await HydrateReceiptAsync(request.PlayerId, cached, ct);
                }
            }

            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);
            if (player is null)
            {
                return new ExpeditionActionResultDto(false, "Profil joueur introuvable.", null, null, null);
            }

            var hotspot = await _db.Hotspots.FirstOrDefaultAsync(h => h.Id == request.HotspotId, ct);
            if (hotspot is null)
            {
                return new ExpeditionActionResultDto(false, "Zone d'expédition introuvable sur le globe.", null, null, null);
            }

            var now = _clock.GetUtcNow();
            var currentSeason = ResolveCurrentSeason(now);

            // US-19 : Vérification stricte de la saisonnalité réelle côté serveur
            if (hotspot.ActiveSeason != currentSeason)
            {
                return new ExpeditionActionResultDto(
                    false,
                    $"L'expédition vers « {hotspot.Name} » n'est ouverte qu'en {SeasonLabel(hotspot.ActiveSeason)} (saison actuelle : {SeasonLabel(currentSeason)}, US-19).",
                    null,
                    null,
                    await _userService.GetProfileWithInventoryAsync(player.Id, ct));
            }

            var card = await _db.PlayerCards
                .Include(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(pc => pc.Id == request.PlayerCardId && pc.PlayerId == request.PlayerId, ct);

            if (card is null)
            {
                return new ExpeditionActionResultDto(false, "Carte introuvable dans votre inventaire.", null, null, null);
            }

            ProgressionService.AutoRefreshRestState(card, now);

            // Empêche d'envoyer deux fois la même carte ou une carte au repos / aux enchères
            bool alreadyOnMission = await _db.Expeditions.AnyAsync(
                m => m.PlayerCardId == card.Id && m.Status == ExpeditionStatus.EnCours, ct);

            if (card.State != CardState.Disponible || alreadyOnMission)
            {
                return new ExpeditionActionResultDto(
                    false,
                    $"Impossible d'envoyer « {card.SpeciesCard?.CommonName} » : cette carte est déjà engagée ({card.State}).",
                    null,
                    null,
                    await _userService.GetProfileWithInventoryAsync(player.Id, ct));
            }

            int durationSec = Math.Clamp(request.DurationSeconds, 5, 3600);
            card.State = CardState.EnExpedition;
            card.IsInActiveDeck = false;

            // Annule les propositions d'échange en attente portant sur cette carte
            await CardMappingHelpers.CancelPendingTradesForCardsAsync(_db, new[] { card.Id }, null, ct);

            var mission = new ExpeditionMission
            {
                PlayerId = player.Id,
                PlayerCardId = card.Id,
                HotspotId = hotspot.Id,
                Status = ExpeditionStatus.EnCours,
                StartedAt = now,
                EndsAt = now.AddSeconds(durationSec)
            };
            _db.Expeditions.Add(mission);

            string msg = $"« {card.SpeciesCard?.CommonName} » est parti en expédition vers {hotspot.Name} ({durationSec}s) !";
            var receipt = new ExpeditionReceipt(true, msg, mission.Id, null);
            if (opId is not null)
            {
                PlayerTransactions.WriteReceipt(_db, opId, receipt);
            }

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await HydrateReceiptAsync(player.Id, receipt, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExpeditionActionResultDto> ClaimExpeditionAsync(
        Guid playerId,
        Guid missionId,
        Guid? requestId = null,
        CancellationToken ct = default)
    {
        string opId = $"exp-claim/{missionId}";

        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);

            var cached = await PlayerTransactions.TryGetReceiptAsync<ExpeditionReceipt>(_db, opId, ct);
            if (cached is not null)
            {
                return await HydrateReceiptAsync(playerId, cached, ct);
            }

            var mission = await _db.Expeditions
                .Include(m => m.PlayerCard)
                    .ThenInclude(pc => pc!.SpeciesCard)
                .Include(m => m.Hotspot)
                .FirstOrDefaultAsync(m => m.Id == missionId && m.PlayerId == playerId, ct);

            if (mission is null)
            {
                return new ExpeditionActionResultDto(false, "Mission d'expédition introuvable.", null, null, null);
            }

            if (mission.Status != ExpeditionStatus.EnCours)
            {
                return new ExpeditionActionResultDto(
                    false,
                    $"Cette expédition a déjà été clôturée ({mission.Status}).",
                    null,
                    null,
                    await _userService.GetProfileWithInventoryAsync(playerId, ct));
            }

            var now = _clock.GetUtcNow();
            if (now < mission.EndsAt)
            {
                int remainingSec = Math.Max(1, (int)Math.Ceiling((mission.EndsAt - now).TotalSeconds));
                return new ExpeditionActionResultDto(
                    false,
                    $"Expédition toujours en cours : retour prévu dans {remainingSec}s.",
                    MapMissionDto(mission, now, new Dictionary<Guid, string>()),
                    null,
                    await _userService.GetProfileWithInventoryAsync(playerId, ct));
            }

            var player = await _db.Players.FirstAsync(p => p.Id == playerId, ct);
            var card = mission.PlayerCard!;
            var hotspot = mission.Hotspot!;
            var cardBiome = card.SpeciesCard?.Biome ?? BiomeType.ForetTemperee;
            bool biomeMatch = cardBiome == hotspot.Biome;

            // Calcul déterministe de réussite basé sur la vitesse/défense et l'affinité au biome
            int expeditionPower = card.CurrentSpeed + card.CurrentDefense + (biomeMatch ? 35 : 0);
            bool succeeded = expeditionPower >= 65;

            int rewardCurrency = succeeded ? (55 + hotspot.SpeciesDensityScore / 2 + (biomeMatch ? 25 : 0)) : 15;
            int rewardXp = succeeded ? 50 : 10;

            mission.Status = succeeded ? ExpeditionStatus.Succes : ExpeditionStatus.Echec;
            mission.RewardCurrency = rewardCurrency;
            mission.RewardXp = rewardXp;

            // US-65 : Le visuel généré lors de l'expédition est TOUJOURS cohérent avec l'environnement naturel réel de l'animal
            // (si l'animal vient de la Toundra, son visuel souvenir représente la Toundra même s'il explore ailleurs — pas de manchot dans le désert !)
            var coherentVisualBiome = biomeMatch ? hotspot.Biome : cardBiome;
            string coherentLocationLabel = biomeMatch
                ? hotspot.Name
                : $"Lisière {Showcase3DService.GetBiomeLabel(cardBiome)} ({hotspot.CountryOrRegion})";

            mission.SouvenirImageUrl = _aiClient.BuildBiomeExpeditionSvg(
                card.SpeciesCard?.CommonName ?? "Explorateur",
                card.SpeciesCard?.ScientificName ?? "Animalia",
                coherentVisualBiome,
                coherentLocationLabel,
                hotspot.ActiveSeason);

            // Libère l'animal et lui octroie l'XP d'expédition (US-32 à US-35)
            card.State = CardState.Disponible;
            bool evolved = ProgressionService.ApplyCardExperience(card, rewardXp);

            player.VirtualCurrency += rewardCurrency;
            ProgressionService.ApplyPlayerExperience(player, rewardXp);

            // Déblocage d'espèce : après une réussite, une chance de trouver la piste d'une espèce bloquée du biome.
            // Si l'espèce tirée au sort était déjà débloquée, il ne se passe rien de plus.
            string? unlockedName = null;
            string? unlockedImage = null;
            bool unlockWasDuplicate = false;
            if (succeeded && _rng.Next(100) < SpeciesUnlockRules.UnlockChancePercent)
            {
                var lockedInBiome = (await SpeciesUnlockRules.LoadLockedCatalogueAsync(_db, ct))
                    .Where(c => c.Biome == hotspot.Biome)
                    .OrderBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (lockedInBiome.Count > 0)
                {
                    var found = lockedInBiome[_rng.Next(lockedInBiome.Count)];
                    var alreadyUnlocked = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(_db, player.Id, ct);

                    if (alreadyUnlocked.Contains(found.ScientificName))
                    {
                        unlockWasDuplicate = true;
                        unlockedName = found.CommonName;
                    }
                    else
                    {
                        mission.DiscoveredSpeciesCardId = found.Id;
                        unlockedName = found.CommonName;
                        unlockedImage = found.ImageUrl;
                    }
                }
            }

            string unlockText = unlockedName is null
                ? ""
                : unlockWasDuplicate
                    ? $" Piste de « {unlockedName} » retrouvée, mais cette espèce était déjà débloquée."
                    : $" Nouvelle espèce débloquée : « {unlockedName} » peut maintenant sortir dans vos tirages !";

            string msg = succeeded
                ? $"Expédition réussie à {hotspot.Name} ! +{rewardCurrency} crédits, +{rewardXp} XP{(evolved ? " (votre animal évolue au stade Adulte !)" : "")}.{unlockText}"
                : $"Expédition difficile à {hotspot.Name} : votre animal rentre sain et sauf avec +{rewardCurrency} crédits et +{rewardXp} XP d'endurance.";

            var receipt = new ExpeditionReceipt(
                true,
                msg,
                mission.Id,
                null,
                unlockWasDuplicate ? null : unlockedName,
                unlockedImage,
                unlockWasDuplicate);
            PlayerTransactions.WriteReceipt(_db, opId, receipt);

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await HydrateReceiptAsync(playerId, receipt, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExpeditionActionResultDto> CancelExpeditionAsync(
        Guid playerId,
        Guid missionId,
        Guid? requestId = null,
        CancellationToken ct = default)
    {
        string opId = $"exp-cancel/{missionId}";

        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);

            var cached = await PlayerTransactions.TryGetReceiptAsync<ExpeditionReceipt>(_db, opId, ct);
            if (cached is not null)
            {
                return await HydrateReceiptAsync(playerId, cached, ct);
            }

            var mission = await _db.Expeditions
                .Include(m => m.PlayerCard)
                    .ThenInclude(pc => pc!.SpeciesCard)
                .Include(m => m.Hotspot)
                .FirstOrDefaultAsync(m => m.Id == missionId && m.PlayerId == playerId, ct);

            if (mission is null)
            {
                return new ExpeditionActionResultDto(false, "Mission d'expédition introuvable.", null, null, null);
            }

            if (mission.Status != ExpeditionStatus.EnCours)
            {
                return new ExpeditionActionResultDto(
                    false,
                    $"Impossible d'annuler : cette expédition est déjà en statut « {mission.Status} ».",
                    null,
                    null,
                    await _userService.GetProfileWithInventoryAsync(playerId, ct));
            }

            // US-21 : Annulation atomique sans perte d'animal ni duplication de récompenses
            mission.Status = ExpeditionStatus.Annulee;
            mission.RewardCurrency = 0;
            mission.RewardXp = 0;
            if (mission.PlayerCard is not null)
            {
                mission.PlayerCard.State = CardState.Disponible;
            }

            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
            if (player is not null)
            {
                player.LastCloudSyncAt = _clock.GetUtcNow();
            }

            string msg = $"Expédition annulée : « {mission.PlayerCard?.SpeciesCard?.CommonName ?? "Votre animal"} » est de retour au refuge et prêt à combattre (US-21).";
            var receipt = new ExpeditionReceipt(true, msg, mission.Id, null);
            PlayerTransactions.WriteReceipt(_db, opId, receipt);

            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await HydrateReceiptAsync(playerId, receipt, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ExpeditionActionResultDto> HydrateReceiptAsync(Guid playerId, ExpeditionReceipt receipt, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        ExpeditionMissionDto? missionDto = null;
        if (receipt.MissionId.HasValue)
        {
            var m = await _db.Expeditions
                .AsNoTracking()
                .Include(x => x.PlayerCard)
                    .ThenInclude(pc => pc!.SpeciesCard)
                .Include(x => x.Hotspot)
                .FirstOrDefaultAsync(x => x.Id == receipt.MissionId.Value, ct);
            if (m is not null)
            {
                var discMap = new Dictionary<Guid, string>();
                if (m.DiscoveredSpeciesCardId.HasValue)
                {
                    var spName = await _db.Cards.AsNoTracking()
                        .Where(c => c.Id == m.DiscoveredSpeciesCardId.Value)
                        .Select(c => c.CommonName)
                        .FirstOrDefaultAsync(ct);
                    if (spName is not null) discMap[m.DiscoveredSpeciesCardId.Value] = spName;
                }
                missionDto = MapMissionDto(m, now, discMap);
            }
        }

        var discoveredDto = receipt.DiscoveredPlayerCardId.HasValue
            ? profile?.Inventory.FirstOrDefault(c => c.Id == receipt.DiscoveredPlayerCardId.Value)
            : null;

        return new ExpeditionActionResultDto(
            receipt.Success,
            receipt.Message,
            missionDto,
            discoveredDto,
            profile,
            receipt.UnlockedSpeciesName,
            receipt.UnlockedSpeciesImageUrl,
            receipt.UnlockWasDuplicate);
    }

    private static ExpeditionMissionDto MapMissionDto(
        ExpeditionMission m,
        DateTimeOffset now,
        IReadOnlyDictionary<Guid, string> discoveredNames)
    {
        var cardSp = m.PlayerCard?.SpeciesCard;
        var cardBiome = cardSp?.Biome ?? BiomeType.ForetTemperee;
        var hsBiome = m.Hotspot?.Biome ?? BiomeType.ForetTemperee;
        string? discName = m.DiscoveredSpeciesCardId.HasValue && discoveredNames.TryGetValue(m.DiscoveredSpeciesCardId.Value, out var dn)
            ? dn
            : null;

        return new ExpeditionMissionDto(
            m.Id,
            m.PlayerCardId,
            cardSp?.CommonName ?? m.PlayerCard?.CustomNickname ?? "Animal",
            cardSp?.ImageUrl ?? string.Empty,
            cardBiome,
            m.HotspotId,
            m.Hotspot?.Name ?? "Hotspot",
            m.Hotspot?.CountryOrRegion ?? "Monde",
            hsBiome,
            Showcase3DService.GetBiomeLabel(hsBiome),
            m.Status,
            m.Status == ExpeditionStatus.EnCours && now >= m.EndsAt,
            m.RewardCurrency,
            m.RewardXp,
            discName,
            m.SouvenirImageUrl,
            m.StartedAt,
            m.EndsAt);
    }
}
