using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Profil enrichi : progression de collection (par biome et par rareté), espèces bloquées débloquées en expédition,
/// historique d'expéditions, et profil public d'un ami en lecture seule (sans e-mail).
/// </summary>
public sealed class ProfileInsightsService : IProfileInsightsService
{
    public const int RecentExpeditionsCount = 12;
    public const int PublicTopCardsCount = 8;

    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ProfileInsightsService(BiomaDbContext db, IUserProfileService userService)
    {
        _db = db;
        _userService = userService;
    }

    public async Task<ProfileInsightsDto> GetInsightsAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await BuildInsightsAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PublicProfileResultDto> GetPublicProfileAsync(Guid viewerId, Guid targetPlayerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var target = await _db.Players
                .AsNoTracking()
                .Where(p => p.Id == targetPlayerId)
                .Select(p => new { p.Id, p.Username })
                .FirstOrDefaultAsync(ct);

            if (target is null)
            {
                return new PublicProfileResultDto(false, "Ce joueur n'existe pas.", null);
            }

            if (viewerId != targetPlayerId)
            {
                bool areFriends = await _db.Friendships
                    .AsNoTracking()
                    .AnyAsync(f => f.IsAccepted
                                   && ((f.RequesterPlayerId == viewerId && f.AddresseePlayerId == targetPlayerId)
                                       || (f.RequesterPlayerId == targetPlayerId && f.AddresseePlayerId == viewerId)), ct);

                if (!areFriends)
                {
                    return new PublicProfileResultDto(false, $"Seuls les amis de {target.Username} peuvent voir son profil.", null);
                }
            }

            var full = await _userService.GetProfileWithInventoryAsync(targetPlayerId, ct);
            if (full is null)
            {
                return new PublicProfileResultDto(false, "Profil introuvable.", null);
            }

            var topCards = full.Inventory
                .OrderByDescending(c => RarityRank(c.Rarity))
                .ThenByDescending(c => c.CurrentAttack + c.CurrentDefense + c.CurrentSpeed)
                .Take(PublicTopCardsCount)
                .ToList();

            var insights = await BuildInsightsAsync(targetPlayerId, ct);

            // Volontairement sans e-mail ni solde : seules des informations de jeu sont partagées.
            var publicProfile = new PublicProfileDto(
                full.Id,
                full.Username,
                full.AvatarUrl,
                full.Stats.Level,
                full.Stats.EloRating,
                full.CreatedAt,
                full.Stats.TotalCardsOwned,
                full.Stats.UniqueSpeciesCount,
                full.Stats.TotalVictories,
                full.Stats.TotalDefeats,
                full.Stats.WinRatePercent,
                topCards,
                insights);

            return new PublicProfileResultDto(true, string.Empty, publicProfile);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileInsightsDto> BuildInsightsAsync(Guid playerId, CancellationToken ct)
    {
        // 1. Catalogue tirable (une entrée par nom scientifique, sans hybrides ni créations du laboratoire)
        var catalogue = (await _db.Cards
                .AsNoTracking()
                .Where(c => !c.IsHybrid && c.SourceApi != "Laboratoire")
                .Select(c => new { c.Id, c.CommonName, c.ScientificName, c.ImageUrl, c.Rarity, c.Biome, c.SourceApi })
                .ToListAsync(ct))
            .GroupBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        // 2. Espèces possédées par le joueur (hors cartes consommées)
        var ownedNames = new HashSet<string>(
            await _db.PlayerCards
                .AsNoTracking()
                .Where(pc => pc.PlayerId == playerId && pc.State != CardState.Consommee && pc.SpeciesCard != null)
                .Select(pc => pc.SpeciesCard!.ScientificName)
                .Distinct()
                .ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);

        // 3. Espèces débloquées (expéditions réussies avec découverte)
        var unlockedNames = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(_db, playerId, ct);

        bool IsLocked(string sciName, string sourceApi) => SpeciesUnlockRules.IsLocked(sciName, false, sourceApi);

        var byBiome = catalogue
            .GroupBy(c => c.Biome)
            .Select(g => new CollectionProgressRowDto(
                g.Key.ToString(),
                Showcase3DService.GetBiomeLabel(g.Key),
                g.Count(c => ownedNames.Contains(c.ScientificName)),
                g.Count(),
                g.Count(c => IsLocked(c.ScientificName, c.SourceApi)),
                g.Count(c => IsLocked(c.ScientificName, c.SourceApi) && unlockedNames.Contains(c.ScientificName))))
            .OrderByDescending(r => r.Total == 0 ? 0 : (double)r.Owned / r.Total)
            .ThenByDescending(r => r.Total)
            .ToList();

        var rarities = new[] { CardRarity.Legendaire, CardRarity.Rare, CardRarity.PeuCommune, CardRarity.Commune };
        var byRarity = rarities
            .Select(r =>
            {
                var inRarity = catalogue.Where(c => c.Rarity == r).ToList();
                return new CollectionProgressRowDto(
                    r.ToString(),
                    GachaService.RarityLabel(r),
                    inRarity.Count(c => ownedNames.Contains(c.ScientificName)),
                    inRarity.Count,
                    inRarity.Count(c => IsLocked(c.ScientificName, c.SourceApi)),
                    inRarity.Count(c => IsLocked(c.ScientificName, c.SourceApi) && unlockedNames.Contains(c.ScientificName)));
            })
            .Where(r => r.Total > 0)
            .ToList();

        // 4. Expéditions terminées du joueur (les plus récentes d'abord)
        var finishedMissions = await _db.Expeditions
            .AsNoTracking()
            .Include(m => m.PlayerCard)
                .ThenInclude(pc => pc!.SpeciesCard)
            .Include(m => m.Hotspot)
            .Where(m => m.PlayerId == playerId && m.Status != ExpeditionStatus.EnCours)
            .ToListAsync(ct);

        finishedMissions = finishedMissions
            .OrderByDescending(m => m.EndsAt)
            .ToList();

        var discoveredIds = finishedMissions
            .Where(m => m.Status == ExpeditionStatus.Succes && m.DiscoveredSpeciesCardId.HasValue)
            .Select(m => m.DiscoveredSpeciesCardId!.Value)
            .Distinct()
            .ToList();

        var discoveredSpecies = await _db.Cards
            .AsNoTracking()
            .Where(c => discoveredIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CommonName, c.ScientificName, c.ImageUrl, c.Rarity, c.Biome })
            .ToDictionaryAsync(c => c.Id, ct);

        // Une seule entrée par espèce débloquée : la première expédition qui l'a trouvée
        var unlockedList = finishedMissions
            .Where(m => m.Status == ExpeditionStatus.Succes
                        && m.DiscoveredSpeciesCardId.HasValue
                        && discoveredSpecies.ContainsKey(m.DiscoveredSpeciesCardId.Value))
            .OrderBy(m => m.EndsAt)
            .GroupBy(m => discoveredSpecies[m.DiscoveredSpeciesCardId!.Value].ScientificName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var mission = g.First();
                var sp = discoveredSpecies[mission.DiscoveredSpeciesCardId!.Value];
                return new UnlockedSpeciesDto(
                    sp.Id,
                    sp.CommonName,
                    sp.ScientificName,
                    sp.ImageUrl,
                    sp.Rarity,
                    GachaService.RarityLabel(sp.Rarity),
                    Showcase3DService.GetBiomeLabel(sp.Biome),
                    mission.Hotspot?.Name ?? "Expédition",
                    mission.EndsAt,
                    ownedNames.Contains(sp.ScientificName));
            })
            .OrderByDescending(u => u.UnlockedAt)
            .ToList();

