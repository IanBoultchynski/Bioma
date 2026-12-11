using System.Text.Json;
using System.Collections.Concurrent;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 5 : Tirage / Gacha (US-27 à US-31) + Tirages Gratuits Temporels (Max 10, +1 toutes les 10 min).
/// - US-27 : dépense de monnaie virtuelle ou utilisation du stock de tirages gratuits
/// - US-28 : les espèces rares dans la vraie nature (occurrences API) sont les plus difficiles à obtenir
/// - US-29 : renvoie les cartes dans l'ordre pour l'animation de révélation Polaroïd
/// - US-30 : chaque carte indique clairement sa rareté (Commune → Légendaire) et sa couleur associée
/// - US-31 : multi-tirage ×10 (avec une carte Rare minimum garantie)
/// </summary>
public class GachaService : IGachaService
{
    public const int SinglePullCost = 100;
    public const int MultiPullCount = 10;
    public const int MultiPullCost = 900; // ×10 = 10 % de réduction

    public const int MaxFreePullsStock = 10;
    public const int FreePullRegenMinutes = 10;
    public const int FreePullRegenSeconds = FreePullRegenMinutes * 60;

    /// <summary>
    /// Table de probabilités par carte (poids relatifs, total = 100),
    /// inversement corrélée à l'abondance réelle dans la nature (API GBIF / iNaturalist).
    /// </summary>
    private static readonly (CardRarity Rarity, int Weight)[] DropTable =
    [
        (CardRarity.Commune, 60),
        (CardRarity.PeuCommune, 28),
        (CardRarity.Rare, 10),
        (CardRarity.Legendaire, 2)
    ];

    /// <summary>
    /// Cache dynamique alimenté en direct par les APIs GBIF &amp; iNaturalist (nombre réel d'observations dans la nature).
    /// </summary>
    private static readonly ConcurrentDictionary<string, long> LiveApiOccurrenceCounts = new(StringComparer.OrdinalIgnoreCase);

    private readonly BiomaDbContext _db;
    private readonly Random _rng;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Constructeur utilisé par l'injection de dépendances
    public GachaService(BiomaDbContext db) : this(db, Random.Shared)
    {
    }

    // Constructeur utilisé par les tests (Random avec graine fixe => résultats reproductibles)
    public GachaService(BiomaDbContext db, Random rng)
    {
        _db = db;
        _rng = rng;
    }

    public static void RegisterLiveOccurrenceCount(string scientificName, long count)
    {
        if (!string.IsNullOrWhiteSpace(scientificName) && count > 0)
        {
            LiveApiOccurrenceCounts[scientificName.Trim()] = count;
        }
    }

    /// <summary>
    /// US-28 : Convertit le nombre d'observations réelles dans la nature (issu de l'API) en niveau de rareté Bioma.
    /// </summary>
    public static CardRarity ComputeRarityFromOccurrences(long occurrenceCount) => occurrenceCount switch
    {
        >= 100_000 => CardRarity.Commune,
        >= 20_000  => CardRarity.PeuCommune,
        >= 3_500   => CardRarity.Rare,
        _          => CardRarity.Legendaire
    };

    public static (int Atk, int Def, int Spd, double WeightKg) ComputeStatsFromRarity(CardRarity rarity, string scientificName)
    {
        int hash = Math.Abs(scientificName.GetHashCode());
        int v1 = hash % 9;
        int v2 = (hash / 11) % 9;
        int v3 = (hash / 23) % 9;

        var meta = ScientificSpeciesCatalog.Find(scientificName);

        var (atk, def, spd, fallbackWeight) = rarity switch
        {
            CardRarity.Legendaire => (88 + v1, 82 + v2, 84 + v3, 45.0),
            CardRarity.Rare       => (72 + v1, 64 + v2, 68 + v3, 35.0),
            CardRarity.PeuCommune => (54 + v1, 48 + v2, 58 + v3, 12.0),
            _                     => (36 + v1, 34 + v2, 48 + v3, 5.0)
        };

        return (atk, def, spd, meta?.WeightKg ?? fallbackWeight);
    }

