using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Service « Cheat Test » permettant de tester rapidement chaque fonctionnalité de Bioma
/// sans attendre les cooldowns, quotas quotidiens, saisons, timers d'expédition ou un 2e joueur réel.
/// Désactivable à tout moment via configuration (CheatTest:Enabled = false).
/// </summary>
public sealed class CheatTestService : ICheatTestService
{
    public const string BotFriendUsername = "BotNaturaliste";
    public const string BotFriendEmail = "bot.naturaliste@bioma.test";

    private static readonly (string ScientificName, string CommonName, string Family, BiomeType Biome, CardRarity Rarity, long Occurrences)[] ShowcasePackSpecies =
    [
        ("Canis lupus", "Loup gris", "Canidae", BiomeType.Taiga, CardRarity.Rare, 8_200),
        ("Ursus maritimus", "Ours polaire", "Ursidae", BiomeType.Toundra, CardRarity.Legendaire, 1_400),
        ("Camelus dromedarius", "Dromadaire", "Camelidae", BiomeType.Desert, CardRarity.PeuCommune, 35_000),
        ("Panthera uncia", "Panthère des neiges", "Felidae", BiomeType.Montagne, CardRarity.Legendaire, 950),
        ("Vulpes vulpes", "Renard roux", "Canidae", BiomeType.ForetTemperee, CardRarity.Commune, 220_000),
        ("Panthera leo", "Lion d'Afrique", "Felidae", BiomeType.Savane, CardRarity.Rare, 11_500),
        ("Pongo abelii", "Orang-outan de Sumatra", "Hominidae", BiomeType.ForetTropicale, CardRarity.Legendaire, 1_100),
        ("Erinaceus europaeus", "Hérisson d'Europe", "Erinaceidae", BiomeType.ZoneUrbaine, CardRarity.Commune, 145_000),
        ("Tursiops truncatus", "Grand dauphin", "Delphinidae", BiomeType.MilieuMarin, CardRarity.PeuCommune, 42_000),
        ("Salamandra salamandra", "Salamandre tachetée", "Salamandridae", BiomeType.ZoneHumide, CardRarity.PeuCommune, 28_000)
    ];

    private static readonly Dictionary<Guid, Season> DefaultHotspotSeasons = new()
    {
        [Guid.Parse("70000000-0000-0000-0000-000000000001")] = Season.Hiver,
        [Guid.Parse("70000000-0000-0000-0000-000000000002")] = Season.Hiver,
        [Guid.Parse("70000000-0000-0000-0000-000000000003")] = Season.Hiver,
        [Guid.Parse("70000000-0000-0000-0000-000000000004")] = Season.Printemps,
        [Guid.Parse("70000000-0000-0000-0000-000000000005")] = Season.Printemps,
        [Guid.Parse("70000000-0000-0000-0000-000000000006")] = Season.Printemps,
        [Guid.Parse("70000000-0000-0000-0000-000000000007")] = Season.Ete,
        [Guid.Parse("70000000-0000-0000-0000-000000000008")] = Season.Ete,
        [Guid.Parse("70000000-0000-0000-0000-000000000009")] = Season.Ete,
        [Guid.Parse("70000000-0000-0000-0000-000000000010")] = Season.Automne,
        [Guid.Parse("70000000-0000-0000-0000-000000000011")] = Season.Automne,
        [Guid.Parse("70000000-0000-0000-0000-000000000012")] = Season.Automne
    };

    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;
    private readonly ISocialTradeService _socialService;
    private readonly IShowcase3DService _showcaseService;
    private readonly TimeProvider _clock;
    private readonly bool _enabled;