        var recent = finishedMissions
            .Take(RecentExpeditionsCount)
            .Select(m =>
            {
                var hsBiome = m.Hotspot?.Biome ?? BiomeType.ForetTemperee;
                string? unlockedName = m.Status == ExpeditionStatus.Succes
                                       && m.DiscoveredSpeciesCardId.HasValue
                                       && discoveredSpecies.TryGetValue(m.DiscoveredSpeciesCardId.Value, out var found)
                    ? found.CommonName
                    : null;

                return new ExpeditionHistoryItemDto(
                    m.Id,
                    m.PlayerCard?.SpeciesCard?.CommonName ?? m.PlayerCard?.CustomNickname ?? "Animal",
                    m.PlayerCard?.SpeciesCard?.ImageUrl ?? string.Empty,
                    m.Hotspot?.Name ?? "Hotspot",
                    Showcase3DService.GetBiomeLabel(hsBiome),
                    m.Status,
                    StatusLabel(m.Status),
                    m.RewardCurrency,
                    m.RewardXp,
                    unlockedName,
                    m.StartedAt,
                    m.EndsAt);
            })
            .ToList();

        int lockedTotal = catalogue.Count(c => IsLocked(c.ScientificName, c.SourceApi));
        int unlockedTotal = catalogue.Count(c => IsLocked(c.ScientificName, c.SourceApi) && unlockedNames.Contains(c.ScientificName));

        return new ProfileInsightsDto(
            catalogue.Count,
            catalogue.Count(c => ownedNames.Contains(c.ScientificName)),
            lockedTotal,
            unlockedTotal,
            finishedMissions.Count(m => m.Status == ExpeditionStatus.Succes),
            finishedMissions.Count(m => m.Status is ExpeditionStatus.Succes or ExpeditionStatus.Echec),
            byBiome,
            byRarity,
            unlockedList,
            recent);
    }

    private static string StatusLabel(ExpeditionStatus status) => status switch
    {
        ExpeditionStatus.Succes => "Réussie",
        ExpeditionStatus.Echec => "Difficile",
        ExpeditionStatus.Annulee => "Annulée",
        _ => "En cours"
    };

    private static int RarityRank(string rarity) => rarity switch
    {
        nameof(CardRarity.Hybride) => 5,
        nameof(CardRarity.Legendaire) => 4,
        nameof(CardRarity.Rare) => 3,
        nameof(CardRarity.PeuCommune) => 2,
        _ => 1
    };
}