    public static long GetEstimatedNaturalOccurrences(string? scientificName, CardRarity rarity)
    {
        if (!string.IsNullOrWhiteSpace(scientificName) &&
            LiveApiOccurrenceCounts.TryGetValue(scientificName.Trim(), out var liveCount))
        {
            return liveCount;
        }

        return rarity switch
        {
            CardRarity.Commune    => 180_000,
            CardRarity.PeuCommune => 45_000,
            CardRarity.Rare       => 9_500,
            CardRarity.Legendaire => 1_200,
            _                     => 180_000
        };
    }

    public static double DropRateForRarity(CardRarity rarity)
    {
        int total = DropTable.Sum(d => d.Weight);
        var match = DropTable.FirstOrDefault(d => d.Rarity == rarity);
        return match.Weight > 0 ? Math.Round(match.Weight * 100.0 / total, 1) : 60.0;
    }

    public static string PolaroidFinishForRarity(CardRarity rarity) => rarity switch
    {
        CardRarity.Hybride    => "Hybride",
        CardRarity.Legendaire => "Holographique",
        CardRarity.Rare       => "Or",
        CardRarity.PeuCommune => "Bronze",
        _                     => "Standard"
    };

    /// <summary>
    /// Calcule en temps réel le stock de tirages gratuits (max 10, +1 toutes les 10 minutes)
    /// à partir de l'historique des tirages gratuits enregistrés dans Supabase PostgreSQL.
    /// </summary>
    public static (int AvailableStock, int SecondsUntilNext, DateTimeOffset? FullAtUtc) CalculateFreePullsFromTimestamps(
        IEnumerable<DateTimeOffset> recentFreePullTimes,
        DateTimeOffset nowUtc)
    {
        DateTimeOffset fullAt = DateTimeOffset.MinValue;

        foreach (var pulledAt in recentFreePullTimes.OrderBy(t => t))
        {
            var baseTime = fullAt > pulledAt ? fullAt : pulledAt;
            fullAt = baseTime.AddMinutes(FreePullRegenMinutes);

            var maxCeiling = pulledAt.AddMinutes(MaxFreePullsStock * FreePullRegenMinutes);
            if (fullAt > maxCeiling)
            {
                fullAt = maxCeiling;
            }
        }

        if (fullAt <= nowUtc)
        {
            return (MaxFreePullsStock, 0, null);
        }

        double remainingSecondsToFull = (fullAt - nowUtc).TotalSeconds;
        int missingPulls = Math.Clamp((int)Math.Ceiling(remainingSecondsToFull / FreePullRegenSeconds), 1, MaxFreePullsStock);
        int availableStock = Math.Clamp(MaxFreePullsStock - missingPulls, 0, MaxFreePullsStock);

        double secondsInCurrentCycle = remainingSecondsToFull - ((missingPulls - 1) * FreePullRegenSeconds);
        int secondsUntilNext = Math.Clamp((int)Math.Ceiling(secondsInCurrentCycle), 1, FreePullRegenSeconds);

        return (availableStock, secondsUntilNext, fullAt);
    }

    private async Task<(int AvailableStock, int SecondsUntilNext, DateTimeOffset? FullAtUtc)> GetFreePullsStateCoreAsync(
        Guid playerId,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var recentFreeTimes = await _db.GachaPulls
            .AsNoTracking()
            .Where(g => g.PlayerId == playerId && g.CurrencySpent == 0)
            .Select(g => g.PulledAt)
            .ToListAsync(ct);

        return CalculateFreePullsFromTimestamps(recentFreeTimes, nowUtc);
    }

    private sealed record PackDefinition(
        string Code,
        string Name,
        string Subtitle,
        string Description,
        string ThemeCss,
        string IconName);

