using System.Text.Json;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 10 : Batailles 1v1 Scientifiques, Résolution Poids/Dangerosité/Biome, Classement Elo &amp; Historique (US-55 à US-60).
/// Protégé contre la double soumission de match, le double calcul Elo et l'engagement de cartes indisponibles.
/// </summary>
public sealed class BattleService : IBattleService
{
    public const int EloKFactor = 32;
    private static readonly Guid RangerBotId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BattleService(
        BiomaDbContext db,
        IUserProfileService userService,
        TimeProvider? clock = null)
    {
        _db = db;
        _userService = userService;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<BattleArenaOverviewDto> GetArenaOverviewAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
            if (profile is null)
            {
                return new BattleArenaOverviewDto(1000, 0, 0, ProgressionService.MaxActiveDeckSize, new(), new(), new(), new());
            }

            var eligible = profile.Inventory
                .Where(c => c.State.Equals(nameof(CardState.Disponible), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var activeDeck = eligible.Where(c => c.IsInActiveDeck).Take(ProgressionService.MaxActiveDeckSize).ToList();

            var opponents = await LoadAvailableOpponentsAsync(playerId, profile.Stats.EloRating, ct);
            var history = await LoadMatchHistoryAsync(playerId, ct);

            return new BattleArenaOverviewDto(
                profile.Stats.EloRating,
                profile.Stats.TotalVictories,
                profile.Stats.TotalDefeats,
                ProgressionService.MaxActiveDeckSize,
                activeDeck,
                eligible,
                opponents,
                history);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BattleOpponentDto?> FindOpponentAsync(Guid playerId, CancellationToken ct = default)
    {
        var overview = await GetArenaOverviewAsync(playerId, ct);
        return overview.AvailableOpponents.FirstOrDefault();
    }

    public static double CalculateScientificCombatPower(
        int attack,
        int defense,
        int speed,
        double weightKg,
        int dangerScore,
        BiomeType animalBiome,
        BiomeType arenaBiome)
    {
        // US-57 : Impact tactique réel du Poids (masse logarithmique), de la Dangerosité et du Biome réel
        double statBase = attack * 0.42 + defense * 0.33 + speed * 0.25;
        double weightImpact = Math.Log(1.0 + Math.Max(0.05, weightKg)) * 6.5;
        double dangerImpact = Math.Clamp(dangerScore, 1, 100) * 0.45;

        double biomeFactor = 1.0;
        if (animalBiome == arenaBiome)
        {
            biomeFactor = 1.25; // +25% bonus d'adaptation dans son biome naturel
        }
        else if (IsIncompatibleBiome(animalBiome, arenaBiome))
        {
            biomeFactor = 0.88; // -12% malus en milieu hostile extrême
        }

        return Math.Round((statBase + weightImpact + dangerImpact) * biomeFactor, 2);
    }

    public static (int DeltaA, int DeltaB) ComputeEloDeltas(int eloA, int eloB, BattleOutcome outcomeForA)
    {
        // US-58 : Formule Elo officielle
        double expectedA = 1.0 / (1.0 + Math.Pow(10.0, (eloB - eloA) / 400.0));
        double actualA = outcomeForA switch
        {
            BattleOutcome.Victoire => 1.0,
            BattleOutcome.Defaite => 0.0,
            _ => 0.5
        };

        int deltaA = (int)Math.Round(EloKFactor * (actualA - expectedA));
        if (outcomeForA == BattleOutcome.Victoire && deltaA < 8) deltaA = 8;
        if (outcomeForA == BattleOutcome.Defaite && deltaA > -8) deltaA = -8;
        return (deltaA, -deltaA);
    }

    private sealed record BattleReceipt(
        Guid MatchId,
        string OpponentUsername,
        string OpponentAvatarUrl,
        BiomeType ArenaBiome,
        BattleOutcome Outcome,
        int EloBefore,
        int EloAfter,
        int EloDelta,
        int RewardCurrency,
        int RewardXp,
        List<BattleRoundLogDto> Rounds,
        string Message
    );

    public async Task<BattleMatchResultDto> StartAndResolveMatchAsync(StartBattleRequestDto request, CancellationToken ct = default)
    {
        string? opId = request.RequestId.HasValue
            ? $"battle/{request.PlayerId}/{request.RequestId.Value}"
            : null;

        await _gate.WaitAsync(ct);
        try
        {
            // Détermine l'adversaire hors verrou pour ordonner les verrous Guid sans deadlock
            Guid targetOpponentId = request.OpponentPlayerId ?? Guid.Empty;
            if (targetOpponentId == Guid.Empty || targetOpponentId == request.PlayerId)
            {
                var mePreview = await _db.Players.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);
                if (mePreview is null)
                {
                    return FailMatch("Profil joueur introuvable.");
                }

                var candidates = await _db.Players
                    .AsNoTracking()
                    .Include(p => p.InventoryCards)
                    .Where(p => p.Id != request.PlayerId && p.InventoryCards.Any(c => c.State == CardState.Disponible))
                    .ToListAsync(ct);

                var bestHuman = candidates
                    .OrderBy(p => Math.Abs(p.EloRating - mePreview.EloRating))
                    .FirstOrDefault();

                targetOpponentId = bestHuman?.Id ?? RangerBotId;
            }

            bool isBotOpponent = targetOpponentId == RangerBotId || !await _db.Players.AsNoTracking().AnyAsync(p => p.Id == targetOpponentId, ct);

            await using var tx = isBotOpponent
                ? await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct)
                : await PlayerTransactions.BeginPairAsync(_db, request.PlayerId, targetOpponentId, ct);

            if (opId is not null)
            {
                var cached = await PlayerTransactions.TryGetReceiptAsync<BattleReceipt>(_db, opId, ct);
                if (cached is not null)
                {
                    var cachedProfile = await _userService.GetProfileWithInventoryAsync(request.PlayerId, ct);
                    return new BattleMatchResultDto(
                        true,
                        cached.Message,
                        cached.MatchId,
                        cached.OpponentUsername,
                        cached.OpponentAvatarUrl,
                        cached.ArenaBiome,
                        Showcase3DService.GetBiomeLabel(cached.ArenaBiome),
                        cached.Outcome,
                        cached.EloBefore,
                        cached.EloAfter,
                        cached.EloDelta,
                        cached.RewardCurrency,
                        cached.RewardXp,
                        cached.Rounds,
                        cachedProfile);
                }
            }

            var player = await _db.Players
                .Include(p => p.InventoryCards)
                    .ThenInclude(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);

            if (player is null)
            {
                return FailMatch("Profil joueur introuvable.");
            }

            var now = _clock.GetUtcNow();
            foreach (var c in player.InventoryCards)
            {
                ProgressionService.AutoRefreshRestState(c, now);
            }

            // US-56 & Sécurité Concurrence : Vérifie sous verrou que les cartes du deck sont bien Disponible (ni en expédition, ni au repos)
            var myDeck = player.InventoryCards
                .Where(c => c.IsInActiveDeck && c.State == CardState.Disponible)
                .OrderByDescending(c => c.CurrentAttack + c.CurrentDefense + c.CurrentSpeed)
                .Take(ProgressionService.MaxActiveDeckSize)
                .ToList();

            if (myDeck.Count == 0)
            {
                return FailMatch("Votre Deck actif ne contient aucune carte disponible. Équipez au moins une carte disponible avant de lancer un duel (US-56).");
            }

            PlayerProfile? opponentEntity = null;
            string opponentUsername;
            string opponentAvatar;
            int opponentElo;
            List<(string Name, double WeightKg, int Danger, BiomeType Biome, int Atk, int Def, int Spd)> oppLineup;

            if (!isBotOpponent)
            {
                opponentEntity = await _db.Players
                    .Include(p => p.InventoryCards)
                        .ThenInclude(pc => pc.SpeciesCard)
                    .FirstOrDefaultAsync(p => p.Id == targetOpponentId, ct);
            }

            if (opponentEntity is not null)
            {
                var oppCards = opponentEntity.InventoryCards
                    .Where(c => c.State == CardState.Disponible)
                    .OrderByDescending(c => c.IsInActiveDeck)
                    .ThenByDescending(c => c.CurrentAttack + c.CurrentDefense)
                    .Take(myDeck.Count)
                    .ToList();

                if (oppCards.Count > 0)
                {
                    opponentUsername = opponentEntity.Username;
                    opponentAvatar = string.IsNullOrWhiteSpace(opponentEntity.AvatarUrl)
                        ? UserProfileService.BuildDefaultAvatarSvg(opponentEntity.Username)
                        : opponentEntity.AvatarUrl;
                    opponentElo = opponentEntity.EloRating;
                    oppLineup = oppCards.Select(oc =>
                    {
                        var sp = oc.SpeciesCard;
                        var meta = ScientificSpeciesCatalog.Find(sp?.ScientificName);
                        var b = sp?.IsHybrid == true ? sp.Biome : Showcase3DService.ResolveBiomeForSpecies(sp?.ScientificName ?? "", sp?.CommonName, sp?.Latitude);
                        return (
                            sp?.CommonName ?? "Créature",
                            oc.WeightKg,
                            sp?.DangerScore > 0 ? sp.DangerScore : (meta?.DangerScore ?? 30),
                            b,
                            oc.CurrentAttack,
                            oc.CurrentDefense,
                            oc.CurrentSpeed
                        );
                    }).ToList();
                }
                else
                {
                    opponentEntity = null;
                    (opponentUsername, opponentAvatar, opponentElo, oppLineup) = BuildRangerBotLineup(player.EloRating, myDeck.Count);
                }
            }
            else
            {
                (opponentUsername, opponentAvatar, opponentElo, oppLineup) = BuildRangerBotLineup(player.EloRating, myDeck.Count);
            }

            // Sélection déterministe ou choisie du biome d'arène
            var arenaBiomes = new[]
            {
                BiomeType.ForetTemperee, BiomeType.Savane, BiomeType.Taiga,
                BiomeType.Montagne, BiomeType.Toundra, BiomeType.MilieuMarin, BiomeType.Desert
            };
            var arenaBiome = request.PreferredArenaBiome
                ?? arenaBiomes[Math.Abs(HashCode.Combine(player.Id, now.Ticks / TimeSpan.TicksPerSecond)) % arenaBiomes.Length];
            string arenaLabel = Showcase3DService.GetBiomeLabel(arenaBiome);

            int roundCount = Math.Min(myDeck.Count, oppLineup.Count);
            var rounds = new List<BattleRoundLogDto>(roundCount);
            int playerRoundWins = 0;
            int oppRoundWins = 0;
            double totalPlayerScore = 0;
            double totalOppScore = 0;

            for (int i = 0; i < roundCount; i++)
            {
                var mc = myDeck[i];
                var msp = mc.SpeciesCard;
                var mMeta = ScientificSpeciesCatalog.Find(msp?.ScientificName);
                var myBiome = msp?.IsHybrid == true
                    ? msp.Biome
                    : Showcase3DService.ResolveBiomeForSpecies(msp?.ScientificName ?? "", msp?.CommonName, msp?.Latitude);
                int myDanger = msp?.DangerScore > 0 ? msp.DangerScore : (mMeta?.DangerScore ?? 28);

                var oc = oppLineup[i];

                double pScore = CalculateScientificCombatPower(mc.CurrentAttack, mc.CurrentDefense, mc.CurrentSpeed, mc.WeightKg, myDanger, myBiome, arenaBiome);
                double oScore = CalculateScientificCombatPower(oc.Atk, oc.Def, oc.Spd, oc.WeightKg, oc.Danger, oc.Biome, arenaBiome);

                totalPlayerScore += pScore;
                totalOppScore += oScore;

                string winnerSide;
                if (Math.Abs(pScore - oScore) < 0.5)
                {
                    winnerSide = "DRAW";
                }
                else if (pScore > oScore)
                {
                    winnerSide = "PLAYER";
                    playerRoundWins++;
                }
                else
                {
                    winnerSide = "OPPONENT";
                    oppRoundWins++;
                }

                string roundSummary =
                    $"Manche {i + 1} ({arenaLabel}) : {msp?.CommonName} ({mc.WeightKg:0.#} kg, danger {myDanger}/100{(myBiome == arenaBiome ? ", +25% biome natal" : "")} -> {pScore:0.0} pts) " +
                    $"vs {oc.Name} ({oc.WeightKg:0.#} kg, danger {oc.Danger}/100{(oc.Biome == arenaBiome ? ", +25% biome natal" : "")} -> {oScore:0.0} pts).";

                rounds.Add(new BattleRoundLogDto(
                    i + 1,
                    msp?.CommonName ?? "Animal",
                    mc.WeightKg,
                    myDanger,
                    Showcase3DService.GetBiomeLabel(myBiome),
                    myBiome == arenaBiome,
                    pScore,
                    oc.Name,
                    oc.WeightKg,
                    oc.Danger,
                    Showcase3DService.GetBiomeLabel(oc.Biome),
                    oc.Biome == arenaBiome,
                    oScore,
                    winnerSide,
                    roundSummary));
            }

            BattleOutcome outcome;
            if (playerRoundWins > oppRoundWins || (playerRoundWins == oppRoundWins && totalPlayerScore > totalOppScore + 0.5))
                outcome = BattleOutcome.Victoire;
            else if (oppRoundWins > playerRoundWins || (playerRoundWins == oppRoundWins && totalOppScore > totalPlayerScore + 0.5))
                outcome = BattleOutcome.Defaite;
            else
                outcome = BattleOutcome.Egalite;

            int eloBefore = player.EloRating;
            var (deltaA, deltaB) = ComputeEloDeltas(player.EloRating, opponentElo, outcome);
            player.EloRating = Math.Max(100, player.EloRating + deltaA);

            if (outcome == BattleOutcome.Victoire) player.TotalVictories++;
            else if (outcome == BattleOutcome.Defaite) player.TotalDefaatsSafeIncrement();

            if (opponentEntity is not null)
            {
                opponentEntity.EloRating = Math.Max(100, opponentEntity.EloRating + deltaB);
                if (outcome == BattleOutcome.Victoire) opponentEntity.TotalDefeats++;
                else if (outcome == BattleOutcome.Defaite) opponentEntity.TotalVictories++;
            }

            int rewardCurrency = outcome switch { BattleOutcome.Victoire => 70, BattleOutcome.Egalite => 30, _ => 15 };
            int rewardXp = outcome switch { BattleOutcome.Victoire => 45, BattleOutcome.Egalite => 25, _ => 15 };
            int cardXp = outcome == BattleOutcome.Victoire ? 20 : 10;

            player.VirtualCurrency += rewardCurrency;
            player.ExperiencePoints += rewardXp;
            player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));

            foreach (var deckCard in myDeck)
            {
                ProgressionService.ApplyCardExperience(deckCard, cardXp);
            }

            string summaryHeader = $"{outcome} contre {opponentUsername} dans l'arène {arenaLabel} ({playerRoundWins}-{oppRoundWins} · {(deltaA >= 0 ? "+" : "")}{deltaA} Elo)";
            var matchRecord = new BattleMatch
            {
                PlayerAId = player.Id,
                PlayerBId = opponentEntity?.Id ?? RangerBotId,
                ArenaBiome = arenaBiome,
                OutcomeForPlayerA = outcome,
                EloDeltaPlayerA = deltaA,
                EloDeltaPlayerB = deltaB,
                BattleSummaryLog = JsonSerializer.Serialize(new { Opponent = opponentUsername, Header = summaryHeader, Rounds = rounds }),
                PlayedAt = now
            };
            _db.BattleMatches.Add(matchRecord);

            string uiMessage = outcome switch
            {
                BattleOutcome.Victoire => $"Victoire tactique contre {opponentUsername} ! +{deltaA} Elo ({player.EloRating}), +{rewardCurrency} crédits & +{rewardXp} XP !",
                BattleOutcome.Defaite => $"Défaite face à {opponentUsername} ({deltaA} Elo -> {player.EloRating}). Vos animaux gagnent +{cardXp} XP d'expérience de combat.",
                _ => $"Égalité serrée face à {opponentUsername} ({(deltaA >= 0 ? "+" : "")}{deltaA} Elo) · +{rewardCurrency} crédits !"
            };

            var receipt = new BattleReceipt(
                matchRecord.Id,
                opponentUsername,
                opponentAvatar,
                arenaBiome,
                outcome,
                eloBefore,
                player.EloRating,
                deltaA,
                rewardCurrency,
                rewardXp,
                rounds,
                uiMessage);

            if (opId is not null)
            {
                PlayerTransactions.WriteReceipt(_db, opId, receipt);
            }

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            var updatedProfile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
            return new BattleMatchResultDto(
                true,
                uiMessage,
                matchRecord.Id,
                opponentUsername,
                opponentAvatar,
                arenaBiome,
                arenaLabel,
                outcome,
                eloBefore,
                player.EloRating,
                deltaA,
                rewardCurrency,
                rewardXp,
                rounds,
                updatedProfile);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<BattleOpponentDto>> LoadAvailableOpponentsAsync(Guid playerId, int playerElo, CancellationToken ct)
    {
        var others = await _db.Players
            .AsNoTracking()
            .Include(p => p.InventoryCards)
                .ThenInclude(pc => pc.SpeciesCard)
            .Where(p => p.Id != playerId)
            .ToListAsync(ct);

        var result = new List<BattleOpponentDto>();
        foreach (var p in others.OrderBy(x => Math.Abs(x.EloRating - playerElo)).Take(6))
        {
            var available = p.InventoryCards
                .Where(c => c.State == CardState.Disponible)
                .OrderByDescending(c => c.IsInActiveDeck)
                .ThenByDescending(c => c.CurrentAttack + c.CurrentDefense)
                .Take(ProgressionService.MaxActiveDeckSize)
                .ToList();

            if (available.Count == 0) continue;

            var oppProfile = await _userService.GetProfileWithInventoryAsync(p.Id, ct);
            var preview = oppProfile?.Inventory
                .Where(c => available.Any(a => a.Id == c.Id))
                .Take(ProgressionService.MaxActiveDeckSize)
                .ToList() ?? new List<PlayerCardDto>();

            result.Add(new BattleOpponentDto(
                p.Id,
                p.Username,
                string.IsNullOrWhiteSpace(p.AvatarUrl) ? UserProfileService.BuildDefaultAvatarSvg(p.Username) : p.AvatarUrl,
                p.EloRating,
                p.TotalVictories,
                p.TotalDefeats,
                false,
                preview));
        }

        // Toujours proposer également un Ranger naturaliste IA d'entraînement classé proche du joueur
        result.Add(new BattleOpponentDto(
            RangerBotId,
            "Ranger Darwin (IA)",
            UserProfileService.BuildDefaultAvatarSvg("RD"),
            Math.Max(900, playerElo - 15),
            12,
            10,
            true,
            new List<PlayerCardDto>()));

        return result;
    }

    private async Task<List<BattleMatchHistoryDto>> LoadMatchHistoryAsync(Guid playerId, CancellationToken ct)
    {
        var matches = await _db.BattleMatches
            .AsNoTracking()
            .Where(m => m.PlayerAId == playerId || m.PlayerBId == playerId)
            .OrderByDescending(m => m.PlayedAt)
            .Take(12)
            .ToListAsync(ct);

        var otherIds = matches
            .Select(m => m.PlayerAId == playerId ? m.PlayerBId : m.PlayerAId)
            .Where(id => id != RangerBotId)
            .Distinct()
            .ToList();

        var names = await _db.Players
            .AsNoTracking()
            .Where(p => otherIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Username, ct);

        return matches.Select(m =>
        {
            bool isPlayerA = m.PlayerAId == playerId;
            Guid oppId = isPlayerA ? m.PlayerBId : m.PlayerAId;
            string oppName = oppId == RangerBotId
                ? "Ranger Darwin (IA)"
                : (names.TryGetValue(oppId, out var n) ? n : "Adversaire");

            var outcome = isPlayerA
                ? m.OutcomeForPlayerA
                : m.OutcomeForPlayerA switch
                {
                    BattleOutcome.Victoire => BattleOutcome.Defaite,
                    BattleOutcome.Defaite => BattleOutcome.Victoire,
                    _ => BattleOutcome.Egalite
                };

            int delta = isPlayerA ? m.EloDeltaPlayerA : m.EloDeltaPlayerB;
            string summary = $"{outcome} vs {oppName} · Arène {Showcase3DService.GetBiomeLabel(m.ArenaBiome)} ({(delta >= 0 ? "+" : "")}{delta} Elo)";

            return new BattleMatchHistoryDto(
                m.Id,
                oppName,
                m.ArenaBiome,
                Showcase3DService.GetBiomeLabel(m.ArenaBiome),
                outcome,
                delta,
                summary,
                m.PlayedAt);
        }).ToList();
    }

    private static (string Name, string Avatar, int Elo, List<(string Name, double WeightKg, int Danger, BiomeType Biome, int Atk, int Def, int Spd)> Cards) BuildRangerBotLineup(int playerElo, int count)
    {
        var pool = new (string Name, double Weight, int Danger, BiomeType Biome, int Atk, int Def, int Spd)[]
        {
            ("Loup gris", 45.0, 72, BiomeType.Taiga, 62, 54, 66),
            ("Pygargue à tête blanche", 5.2, 52, BiomeType.ForetTemperee, 58, 46, 74),
            ("Renard roux", 7.5, 25, BiomeType.ForetTemperee, 44, 38, 58)
        };

        return (
            "Ranger Darwin (IA)",
            UserProfileService.BuildDefaultAvatarSvg("RD"),
            Math.Max(900, playerElo - 15),
            pool.Take(Math.Clamp(count, 1, 3)).ToList());
    }

    private static bool IsIncompatibleBiome(BiomeType animalBiome, BiomeType arenaBiome)
    {
        if (animalBiome == BiomeType.Toundra && (arenaBiome == BiomeType.Desert || arenaBiome == BiomeType.Savane)) return true;
        if (animalBiome == BiomeType.Desert && (arenaBiome == BiomeType.Toundra || arenaBiome == BiomeType.MilieuMarin)) return true;
        if (animalBiome == BiomeType.MilieuMarin && arenaBiome == BiomeType.Desert) return true;
        return false;
    }

    private static BattleMatchResultDto FailMatch(string message) => new(
        false, message, null, string.Empty, string.Empty, BiomeType.ForetTemperee,
        Showcase3DService.GetBiomeLabel(BiomeType.ForetTemperee), BattleOutcome.EnCours,
        1000, 1000, 0, 0, 0, new(), null);
}

internal static class PlayerProfileBattleExtensions
{
    public static void TotalDefaatsSafeIncrement(this PlayerProfile profile)
    {
        profile.TotalDefeats++;
    }
}