    public CheatTestService(
        BiomaDbContext db,
        IUserProfileService userService,
        ISocialTradeService socialService,
        IShowcase3DService showcaseService,
        IConfiguration? configuration = null,
        TimeProvider? clock = null)
    {
        _db = db;
        _userService = userService;
        _socialService = socialService;
        _showcaseService = showcaseService;
        _clock = clock ?? TimeProvider.System;
        // Activé par défaut sur la branche de test (désactivable via CheatTest:Enabled = false)
        _enabled = !string.Equals(configuration?["CheatTest:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsEnabled => _enabled;

    public async Task<CheatTestStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var currentSeason = ExpeditionService.ResolveCurrentSeason(now);

        var hotspots = await _db.Hotspots.AsNoTracking().ToListAsync(ct);
        int openHotspots = hotspots.Count(h => h.ActiveSeason == currentSeason);

        var players = await _db.Players
            .AsNoTracking()
            .Include(p => p.InventoryCards)
            .OrderByDescending(p => p.LastCloudSyncAt)
            .Take(12)
            .ToListAsync(ct);

        var activeExpByPlayer = await _db.Expeditions
            .AsNoTracking()
            .Where(e => e.Status == ExpeditionStatus.EnCours)
            .GroupBy(e => e.PlayerId)
            .Select(g => new { PlayerId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PlayerId, x => x.Count, ct);

        var playerDtos = players.Select(p => new CheatPlayerSummaryDto(
            p.Id,
            p.Username,
            p.Level,
            p.VirtualCurrency,
            p.Energy,
            p.InventoryCards.Count,
            p.InventoryCards.Count(c => c.Stage == LifeStage.Adulte),
            activeExpByPlayer.GetValueOrDefault(p.Id, 0)
        )).ToList();

        var bot = players.FirstOrDefault(p => p.Username.Equals(BotFriendUsername, StringComparison.OrdinalIgnoreCase));

        return new CheatTestStatusDto(
            _enabled,
            ExpeditionService.SeasonLabel(currentSeason),
            hotspots.Count,
            openHotspots,
            playerDtos,
            bot?.Id,
            bot?.Username);
    }

    public async Task<CheatActionResultDto> QuickLoginOrCreateTesterAsync(string username, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        string clean = string.IsNullOrWhiteSpace(username) ? "TesteurA" : username.Trim();
        string lower = clean.ToLowerInvariant();

        var player = await _db.Players
            .Include(p => p.InventoryCards)
            .FirstOrDefaultAsync(p => p.Username.ToLower() == lower, ct);

        bool created = false;
        if (player is null)
        {
            var now = _clock.GetUtcNow();
            player = new PlayerProfile
            {
                Id = Guid.NewGuid(),
                Username = clean,
                Email = $"{lower.Replace(" ", ".")}@bioma.test",
                PasswordHash = UserProfileService.HashPassword("BiomaTest2026!"),
                AvatarUrl = UserProfileService.BuildDefaultAvatarSvg(clean),
                VirtualCurrency = 2500,
                ExperiencePoints = 250,
                Level = 3,
                Energy = 100,
                EloRating = 1050,
                TotalVictories = 2,
                TotalDefeats = 1,
                PushNotificationsEnabled = true,
                CreatedAt = now,
                LastCloudSyncAt = now
            };
            _db.Players.Add(player);
            await _db.SaveChangesAsync(ct);

            await EnsureStarterCardsForPlayerAsync(player.Id, count: 4, makeTwoAdults: true, ct);
            created = true;
        }
        else if (player.InventoryCards.Count == 0)
        {
            await EnsureStarterCardsForPlayerAsync(player.Id, count: 4, makeTwoAdults: true, ct);
        }

        var profile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
        var token = UserProfileService.GenerateAuthToken(player.Id, player.Username);

        return new CheatActionResultDto(
            true,
            created
                ? $"Compte de test « {player.Username} » créé et connecté (+2 500 cr., 4 cartes dont 2 Adultes) !"
                : $"Connecté instantanément sur « {player.Username} » !",
            profile,
            token,
            player.Id);
    }

    public async Task<CheatActionResultDto> QuickSwitchPlayerAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        var profile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
        var token = UserProfileService.GenerateAuthToken(player.Id, player.Username);
        return new CheatActionResultDto(true, $"Session basculée sur « {player.Username} ».", profile, token, player.Id);
    }

    public async Task<CheatActionResultDto> ApplyFullTestKitAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        await GrantResourcesAsync(playerId, addCurrency: 5000, setEnergy: 100, addXp: 500, ct);
        await RefillFreePullsAsync(playerId, ct);
        await GrantAllBiomesCardPackAsync(playerId, ct);
        await EvolveAllCardsToAdultAsync(playerId, ct);
        await ResetDailyCareCooldownsAsync(playerId, ct);
        await WakeUpAllRestedCardsAsync(playerId, ct);
        await FillActiveDeckAsync(playerId, ct);
        await ResetDailyQuizQuotaAsync(playerId, ct);
        var botRes = await EnsureBotFriendAsync(playerId, autoAccept: true, ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            "Kit Complet activé : +5 000 cr., 100 énergie, 10/10 tirages gratuits, 10 biomes (Adultes), Deck 3/3 prêt, Quiz réinitialisé, BotNaturaliste ami avec Vitrine 3D !",
            profile,
            RelatedPlayerId: botRes.RelatedPlayerId);
    }

    public async Task<CheatActionResultDto> GrantResourcesAsync(
        Guid playerId,
        int addCurrency = 5000,
        int setEnergy = 100,
        int addXp = 500,
        CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        var now = _clock.GetUtcNow();
        player.VirtualCurrency = Math.Max(0, player.VirtualCurrency + addCurrency);
        player.Energy = Math.Clamp(setEnergy, 0, 100);
        player.ExperiencePoints = Math.Max(0, player.ExperiencePoints + addXp);
        player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));
        player.LastCloudSyncAt = now;
        await _db.SaveChangesAsync(ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            $"Ressources ajoutées : +{addCurrency:N0} cr. (total {player.VirtualCurrency:N0}), {player.Energy}/100 énergie, +{addXp} XP (Niv. {player.Level}).",
            profile);
    }

    public async Task<CheatActionResultDto> FillActiveDeckAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var cards = await _db.PlayerCards
            .Where(pc => pc.PlayerId == playerId)
            .ToListAsync(ct);

        if (cards.Count == 0)
        {
            await EnsureStarterCardsForPlayerAsync(playerId, count: 3, makeTwoAdults: true, ct);
            cards = await _db.PlayerCards.Where(pc => pc.PlayerId == playerId).ToListAsync(ct);
        }

        var available = cards
            .Where(c => c.State == CardState.Disponible)
            .OrderByDescending(c => c.CurrentAttack + c.CurrentDefense + c.CurrentSpeed)
            .ToList();

        foreach (var c in cards) c.IsInActiveDeck = false;
        int equipped = 0;
        foreach (var best in available.Take(ProgressionService.MaxActiveDeckSize))
        {
            best.IsInActiveDeck = true;
            equipped++;
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            equipped > 0,
            equipped > 0
                ? $"Deck actif complété avec vos {equipped} meilleures cartes disponibles (prêt pour l'Arène 1v1)."
                : "Aucune carte disponible à équiper (réveillez ou annulez vos expéditions d'abord).",
            profile);
    }

    public async Task<CheatActionResultDto> RefillFreePullsAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var clockNow = _clock.GetUtcNow();
        var utcNow = DateTimeOffset.UtcNow;
        var baseNow = clockNow < utcNow ? clockNow : utcNow;
        var targetPast = baseNow.AddMinutes(-(GachaService.MaxFreePullsStock * GachaService.FreePullRegenMinutes + 60));

        var freePulls = await _db.GachaPulls
            .Where(g => g.PlayerId == playerId && g.CurrencySpent == 0)
            .ToListAsync(ct);

        foreach (var pull in freePulls)
        {
            if (pull.PulledAt > targetPast)
            {
                pull.PulledAt = targetPast;
            }
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            $"Stock de tirages gratuits rechargé à {GachaService.MaxFreePullsStock}/{GachaService.MaxFreePullsStock} !",
            profile);
    }

    public async Task<CheatActionResultDto> GrantAllBiomesCardPackAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        var now = _clock.GetUtcNow();
        var existingSpeciesIds = (await _db.PlayerCards
            .AsNoTracking()
            .Where(pc => pc.PlayerId == playerId)
            .Select(pc => pc.SpeciesCardId)
            .ToListAsync(ct))
            .ToHashSet();

        int added = 0;
        foreach (var spec in ShowcasePackSpecies)
        {
            var species = await EnsureSpeciesExistsAsync(spec.ScientificName, spec.CommonName, spec.Family, spec.Biome, spec.Rarity, spec.Occurrences, ct);
            if (!existingSpeciesIds.Add(species.Id)) continue;

            _db.PlayerCards.Add(new PlayerCard
            {
                PlayerId = playerId,
                SpeciesCardId = species.Id,
                CustomNickname = species.CommonName,
                Level = 1,
                ExperiencePoints = 0,
                Stage = LifeStage.Juvenile,
                State = CardState.Disponible,
                IsInActiveDeck = false,
                CurrentAttack = species.BaseAttack,
                CurrentDefense = species.BaseDefense,
                CurrentSpeed = species.BaseSpeed,
                WeightKg = species.AverageWeightKg,
                PolaroidFinish = GachaService.PolaroidFinishForRarity(species.Rarity),
                ObtainedVia = "CheatPack",
                AcquiredAt = now.AddMilliseconds(added)
            });
            added++;
        }

        player.LastCloudSyncAt = now;
        await _db.SaveChangesAsync(ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            added > 0
                ? $"{added} nouvelle(s) espèce(s) ajoutée(s) couvrant les 10 biomes & toutes les raretés (dont Légendaires) !"
                : "Vous possédez déjà toutes les 10 espèces du pack multi-biomes !",
            profile);
    }

    public async Task<CheatActionResultDto> EvolveAllCardsToAdultAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var cards = await _db.PlayerCards
            .Where(pc => pc.PlayerId == playerId)
            .ToListAsync(ct);

        int evolvedCount = 0;
        foreach (var card in cards.Where(c => c.Stage == LifeStage.Juvenile))
        {
            int missingXp = Math.Max(100, ProgressionService.EvolutionXpThreshold - card.ExperiencePoints);
            if (ProgressionService.ApplyCardExperience(card, missingXp))
            {
                evolvedCount++;
            }
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            evolvedCount > 0
                ? $"{evolvedCount} carte(s) ont évolué au stade Adulte (+25% stats & finition améliorée) !"
                : "Toutes vos cartes sont déjà au stade Adulte.",
            profile);
    }

    public async Task<CheatActionResultDto> ResetDailyCareCooldownsAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var cards = await _db.PlayerCards
            .Where(pc => pc.PlayerId == playerId && pc.LastDailyCareAt != null)
            .ToListAsync(ct);

        foreach (var c in cards) c.LastDailyCareAt = null;
        await _db.SaveChangesAsync(ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            $"Cooldown des soins quotidiens réinitialisé sur {cards.Count} carte(s) (US-36 testable immédiatement).",
            profile);
    }

    public async Task<CheatActionResultDto> WakeUpAllRestedCardsAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var rested = await _db.PlayerCards
            .Where(pc => pc.PlayerId == playerId && pc.State == CardState.AuRepos)
            .ToListAsync(ct);

        foreach (var c in rested)
        {
            c.State = CardState.Disponible;
            c.RestUntil = null;
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            rested.Count > 0
                ? $"{rested.Count} carte(s) au repos réveillée(s) gratuitement !"
                : "Aucune carte n'était au repos.",
            profile);
    }

    public async Task<CheatActionResultDto> PutOneCardToRestAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var candidate = await _db.PlayerCards
            .Include(pc => pc.SpeciesCard)
            .Where(pc => pc.PlayerId == playerId && pc.State == CardState.Disponible)
            .OrderBy(pc => pc.IsInActiveDeck)
            .FirstOrDefaultAsync(ct);

        if (candidate is null)
        {
            return new CheatActionResultDto(false, "Aucune carte disponible à mettre au repos.");
        }

        candidate.State = CardState.AuRepos;
        candidate.RestUntil = _clock.GetUtcNow().Add(ProgressionService.FusionRestDuration);
        candidate.IsInActiveDeck = false;
        await _db.SaveChangesAsync(ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            $"« {candidate.SpeciesCard?.CommonName ?? candidate.CustomNickname} » mise au repos (2h) — testez le bouton Réveiller dans Profil (US-46) !",
            profile);
    }

    public async Task<CheatActionResultDto> PrepareLaboratoryTestAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players
            .Include(p => p.InventoryCards)
            .FirstOrDefaultAsync(p => p.Id == playerId, ct);

        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        if (player.VirtualCurrency < 500) player.VirtualCurrency = 500;
        player.Energy = 100;

        foreach (var c in player.InventoryCards.Where(c => c.State == CardState.AuRepos))
        {
            c.State = CardState.Disponible;
            c.RestUntil = null;
        }

        var available = player.InventoryCards.Where(c => c.State == CardState.Disponible).ToList();
        if (available.Count < 2)
        {
            await _db.SaveChangesAsync(ct);
            await EnsureStarterCardsForPlayerAsync(playerId, count: 3, makeTwoAdults: true, ct);
            available = await _db.PlayerCards
                .Where(pc => pc.PlayerId == playerId && pc.State == CardState.Disponible)
                .ToListAsync(ct);
        }

        int adults = available.Count(c => c.Stage == LifeStage.Adulte);
        if (adults < 2)
        {
            foreach (var juv in available.Where(c => c.Stage == LifeStage.Juvenile).Take(2 - adults))
            {
                ProgressionService.ApplyCardExperience(juv, Math.Max(100, ProgressionService.EvolutionXpThreshold - juv.ExperiencePoints));
            }
        }

        player.LastCloudSyncAt = _clock.GetUtcNow();
        await _db.SaveChangesAsync(ct);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            "Laboratoire prêt : ≥ 2 cartes Adultes disponibles, ≥ 500 cr. et 100 énergie ! Vous pouvez tester la fusion CLIP, le Boost et la surcharge (US-44).",
            profile);
    }

    public async Task<CheatActionResultDto> ResetDailyQuizQuotaAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var todayStartUtc = new DateTimeOffset(_clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var allAttempts = await _db.QuizAttempts
            .Where(a => a.PlayerId == playerId)
            .ToListAsync(ct);
        var todayAttempts = allAttempts
            .Where(a => a.AnsweredAt >= todayStartUtc)
            .ToList();

        if (todayAttempts.Count > 0)
        {
            _db.QuizAttempts.RemoveRange(todayAttempts);
        }

        var quizKey = $"quiz/{playerId}";
        var activeTicket = await _db.PlayerOperations
            .Where(o => o.Id == quizKey)
            .ToListAsync(ct);

        if (activeTicket.Count > 0)
        {
            _db.PlayerOperations.RemoveRange(activeTicket);
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            $"Quota Quiz du jour réinitialisé ({todayAttempts.Count} tentative(s) effacée(s)) — vous pouvez rejouer 3 nouvelles questions !",
            profile);
    }

    public async Task<CheatActionResultDto> CompleteAllActiveExpeditionsAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var now = _clock.GetUtcNow();
        var active = await _db.Expeditions
            .Where(e => e.PlayerId == playerId && e.Status == ExpeditionStatus.EnCours)
            .ToListAsync(ct);

        foreach (var mission in active)
        {
            mission.EndsAt = now.AddSeconds(-2);
        }

        await _db.SaveChangesAsync(ct);
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            true,
            active.Count > 0
                ? $"{active.Count} expédition(s) en cours terminée(s) — cliquez sur « Réclamer récompenses » (US-20 / US-65) !"
                : "Aucune expédition en cours à terminer.",
            profile);
    }

    public async Task<CheatActionResultDto> OpenAllHotspotsForCurrentSeasonAsync(CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var currentSeason = ExpeditionService.ResolveCurrentSeason(_clock.GetUtcNow());
        var hotspots = await _db.Hotspots.ToListAsync(ct);
        foreach (var h in hotspots)
        {
            h.ActiveSeason = currentSeason;
        }

        await _db.SaveChangesAsync(ct);
        return new CheatActionResultDto(
            true,
            $"Tous les {hotspots.Count} hotspots du Globe 3D sont maintenant ouverts pour la saison {ExpeditionService.SeasonLabel(currentSeason)} !");
    }

    public async Task<CheatActionResultDto> RestoreDefaultHotspotSeasonsAsync(CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var hotspots = await _db.Hotspots.OrderBy(h => h.Name).ToListAsync(ct);
        var allSeasons = new[] { Season.Hiver, Season.Printemps, Season.Ete, Season.Automne };
        for (int i = 0; i < hotspots.Count; i++)
        {
            var h = hotspots[i];
            h.ActiveSeason = DefaultHotspotSeasons.TryGetValue(h.Id, out var original)
                ? original
                : allSeasons[i % allSeasons.Length];
        }

        await _db.SaveChangesAsync(ct);
        return new CheatActionResultDto(
            true,
            $"Saisons réelles restaurées sur les {hotspots.Count} hotspots (vous pouvez tester le blocage hors-saison US-19) !");
    }

    public async Task<CheatActionResultDto> EnsureBotFriendAsync(Guid playerId, bool autoAccept = true, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var player = await _db.Players.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playerId, ct);
        if (player is null) return new CheatActionResultDto(false, "Joueur introuvable.");

        var bot = await EnsureBotProfileWithCardsAndShowcaseAsync(ct);
        if (bot.Id == playerId)
        {
            return new CheatActionResultDto(false, "Vous êtes déjà connecté en tant que BotNaturaliste.");
        }

        var existing = await _db.Friendships.FirstOrDefaultAsync(f =>
            (f.RequesterPlayerId == playerId && f.AddresseePlayerId == bot.Id) ||
            (f.RequesterPlayerId == bot.Id && f.AddresseePlayerId == playerId), ct);

        if (autoAccept)
        {
            if (existing is null)
            {
                _db.Friendships.Add(new Friendship
                {
                    RequesterPlayerId = bot.Id,
                    AddresseePlayerId = playerId,
                    IsAccepted = true,
                    CreatedAt = _clock.GetUtcNow()
                });
            }
            else
            {
                existing.IsAccepted = true;
            }
            await _db.SaveChangesAsync(ct);

            var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
            return new CheatActionResultDto(
                true,
                $"« {bot.Username} » est maintenant votre ami (avec cartes échangeables, deck 1v1 et Vitrine 3D visitable) !",
                profile,
                RelatedPlayerId: bot.Id);
        }
        else
        {
            // Force une demande d'ami entrante en attente (US-52 + pastille notification)
            if (existing is not null)
            {
                _db.Friendships.Remove(existing);
                await _db.SaveChangesAsync(ct);
            }

            _db.Friendships.Add(new Friendship
            {
                RequesterPlayerId = bot.Id,
                AddresseePlayerId = playerId,
                IsAccepted = false,
                CreatedAt = _clock.GetUtcNow()
            });
            await _db.SaveChangesAsync(ct);

            var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
            return new CheatActionResultDto(
                true,
                $"Demande d'ami entrante reçue de « {bot.Username} » ! Rendez-vous sur Social pour l'accepter ou la refuser (US-52).",
                profile,
                RelatedPlayerId: bot.Id);
        }
    }

    public async Task<CheatActionResultDto> TriggerIncomingTradeOfferAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var friendRes = await EnsureBotFriendAsync(playerId, autoAccept: true, ct);
        if (!friendRes.Success || !friendRes.RelatedPlayerId.HasValue)
        {
            return friendRes;
        }
        Guid botId = friendRes.RelatedPlayerId.Value;

        var botCard = await _db.PlayerCards
            .Where(pc => pc.PlayerId == botId && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.AcquiredAt)
            .FirstOrDefaultAsync(ct);

        if (botCard is null)
        {
            await EnsureStarterCardsForPlayerAsync(botId, count: 3, makeTwoAdults: false, ct);
            botCard = await _db.PlayerCards
                .FirstAsync(pc => pc.PlayerId == botId && pc.State == CardState.Disponible, ct);
        }

        var myCard = await _db.PlayerCards
            .Where(pc => pc.PlayerId == playerId && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.AcquiredAt)
            .FirstOrDefaultAsync(ct);

        if (myCard is null)
        {
            await EnsureStarterCardsForPlayerAsync(playerId, count: 2, makeTwoAdults: false, ct);
            myCard = await _db.PlayerCards
                .FirstAsync(pc => pc.PlayerId == playerId && pc.State == CardState.Disponible, ct);
        }

        var tradeRes = await _socialService.ProposeTradeAsync(botId, playerId, botCard.Id, myCard.Id, ct);
        if (!tradeRes.Success)
        {
            // S'il existait déjà une offre identique, on tente avec une autre carte du bot
            await EnsureStarterCardsForPlayerAsync(botId, count: 1, makeTwoAdults: false, ct, forceNewCopy: true);
            var freshBotCard = await _db.PlayerCards
                .Where(pc => pc.PlayerId == botId && pc.State == CardState.Disponible && pc.Id != botCard.Id)
                .OrderByDescending(pc => pc.AcquiredAt)
                .FirstAsync(ct);
            tradeRes = await _socialService.ProposeTradeAsync(botId, playerId, freshBotCard.Id, myCard.Id, ct);
        }

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            tradeRes.Success,
            tradeRes.Success
                ? $"Offre d'échange entrante reçue de {BotFriendUsername} ! Ouvrez Social pour accepter ou refuser (US-53)."
                : tradeRes.Message,
            profile,
            RelatedPlayerId: botId);
    }

    public async Task<CheatActionResultDto> TriggerIncomingGiftAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!_enabled) return DisabledResult();

        var friendRes = await EnsureBotFriendAsync(playerId, autoAccept: true, ct);
        if (!friendRes.Success || !friendRes.RelatedPlayerId.HasValue)
        {
            return friendRes;
        }
        Guid botId = friendRes.RelatedPlayerId.Value;

        var botCard = await _db.PlayerCards
            .Where(pc => pc.PlayerId == botId && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.AcquiredAt)
            .FirstOrDefaultAsync(ct);

        if (botCard is null)
        {
            await EnsureStarterCardsForPlayerAsync(botId, count: 2, makeTwoAdults: false, ct, forceNewCopy: true);
            botCard = await _db.PlayerCards
                .FirstAsync(pc => pc.PlayerId == botId && pc.State == CardState.Disponible, ct);
        }

        var giftRes = await _socialService.SendGiftAsync(botId, playerId, botCard.Id, ct, Guid.NewGuid());
        // Recharge une carte au bot pour qu'il en ait toujours en réserve
        await EnsureStarterCardsForPlayerAsync(botId, count: 1, makeTwoAdults: false, ct, forceNewCopy: true);

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return new CheatActionResultDto(
            giftRes.Success,
            giftRes.Success
                ? $"Cadeau reçu de {BotFriendUsername} ! Vérifiez la pastille Social et votre inventaire (US-54)."
                : giftRes.Message,
            profile,
            RelatedPlayerId: botId);
    }

    // ========================================================================
    // OUTILS INTERNES
    // ========================================================================

    private async Task<PlayerProfile> EnsureBotProfileWithCardsAndShowcaseAsync(CancellationToken ct)
    {
        var bot = await _db.Players
            .Include(p => p.InventoryCards)
            .FirstOrDefaultAsync(p => p.Username.ToLower() == BotFriendUsername.ToLower(), ct);

        if (bot is null)
        {
            var now = _clock.GetUtcNow();
            bot = new PlayerProfile
            {
                Id = Guid.NewGuid(),
                Username = BotFriendUsername,
                Email = BotFriendEmail,
                PasswordHash = UserProfileService.HashPassword("BiomaBot2026!"),
                AvatarUrl = UserProfileService.BuildDefaultAvatarSvg("BN"),
                VirtualCurrency = 1500,
                ExperiencePoints = 400,
                Level = 5,
                Energy = 100,
                EloRating = 1080,
                TotalVictories = 7,
                TotalDefeats = 4,
                PushNotificationsEnabled = true,
                CreatedAt = now,
                LastCloudSyncAt = now
            };
            _db.Players.Add(bot);
            await _db.SaveChangesAsync(ct);
        }

        if (bot.InventoryCards.Count(c => c.State == CardState.Disponible) < 4)
        {
            await EnsureStarterCardsForPlayerAsync(bot.Id, count: 4, makeTwoAdults: true, ct, forceNewCopy: true);
        }

        // Crée au moins un biome 3D et y expose des cartes pour tester le mode visiteur /vitrine/{botId}
        var existingPedestals = await _db.ShowcasePedestals
            .AsNoTracking()
            .AnyAsync(sp => sp.OwnerPlayerId == bot.Id, ct);

        if (!existingPedestals)
        {
            var overview = await _showcaseService.GetPlayerBiomesOverviewAsync(bot.Id, ct);
            var firstAvail = overview.AvailableBiomesToCreate.FirstOrDefault();
            if (firstAvail is not null)
            {
                var created = await _showcaseService.CreateBiomeAsync(bot.Id, firstAvail.Biome, ct);
                if (created.Success)
                {
                    var botCards = await _db.PlayerCards
                        .AsNoTracking()
                        .Where(pc => pc.PlayerId == bot.Id && pc.State == CardState.Disponible)
                        .Take(3)
                        .ToListAsync(ct);
                    for (int i = 0; i < botCards.Count; i++)
                    {
                        await _showcaseService.PlaceCardOnPedestalAsync(bot.Id, firstAvail.Biome, i, botCards[i].Id, ct);
                    }
                }
            }
        }

        return bot;
    }

    private async Task EnsureStarterCardsForPlayerAsync(
        Guid playerId,
        int count,
        bool makeTwoAdults,
        CancellationToken ct,
        bool forceNewCopy = false)
    {
        var now = _clock.GetUtcNow();
        var ownedSpecies = forceNewCopy
            ? new HashSet<Guid>()
            : (await _db.PlayerCards.AsNoTracking().Where(pc => pc.PlayerId == playerId).Select(pc => pc.SpeciesCardId).ToListAsync(ct)).ToHashSet();

        int added = 0;
        for (int i = 0; i < ShowcasePackSpecies.Length && added < count; i++)
        {
            var spec = ShowcasePackSpecies[i];
            var species = await EnsureSpeciesExistsAsync(spec.ScientificName, spec.CommonName, spec.Family, spec.Biome, spec.Rarity, spec.Occurrences, ct);
            if (!forceNewCopy && !ownedSpecies.Add(species.Id)) continue;

            var card = new PlayerCard
            {
                PlayerId = playerId,
                SpeciesCardId = species.Id,
                CustomNickname = species.CommonName,
                Level = 1,
                ExperiencePoints = 0,
                Stage = LifeStage.Juvenile,
                State = CardState.Disponible,
                IsInActiveDeck = added < ProgressionService.MaxActiveDeckSize,
                CurrentAttack = species.BaseAttack,
                CurrentDefense = species.BaseDefense,
                CurrentSpeed = species.BaseSpeed,
                WeightKg = species.AverageWeightKg,
                PolaroidFinish = GachaService.PolaroidFinishForRarity(species.Rarity),
                ObtainedVia = "CheatStarter",
                AcquiredAt = now.AddMilliseconds(added)
            };

            if (makeTwoAdults && added < 2)
            {
                ProgressionService.ApplyCardExperience(card, ProgressionService.EvolutionXpThreshold);
            }

            _db.PlayerCards.Add(card);
            added++;
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task<SpeciesCard> EnsureSpeciesExistsAsync(
        string scientificName,
        string commonName,
        string family,
        BiomeType biome,
        CardRarity rarity,
        long occurrences,
        CancellationToken ct)
    {
        var existing = await _db.Cards.FirstOrDefaultAsync(
            c => !c.IsHybrid && c.ScientificName.ToLower() == scientificName.ToLower(), ct);

        if (existing is not null)
        {
            return existing;
        }

        var meta = ScientificSpeciesCatalog.Find(scientificName);
        var (atk, def, spd, weight) = GachaService.ComputeStatsFromRarity(rarity, scientificName);

        var species = new SpeciesCard
        {
            CommonName = meta?.CommonNameFr ?? commonName,
            ScientificName = scientificName,
            Family = meta?.Family ?? family,
            Kingdom = "Animalia",
            SourceApi = "CheatCatalog",
            ExternalId = $"cheat-{scientificName.ToLowerInvariant().Replace(' ', '-')}",
            ImageUrl = meta?.DefaultPhotoUrl ?? PythonAiClient.BuildUniqueHybridSvg(commonName, scientificName, commonName, biome.ToString(), biome.ToString(), biome.ToString(), 0.9, false, scientificName),
            CountryOrPlace = "Catalogue de test Bioma",
            ObservedDate = _clock.GetUtcNow().ToString("yyyy-MM-dd"),
            Rarity = rarity,
            ObservationCount = occurrences,
            ObservationSource = "Catalogue Bioma",
            Biome = biome,
            AverageWeightKg = meta?.WeightKg ?? weight,
            DangerScore = meta?.DangerScore ?? 35,
            HabitatDescription = meta?.HabitatDescription ?? $"Habitat naturel : {Showcase3DService.GetBiomeLabel(biome)}.",
            BiologicalDescription = meta?.BiologicalDescription ?? $"{commonName} ({scientificName}) — espèce du biome {Showcase3DService.GetBiomeLabel(biome)}.",
            BaseAttack = atk,
            BaseDefense = def,
            BaseSpeed = spd,
            CreatedAt = _clock.GetUtcNow()
        };

        _db.Cards.Add(species);
        await _db.SaveChangesAsync(ct);
        return species;
    }

    private static CheatActionResultDto DisabledResult() =>
        new(false, "Le mode Cheat Test est désactivé dans la configuration (CheatTest:Enabled = false).");
}