    private static readonly PackDefinition[] PackDefinitions =
    [
        new("all", "Échos du vivant", "Pack Classique · Toutes espèces",
            "L'intégralité du catalogue mondial : mammifères, oiseaux, reptiles, amphibiens et espèces rares.",
            "pack-theme-all", "leaf"),
        new("predateurs", "Félins & Prédateurs", "Chasseurs, Rapaces & Apex",
            "Lions, panthères, loups, ours, aigles, hiboux, crocodiles et prédateurs à forte dangerosité.",
            "pack-theme-predateurs", "paw"),
        new("tropiques", "Canopée & Tropiques", "Jungle, Primates & Couleurs",
            "Forêts tropicales humides : primates, aras, colibris, toucans, caméléons et dendrobates.",
            "pack-theme-tropiques", "sparkles"),
        new("savane", "Savane & Désert", "Terres Arides & Grands Espaces",
            "Faune des savanes, prairies et déserts : guépards, éléphants, girafes, fennecs et reptiles arides.",
            "pack-theme-savane", "sun"),
        new("polaire", "Sommets & Grand Froid", "Glaciers, Taïga & Montagnes",
            "Espèces des hauts sommets et terres polaires : panthère des neiges, ours blanc, manchots et lynx.",
            "pack-theme-polaire", "globe"),
        new("aquatique", "Abysses & Rivières", "Océans, Lacs & Zones Humides",
            "Cétacés, tortues marines, loutres, requins, pieuvres et faune des fleuves et marais.",
            "pack-theme-aquatique", "droplet")
    ];

    public static string NormalizePackCode(string? packCode)
    {
        if (string.IsNullOrWhiteSpace(packCode)) return "all";
        var trimmed = packCode.Trim().ToLowerInvariant();
        return PackDefinitions.Any(p => p.Code == trimmed) ? trimmed : "all";
    }

    public static bool MatchesPack(SpeciesCard species, string? packCode)
    {
        var code = NormalizePackCode(packCode);
        if (code == "all") return true;

        string text = $"{species.ScientificName} {species.CommonName} {species.Family}".ToLowerInvariant();
        return code switch
        {
            "predateurs" => !IsMarinePinnipedOrCetacean(text) && (
                            text.Contains("panthera") || text.Contains("lynx") || text.Contains("felis") ||
                            text.Contains("acinonyx") || text.Contains("puma") || text.Contains("caracal") ||
                            text.Contains("leopardus") || text.Contains("leptailurus") || text.Contains("neofelis") ||
                            text.Contains("pardofelis") || text.Contains("prionailurus") || text.Contains("otocolobus") ||
                            text.Contains("canis") || text.Contains("vulpes") || text.Contains("lycaon") ||
                            text.Contains("cuon") || text.Contains("chrysocyon") || text.Contains("speothos") ||
                            text.Contains("crocuta") || text.Contains("hyaena") ||
                            text.Contains("ursus") || text.Contains("tremarctos") || text.Contains("gulo") || text.Contains("mellivora") ||
                            text.Contains("aquila") || text.Contains("haliaeetus") || text.Contains("falco") ||
                            text.Contains("bubo") || text.Contains("harpia") || text.Contains("tyto") ||
                            text.Contains("strix") || text.Contains("accipiter") || text.Contains("buteo") ||
                            text.Contains("crocodylus") || text.Contains("alligator") || text.Contains("varanus") ||
                            text.Contains("vipera") || text.Contains("naja") || text.Contains("crotalus") ||
                            text.Contains("python") || text.Contains("carcharodon") || text.Contains("sphyrna") ||
                            text.Contains("tigre") || text.Contains("lion") || text.Contains("léopard") ||
                            text.Contains("jaguar") || text.Contains("guépard") || text.Contains("panthère") ||
                            text.Contains("ocelot") || text.Contains("serval") || text.Contains("loup") ||
                            text.Contains("renard") || text.Contains("hyène") || text.Contains("coyote") ||
                            text.Contains("ours") || text.Contains("aigle") || text.Contains("faucon") ||
                            text.Contains("hibou") || text.Contains("chouette") || text.Contains("pygargue") ||
                            text.Contains("crocodile") || text.Contains("varan") || text.Contains("requin")),
            "tropiques" => species.Biome == BiomeType.ForetTropicale ||
                           text.Contains("pongo") || text.Contains("gorilla") || text.Contains("lemur") ||
                           text.Contains("mandrillus") || text.Contains("ara ") || text.Contains("ramphastos") ||
                           text.Contains("dendrobates") || text.Contains("chamaeleo") || text.Contains("furcifer") ||
                           text.Contains("colibri") || text.Contains("perroquet") || text.Contains("toucan") ||
                           text.Contains("paresseux") || text.Contains("morpho"),
            "savane" => species.Biome is BiomeType.Savane or BiomeType.Desert,
            "polaire" => !text.Contains("sciurus") && !text.Contains("écureuil") && !text.Contains("tamias") &&
                         (species.Biome is BiomeType.Toundra or BiomeType.Montagne ||
                          text.Contains("maritimus") || text.Contains("polaire") || text.Contains("arctique") ||
                          text.Contains("uncia") || text.Contains("neige") || text.Contains("rangifer") ||
                          text.Contains("renne") || text.Contains("caribou") || text.Contains("alces") ||
                          text.Contains("orignal") || text.Contains("gulo") || text.Contains("glouton") ||
                          text.Contains("rupicapra") || text.Contains("chamois") || text.Contains("ibex") ||
                          text.Contains("bouquetin") || text.Contains("scandiacus") || text.Contains("harfang") ||
                          text.Contains("aptenodytes") || text.Contains("manchot") || text.Contains("fratercula") ||
                          text.Contains("macareux") || text.Contains("ovibos") || text.Contains("monodon") ||
                          text.Contains("delphinapterus") || text.Contains("lynx") || text.Contains("canis lupus") ||
                          text.Contains("ursus arctos") || text.Contains("budorcas") || text.Contains("takin")),
            "aquatique" => species.Biome is BiomeType.MilieuMarin or BiomeType.EauDouce or BiomeType.ZoneHumide ||
                           IsMarinePinnipedOrCetacean(text),
            _ => true
        };
    }

    private static bool IsMarinePinnipedOrCetacean(string lowerText) =>
        lowerText.Contains("otarie") || lowerText.Contains("phoque") || lowerText.Contains("morse") ||
        lowerText.Contains("arctocephalus") || lowerText.Contains("zalophus") || lowerText.Contains("phoca") ||
        lowerText.Contains("dauphin") || lowerText.Contains("baleine") || lowerText.Contains("orque") ||
        lowerText.Contains("lamantin") || lowerText.Contains("dugong");

    public async Task<GachaBannerDto> GetBannerAsync(Guid playerId, CancellationToken ct = default, string? packCode = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            string activePack = NormalizePackCode(packCode);

            var currency = await _db.Players
                .AsNoTracking()
                .Where(p => p.Id == playerId)
                .Select(p => p.VirtualCurrency)
                .FirstOrDefaultAsync(ct);

            var allPool = await DrawablePool()
                .AsNoTracking()
                .ToListAsync(ct);

            var catalogueUnique = allPool
                .GroupBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            // Espèces bloquées : absentes des tirages tant qu'une expédition ne les a pas débloquées
            var unlockedNames = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(_db, playerId, ct);
            var uniquePool = catalogueUnique
                .Where(s => SpeciesUnlockRules.IsDrawableFor(s, unlockedNames))
                .ToList();
            int stillLocked = catalogueUnique.Count - uniquePool.Count;

            var packs = PackDefinitions
                .Select(p => new GachaPackInfoDto(
                    p.Code,
                    p.Name,
                    p.Subtitle,
                    p.Description,
                    p.ThemeCss,
                    p.IconName,
                    uniquePool.Count(s => MatchesPack(s, p.Code))))
                .ToList();

            int activePackCount = packs.FirstOrDefault(p => p.Code == activePack)?.SpeciesCount ?? uniquePool.Count;
            if (activePackCount == 0) activePackCount = uniquePool.Count;

            var (freeAvailable, secondsUntilNext, fullAtUtc) = await GetFreePullsStateCoreAsync(playerId, DateTimeOffset.UtcNow, ct);

            int totalWeight = DropTable.Sum(d => d.Weight);
            var odds = DropTable
                .Select(d => new GachaOddsDto(d.Rarity, RarityLabel(d.Rarity), Math.Round(d.Weight * 100.0 / totalWeight, 1)))
                .ToList();

            return new GachaBannerDto(
                SinglePullCost,
                MultiPullCost,
                MultiPullCount,
                currency,
                activePackCount,
                odds,
                freeAvailable,
                MaxFreePullsStock,
                FreePullRegenMinutes,
                secondsUntilNext,
                fullAtUtc,
                packs,
                activePack,
                stillLocked);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<GachaPullResultDto> PullFreeAsync(Guid playerId, int count = 1, CancellationToken ct = default, Guid? requestId = null, string? packCode = null)
        => DrawAsync(playerId, count, true, requestId ?? Guid.NewGuid(), NormalizePackCode(packCode), ct);

    public Task<GachaPullResultDto> PullAsync(Guid playerId, int count, CancellationToken ct = default, Guid? requestId = null, string? packCode = null)
        => DrawAsync(playerId, count, false, requestId ?? Guid.NewGuid(), NormalizePackCode(packCode), ct);

    private sealed record DrawReceipt(int Count, bool Free, GachaPullResultDto Result);

    private async Task<GachaPullResultDto> DrawAsync(Guid playerId, int count, bool free, Guid requestId, string packCode, CancellationToken ct)
    {
        if (count < 1 || count > MultiPullCount || (!free && count != 1 && count != MultiPullCount))
            return Fail("Nombre de tirages invalide.", 0);
        await _gate.WaitAsync(ct);
        try
        {
            await using var transaction = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var key = $"draw/{playerId}/{requestId}";
            var saved = await _db.PlayerOperations.FindAsync([key], ct);
            if (saved != null)
            {
                var receipt = JsonSerializer.Deserialize<DrawReceipt>(saved.Payload)!;
                return receipt.Count == count && receipt.Free == free ? receipt.Result : Fail("Identifiant de tirage déjà utilisé.", 0);
            }
            var player = await _db.Players.FindAsync([playerId], ct);
            if (player == null) return Fail("Joueur introuvable.", 0);
            var now = DateTimeOffset.UtcNow;
            if (free)
            {
                var stock = await GetFreePullsStateCoreAsync(playerId, now, ct);
                if (stock.AvailableStock < count)
                    return new(false, "Stock de tirages gratuits insuffisant.", 0, player.VirtualCurrency, [], stock.AvailableStock, stock.SecondsUntilNext, stock.FullAtUtc);
            }
            else if (player.VirtualCurrency < (count == 1 ? SinglePullCost : MultiPullCost))
                return Fail("Solde insuffisant.", player.VirtualCurrency);

            var result = await ExecutePullCoreAsync(player, count, free, now, packCode, ct);
            if (!result.Success) return result;
            _db.PlayerOperations.Add(new() { Id = key, Payload = JsonSerializer.Serialize(new DrawReceipt(count, free, result)) });
            await _db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return result;
        }
        finally { _gate.Release(); }
    }

    private async Task<GachaPullResultDto> ExecutePullCoreAsync(
        PlayerProfile player,
        int count,
        bool isFreePull,
        DateTimeOffset nowUtc,
        string packCode,
        CancellationToken ct)
    {
        var pool = await DrawablePool().AsNoTracking().ToListAsync(ct);
        if (pool.Count == 0)
        {
            return Fail("Le catalogue d'espèces est vide : ajoutez des espèces depuis l'explorateur.", player.VirtualCurrency);
        }

        var unlockedNames = await SpeciesUnlockRules.GetUnlockedScientificNamesAsync(_db, player.Id, ct);
        var allUnique = pool
            .GroupBy(s => s.ScientificName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Where(s => SpeciesUnlockRules.IsDrawableFor(s, unlockedNames))
            .ToList();
        if (allUnique.Count == 0)
        {
            return Fail("Aucune espèce disponible au tirage : débloquez des espèces en expédition.", player.VirtualCurrency);
        }

        var filteredPool = packCode == "all"
            ? allUnique
            : allUnique.Where(s => MatchesPack(s, packCode)).ToList();

        // Repli de sécurité si un pack spécialisé est trop petit sur une base de test minimale
        var uniquePool = filteredPool.Count >= 3 ? filteredPool : allUnique;

        var poolByRarity = uniquePool
            .GroupBy(s => s.Rarity)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ownedSpeciesIds = (await _db.PlayerCards
                .AsNoTracking()
                .Where(pc => pc.PlayerId == player.Id)
                .Select(pc => pc.SpeciesCardId)
                .ToListAsync(ct))
            .ToHashSet();

        var rolledRarities = Enumerable.Range(0, count).Select(_ => RollRarity()).ToList();

        var selected = rolledRarities.Select(r => PickSpecies(poolByRarity, r)).ToList();
        if (count == MultiPullCount && selected.All(c => c.Rarity < CardRarity.Rare))
        {
            var eligible = uniquePool.Where(c => c.Rarity >= CardRarity.Rare).ToList();
            if (eligible.Count == 0) return Fail("Tirage ×10 indisponible : aucune espèce rare ou légendaire.", player.VirtualCurrency);
            selected[_rng.Next(count)] = eligible[_rng.Next(eligible.Count)];
        }

        int totalCost = isFreePull ? 0 : (count == 1 ? SinglePullCost : MultiPullCost);
        int costPerCard = isFreePull ? 0 : (totalCost / count);

        if (!isFreePull)
        {
            player.VirtualCurrency -= totalCost;
        }
        player.LastCloudSyncAt = nowUtc;

        var drawnCards = new List<GachaDrawnCardDto>();
        for (int i = 0; i < rolledRarities.Count; i++)
        {
            var species = selected[i];
            long naturalOccurrences = species.ObservationCount ?? GetEstimatedNaturalOccurrences(species.ScientificName, species.Rarity);
            double dropRate = DropRateForRarity(species.Rarity);

            var playerCard = new PlayerCard
            {
                PlayerId = player.Id,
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
                PolaroidFinish = PolaroidFinishForRarity(species.Rarity),
                ObtainedVia = "Gacha",
                AcquiredAt = nowUtc.AddMilliseconds(i)
            };
            _db.PlayerCards.Add(playerCard);

            _db.GachaPulls.Add(new GachaPullRecord
            {
                PlayerId = player.Id,
                PlayerCardId = playerCard.Id,
                Rarity = species.Rarity,
                CurrencySpent = costPerCard,
                IsMultiPull = count > 1,
                PulledAt = nowUtc.AddMilliseconds(i)
            });

            bool isNew = ownedSpeciesIds.Add(species.Id);
            drawnCards.Add(new GachaDrawnCardDto(
                playerCard.Id,
                species.Id,
                species.CommonName,
                species.ScientificName,
                species.Family,
                species.ImageUrl,
                species.Rarity,
                RarityLabel(species.Rarity),
                isNew,
                naturalOccurrences,
                dropRate,
                playerCard.CurrentAttack,
                playerCard.CurrentDefense,
                playerCard.CurrentSpeed,
                playerCard.IsInActiveDeck, species.ObservationSource ?? "Estimation"));
        }

        await _db.SaveChangesAsync(ct);

        var (freeAvailable, secondsUntilNext, fullAtUtc) = await GetFreePullsStateCoreAsync(player.Id, nowUtc, ct);

        return new GachaPullResultDto(
            true,
            $"{count} carte(s) ajoutée(s) à l'inventaire de {player.Username}.",
            totalCost,
            player.VirtualCurrency,
            drawnCards,
            freeAvailable,
            secondsUntilNext,
            fullAtUtc);
    }

    public static string RarityLabel(CardRarity rarity) => rarity switch
    {
        CardRarity.Commune => "Commune",
        CardRarity.PeuCommune => "Peu commune",
        CardRarity.Rare => "Rare",
        CardRarity.Legendaire => "Légendaire",
        CardRarity.Hybride => "Hybride",
        _ => rarity.ToString()
    };

    private IQueryable<SpeciesCard> DrawablePool() =>
        _db.Cards.Where(c => !c.IsHybrid && c.SourceApi != "Laboratoire");

    private CardRarity RollRarity()
    {
        int totalWeight = DropTable.Sum(d => d.Weight);
        int roll = _rng.Next(totalWeight);
        int cumulative = 0;

        foreach (var (rarity, weight) in DropTable)
        {
            cumulative += weight;
            if (roll < cumulative)
            {
                return rarity;
            }
        }

        return CardRarity.Commune;
    }

    private SpeciesCard PickSpecies(Dictionary<CardRarity, List<SpeciesCard>> poolByRarity, CardRarity wanted)
    {
        var fallbackOrder = Enum.GetValues<CardRarity>()
            .Where(r => r != CardRarity.Hybride)
            .OrderBy(r => r > wanted)
            .ThenBy(r => Math.Abs((int)r - (int)wanted));

        foreach (var rarity in fallbackOrder)
        {
            if (poolByRarity.TryGetValue(rarity, out var candidates) && candidates.Count > 0)
            {
                return candidates[_rng.Next(candidates.Count)];
            }
        }

        throw new InvalidOperationException("Catalogue vide.");
    }

    private static GachaPullResultDto Fail(string message, int currency) =>
        new(false, message, 0, currency, new List<GachaDrawnCardDto>());
}
