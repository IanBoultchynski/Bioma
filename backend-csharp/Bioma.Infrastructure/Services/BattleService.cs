using System.Text.Json;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 10 : Batailles 1v1 Scientifiques unifiées (US-55 à US-60).
/// - Moteur de combat PV tour par tour (poids, dangerosité, critiques, matrice d'affinité biome)
/// - Présence en ligne temps réel, recherche d'adversaires par pseudo &amp; bot d'entraînement Ranger Darwin (IA)
/// - Idempotence transactionnelle anti double-soumission / double calcul Elo (PlayerOperation + verrous ordonnés)
/// - Récompenses de combat (crédits, XP joueur &amp; XP des cartes engagées avec évolution Juvénile → Adulte)
/// - Support complet des espèces naturelles et Hybrides (CardRarity.Hybride)
/// - Historique symétrique dépliable &amp; Classement Elo mondial
/// </summary>
public class BattleService : IBattleService
{
    public const int MaxTeamSize = 8;
    public const int EloKFactor = 32;
    public const int MinEloRating = 100;
    public const int MaxRounds = 30;
    public static readonly Guid RangerBotId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
    private static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(2);
    private const string OnlineKeyPrefix = "battle-online/";

    private static readonly SemaphoreSlim InMemoryGate = new(1, 1);

    private readonly BiomaDbContext _db;
    private readonly Random _rng;
    private readonly TimeProvider _clock;

    public BattleService(BiomaDbContext db) : this(db, Random.Shared, TimeProvider.System)
    {
    }

    public BattleService(BiomaDbContext db, Random rng, TimeProvider? clock = null)
    {
        _db = db;
        _rng = rng;
        _clock = clock ?? TimeProvider.System;
    }

    private sealed record BattleMatchLogPayload(
        string ScientificSummary,
        List<string> PlayerACardNames,
        List<string> PlayerBCardNames,
        List<BattleRoundLogDto> Rounds
    );

    private sealed class CombatFighter
    {
        public required BattleDeckCardDto Card { get; init; }
        public int MaxHp { get; init; }
        public int CurrentHp { get; set; }
        public double AttackPower { get; init; }
        public double DefenseMitigation { get; init; }
        public double EffectiveSpeed { get; init; }
        public double BiomeMultiplier { get; init; }
        public string BiomeRelationLabel { get; init; } = string.Empty;
        public double CritChance { get; init; }
    }

    // ========================================================================
    // VUE D'ENSEMBLE, PRÉSENCE EN LIGNE & RECHERCHE D'ADVERSAIRES (US-55, US-58, US-60)
    // ========================================================================

    public async Task HeartbeatOnlineAsync(Guid playerId, CancellationToken ct = default)
    {
        var playerExists = await _db.Players.AsNoTracking().AnyAsync(p => p.Id == playerId, ct);
        if (!playerExists) return;

        var key = $"{OnlineKeyPrefix}{playerId}";
        var nowText = _clock.GetUtcNow().ToString("O");

        var op = await _db.PlayerOperations.FirstOrDefaultAsync(o => o.Id == key, ct);
        if (op is null)
        {
            _db.PlayerOperations.Add(new PlayerOperation { Id = key, Payload = nowText });
        }
        else
        {
            op.Payload = nowText;
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task<BattleOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default)
    {
        await HeartbeatOnlineAsync(playerId, ct);

        var player = await _db.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == playerId, ct)
            ?? throw new KeyNotFoundException($"Joueur introuvable : {playerId}");

        var eligibleCards = await LoadAllAvailableCardsAsync(playerId, ct);
        var activeCards = eligibleCards.Where(c => c.IsInActiveDeck).Take(MaxTeamSize).ToList();
        var opponents = await SearchOpponentsAsync(playerId, null, 12, ct);
        var history = await GetMatchHistoryAsync(playerId, 15, ct);
        var leaderboard = await GetLeaderboardAsync(playerId, 15, ct);

        double winRate = ProgressionService.ComputeWinRate(player.TotalVictories, player.TotalDefeats);

        return new BattleOverviewDto(
            player.Id,
            player.Username,
            player.EloRating,
            player.TotalVictories,
            player.TotalDefeats,
            winRate,
            activeCards,
            opponents,
            history,
            leaderboard,
            eligibleCards
        );
    }

    public async Task<List<BattleOpponentDto>> SearchOpponentsAsync(
        Guid playerId,
        string? query = null,
        int limit = 10,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 30);
        var cleanQuery = (query ?? string.Empty).Trim().ToLowerInvariant();

        var selfElo = await _db.Players
            .AsNoTracking()
            .Where(p => p.Id == playerId)
            .Select(p => p.EloRating)
            .FirstOrDefaultAsync(ct);

        var candidateQuery = _db.Players
            .AsNoTracking()
            .Where(p => p.Id != playerId);

        if (cleanQuery.Length > 0)
        {
            candidateQuery = candidateQuery.Where(p => p.Username.ToLower().Contains(cleanQuery));
        }

        // Ne charger que les informations publiques (jamais l'e-mail)
        var candidates = await candidateQuery
            .Select(p => new
            {
                p.Id,
                p.Username,
                p.AvatarUrl,
                p.Level,
                p.EloRating,
                p.TotalVictories,
                p.TotalDefeats
            })
            .Take(60)
            .ToListAsync(ct);

        var result = new List<BattleOpponentDto>();

        if (candidates.Count > 0)
        {
            var candidateIds = candidates.Select(c => c.Id).ToList();

            var deckCards = await _db.PlayerCards
                .AsNoTracking()
                .Include(pc => pc.SpeciesCard)
                .Where(pc => candidateIds.Contains(pc.PlayerId)
                             && pc.IsInActiveDeck
                             && pc.State == CardState.Disponible)
                .OrderByDescending(pc => pc.Level)
                .ThenByDescending(pc => pc.CurrentAttack)
                .Select(pc => new
                {
                    pc.PlayerId,
                    CommonName = pc.CustomNickname ?? (pc.SpeciesCard != null ? pc.SpeciesCard.CommonName : "Espèce")
                })
                .ToListAsync(ct);

            var deckByPlayer = deckCards
                .GroupBy(x => x.PlayerId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.CommonName).ToList());

            var friendLinks = await _db.Friendships
                .AsNoTracking()
                .Where(f => f.IsAccepted && (f.RequesterPlayerId == playerId || f.AddresseePlayerId == playerId))
                .Select(f => f.RequesterPlayerId == playerId ? f.AddresseePlayerId : f.RequesterPlayerId)
                .ToListAsync(ct);
            var friendSet = friendLinks.ToHashSet();

            var onlineKeys = candidateIds.Select(id => $"{OnlineKeyPrefix}{id}").ToList();
            var onlineOps = await _db.PlayerOperations
                .AsNoTracking()
                .Where(o => onlineKeys.Contains(o.Id))
                .ToListAsync(ct);

            var onlineCutoff = _clock.GetUtcNow() - OnlineWindow;
            var onlineSet = new HashSet<Guid>();
            foreach (var op in onlineOps)
            {
                if (DateTimeOffset.TryParse(op.Payload, out var lastSeen) && lastSeen >= onlineCutoff)
                {
                    var idPart = op.Id[OnlineKeyPrefix.Length..];
                    if (Guid.TryParse(idPart, out var oid))
                    {
                        onlineSet.Add(oid);
                    }
                }
            }

            result = candidates
                .Where(c => deckByPlayer.TryGetValue(c.Id, out var list) && list.Count > 0)
                .Select(c =>
                {
                    var deckNames = deckByPlayer[c.Id];
                    return new BattleOpponentDto(
                        c.Id,
                        c.Username,
                        string.IsNullOrWhiteSpace(c.AvatarUrl)
                            ? UserProfileService.BuildDefaultAvatarSvg(c.Username)
                            : c.AvatarUrl,
                        c.Level,
                        c.EloRating,
                        c.TotalVictories,
                        c.TotalDefeats,
                        deckNames.Count,
                        deckNames.Take(MaxTeamSize).ToList(),
                        friendSet.Contains(c.Id),
                        onlineSet.Contains(c.Id),
                        false
                    );
                })
                .OrderByDescending(o => o.IsOnline)
                .ThenByDescending(o => o.IsFriend)
                .ThenBy(o => Math.Abs(o.EloRating - selfElo))
                .ThenBy(o => o.Username, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(1, limit - 1))
                .ToList();
        }

        // Propose toujours le Ranger Darwin (IA) lorsque la recherche est vide ou cible le bot
        if (cleanQuery.Length == 0 || "ranger darwin (ia)".Contains(cleanQuery, StringComparison.OrdinalIgnoreCase))
        {
            result.Add(new BattleOpponentDto(
                RangerBotId,
                "Ranger Darwin (IA)",
                UserProfileService.BuildDefaultAvatarSvg("RD"),
                5,
                Math.Max(900, selfElo - 15),
                12,
                10,
                MaxTeamSize,
                new List<string> { "Loup gris", "Pygargue à tête blanche", "Renard roux" },
                false,
                true,
                true
            ));
        }

        return result.Take(limit).ToList();
    }

    // ========================================================================
    // MATCHMAKING & RÉSOLUTION TACTIQUE 1v1 (US-55 à US-59)
    // ========================================================================

    public async Task<BattleResultDto> StartBattleAsync(StartBattleRequestDto request, CancellationToken ct = default)
    {
        if (request.OpponentId.HasValue && request.OpponentId.Value == request.PlayerId)
        {
            return FailBattle("Vous ne pouvez pas vous défier vous-même.");
        }

        bool isRelational = _db.Database.IsRelational();
        if (!isRelational)
        {
            await InMemoryGate.WaitAsync(ct);
        }

        try
        {
            return await ExecuteBattleCoreAsync(request, ct);
        }
        finally
        {
            if (!isRelational)
            {
                InMemoryGate.Release();
            }
        }
    }

    private async Task<BattleResultDto> ExecuteBattleCoreAsync(
        StartBattleRequestDto request,
        CancellationToken ct)
    {
        string? opId = request.RequestId.HasValue
            ? $"battle/{request.PlayerId}/{request.RequestId.Value}"
            : null;

        // Pré-résolution de l'adversaire hors verrou afin d'ordonner les verrous Guid sans deadlock
        Guid targetOpponentId;
        bool isBotBattle;

        if (request.OpponentId.HasValue)
        {
            targetOpponentId = request.OpponentId.Value;
            isBotBattle = targetOpponentId == RangerBotId;
        }
        else
        {
            var candidates = await SearchOpponentsAsync(request.PlayerId, null, 10, ct);
            var humans = candidates.Where(o => !o.IsBot).ToList();
            if (humans.Count > 0)
            {
                var pool = humans.Take(Math.Min(3, humans.Count)).ToList();
                var onlinePool = pool.Where(o => o.IsOnline).ToList();
                var chosenPool = onlinePool.Count > 0 ? onlinePool : pool;
                targetOpponentId = chosenPool[_rng.Next(chosenPool.Count)].PlayerId;
                isBotBattle = false;
            }
            else
            {
                targetOpponentId = RangerBotId;
                isBotBattle = true;
            }
        }

        await using var tx = isBotBattle
            ? await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct)
            : await PlayerTransactions.BeginPairAsync(_db, request.PlayerId, targetOpponentId, ct);

        // Vérification d'idempotence sous verrou transactionnel (anti double-clic / anti double-Elo)
        if (opId is not null)
        {
            var cached = await PlayerTransactions.TryGetReceiptAsync<BattleResultDto>(_db, opId, ct);
            if (cached is not null)
            {
                return cached;
            }
        }

        var playerA = await _db.Players
            .Include(p => p.InventoryCards)
                .ThenInclude(pc => pc.SpeciesCard)
            .FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);

        if (playerA is null)
        {
            return FailBattle("Profil joueur introuvable.");
        }

        var now = _clock.GetUtcNow();
        bool refreshedAny = false;
        foreach (var c in playerA.InventoryCards)
        {
            if (ProgressionService.AutoRefreshRestState(c, now))
            {
                refreshedAny = true;
            }
        }
        if (refreshedAny)
        {
            await _db.SaveChangesAsync(ct);
        }

        var activeEntitiesA = playerA.InventoryCards
            .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.Level)
            .ThenByDescending(pc => pc.CurrentAttack)
            .ToList();

        if (activeEntitiesA.Count == 0)
        {
            return FailBattle("Votre deck actif ne contient aucune carte disponible. Équipez au moins 1 carte dans Collection ou depuis l'arène.");
        }

        if (request.SelectedCardIds is { Count: > 0 })
        {
            var requestedSet = request.SelectedCardIds.Distinct().ToHashSet();
            var filtered = activeEntitiesA.Where(c => requestedSet.Contains(c.Id)).Take(MaxTeamSize).ToList();
            if (filtered.Count == 0)
            {
                return FailBattle("Les cartes sélectionnées ne sont pas disponibles dans votre deck actif.");
            }
            activeEntitiesA = filtered;
        }
        else
        {
            activeEntitiesA = activeEntitiesA.Take(MaxTeamSize).ToList();
        }

        var cardsA = activeEntitiesA.Select(MapToBattleDeckCard).ToList();

        PlayerProfile? playerB = null;
        string oppUsername;
        string oppAvatar;
        int eloBBefore;
        List<BattleDeckCardDto> cardsB;

        if (!isBotBattle)
        {
            playerB = await _db.Players
                .Include(p => p.InventoryCards)
                    .ThenInclude(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(p => p.Id == targetOpponentId, ct);

            if (playerB is null)
            {
                return FailBattle("L'adversaire sélectionné est introuvable.");
            }

            foreach (var c in playerB.InventoryCards)
            {
                ProgressionService.AutoRefreshRestState(c, now);
            }

            var activeEntitiesB = playerB.InventoryCards
                .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
                .OrderByDescending(pc => pc.Level)
                .ThenByDescending(pc => pc.CurrentAttack)
                .Take(MaxTeamSize)
                .ToList();

            if (activeEntitiesB.Count == 0)
            {
                return FailBattle($"{playerB.Username} n'a aucune carte disponible dans son deck actif.");
            }

            oppUsername = playerB.Username;
            oppAvatar = string.IsNullOrWhiteSpace(playerB.AvatarUrl)
                ? UserProfileService.BuildDefaultAvatarSvg(playerB.Username)
                : playerB.AvatarUrl;
            eloBBefore = playerB.EloRating;
            cardsB = activeEntitiesB.Select(MapToBattleDeckCard).ToList();
        }
        else
        {
            oppUsername = "Ranger Darwin (IA)";
            oppAvatar = UserProfileService.BuildDefaultAvatarSvg("RD");
            eloBBefore = Math.Max(900, playerA.EloRating - 15);
            cardsB = BuildRangerBotCards(Math.Clamp(cardsA.Count, 1, MaxTeamSize));
        }

        var arenaBiome = request.ArenaBiome ?? PickArenaBiome();
        var arenaLabel = Showcase3DService.GetBiomeLabel(arenaBiome);

        var fightersA = cardsA.Select(c => BuildFighter(c, arenaBiome)).ToList();
        var fightersB = cardsB.Select(c => BuildFighter(c, arenaBiome)).ToList();

        var (outcomeForA, rounds) = SimulateCombat(fightersA, fightersB, arenaLabel);

        int eloABefore = playerA.EloRating;
        var (deltaA, deltaB) = ComputeEloDeltas(eloABefore, eloBBefore, outcomeForA);

        int eloAAfter = Math.Max(MinEloRating, eloABefore + deltaA);
        int eloBAfter = Math.Max(MinEloRating, eloBBefore + deltaB);
        int appliedDeltaA = eloAAfter - eloABefore;
        int appliedDeltaB = eloBAfter - eloBBefore;

        playerA.EloRating = eloAAfter;
        playerA.LastCloudSyncAt = now;

        int rewardCurrency = outcomeForA switch
        {
            BattleOutcome.Victoire => 70,
            BattleOutcome.Egalite => 30,
            _ => 15
        };
        int rewardXp = outcomeForA switch
        {
            BattleOutcome.Victoire => 45,
            BattleOutcome.Egalite => 25,
            _ => 15
        };
        int cardXp = outcomeForA == BattleOutcome.Victoire ? 25 : 10;

        playerA.VirtualCurrency += rewardCurrency;
        ProgressionService.ApplyPlayerExperience(playerA, rewardXp);

        foreach (var engagedCard in activeEntitiesA)
        {
            ProgressionService.ApplyCardExperience(engagedCard, cardXp);
        }

        if (outcomeForA == BattleOutcome.Victoire)
        {
            playerA.TotalVictories++;
            if (playerB is not null) playerB.TotalDefeats++;
        }
        else if (outcomeForA == BattleOutcome.Defaite)
        {
            playerA.TotalDefeats++;
            if (playerB is not null) playerB.TotalVictories++;
        }

        if (playerB is not null)
        {
            playerB.EloRating = eloBAfter;
            playerB.LastCloudSyncAt = now;
        }

        string scientificSummary = BuildScientificSummary(arenaLabel, fightersA, fightersB);

        var logPayload = new BattleMatchLogPayload(
            scientificSummary,
            cardsA.Select(c => c.CommonName).ToList(),
            cardsB.Select(c => c.CommonName).ToList(),
            rounds
        );

        var match = new BattleMatch
        {
            PlayerAId = playerA.Id,
            PlayerBId = playerB?.Id ?? RangerBotId,
            ArenaBiome = arenaBiome,
            OutcomeForPlayerA = outcomeForA,
            EloDeltaPlayerA = appliedDeltaA,
            EloDeltaPlayerB = appliedDeltaB,
            BattleSummaryLog = JsonSerializer.Serialize(logPayload),
            PlayedAt = now
        };

        _db.BattleMatches.Add(match);

        var summaryA = BuildCombatantSummary(
            "A",
            playerA.Id,
            playerA.Username,
            string.IsNullOrWhiteSpace(playerA.AvatarUrl) ? UserProfileService.BuildDefaultAvatarSvg(playerA.Username) : playerA.AvatarUrl,
            eloABefore,
            eloAAfter,
            appliedDeltaA,
            fightersA);

        var summaryB = BuildCombatantSummary(
            "B",
            playerB?.Id ?? RangerBotId,
            oppUsername,
            oppAvatar,
            eloBBefore,
            eloBAfter,
            appliedDeltaB,
            fightersB);

        string message = outcomeForA switch
        {
            BattleOutcome.Victoire => $"Victoire contre {oppUsername} dans {arenaLabel} ! ({FormatDelta(appliedDeltaA)} Elo · +{rewardCurrency} cr. · +{rewardXp} XP)",
            BattleOutcome.Defaite => $"Défaite face à {oppUsername} dans {arenaLabel}. ({FormatDelta(appliedDeltaA)} Elo · +{rewardCurrency} cr. · +{cardXp} XP cartes)",
            _ => $"Égalité tactique face à {oppUsername} dans {arenaLabel}. (+{rewardCurrency} cr. · +{rewardXp} XP)"
        };

        var result = new BattleResultDto(
            true,
            message,
            match.Id,
            arenaBiome,
            arenaLabel,
            outcomeForA,
            summaryA,
            summaryB,
            rounds,
            scientificSummary,
            now,
            rewardCurrency,
            rewardXp
        );

        if (opId is not null)
        {
            PlayerTransactions.WriteReceipt(_db, opId, result);
        }

        await _db.SaveChangesAsync(ct);
        if (tx is not null)
        {
            await tx.CommitAsync(ct);
        }

        return result;
    }

    // ========================================================================
    // HISTORIQUE & CLASSEMENT ELO (US-58, US-60)
    // ========================================================================

    public async Task<List<BattleHistoryItemDto>> GetMatchHistoryAsync(
        Guid playerId,
        int limit = 20,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);

        var matches = await _db.BattleMatches
            .AsNoTracking()
            .Where(bm => bm.PlayerAId == playerId || bm.PlayerBId == playerId)
            .OrderByDescending(bm => bm.PlayedAt)
            .Take(limit)
            .ToListAsync(ct);

        if (matches.Count == 0)
        {
            return new List<BattleHistoryItemDto>();
        }

        var opponentIds = matches
            .Select(bm => bm.PlayerAId == playerId ? bm.PlayerBId : bm.PlayerAId)
            .Where(id => id != RangerBotId)
            .Distinct()
            .ToList();

        var opponents = await _db.Players
            .AsNoTracking()
            .Where(p => opponentIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Username, p.AvatarUrl })
            .ToDictionaryAsync(p => p.Id, ct);

        return matches.Select(bm =>
        {
            bool isPlayerA = bm.PlayerAId == playerId;
            Guid opponentId = isPlayerA ? bm.PlayerBId : bm.PlayerAId;

            string oppName;
            string oppAvatar;
            if (opponentId == RangerBotId)
            {
                oppName = "Ranger Darwin (IA)";
                oppAvatar = UserProfileService.BuildDefaultAvatarSvg("RD");
            }
            else if (opponents.TryGetValue(opponentId, out var opp))
            {
                oppName = opp.Username;
                oppAvatar = string.IsNullOrWhiteSpace(opp.AvatarUrl)
                    ? UserProfileService.BuildDefaultAvatarSvg(opp.Username)
                    : opp.AvatarUrl;
            }
            else
            {
                oppName = "Explorateur";
                oppAvatar = UserProfileService.BuildDefaultAvatarSvg("EX");
            }

            BattleOutcome outcome = isPlayerA
                ? bm.OutcomeForPlayerA
                : InvertOutcome(bm.OutcomeForPlayerA);

            int eloDelta = isPlayerA ? bm.EloDeltaPlayerA : bm.EloDeltaPlayerB;
            string arenaLabel = Showcase3DService.GetBiomeLabel(bm.ArenaBiome);

            var payload = TryDeserializeLog(bm.BattleSummaryLog);
            var playerCardNames = isPlayerA
                ? (payload?.PlayerACardNames ?? new List<string>())
                : (payload?.PlayerBCardNames ?? new List<string>());
            var opponentCardNames = isPlayerA
                ? (payload?.PlayerBCardNames ?? new List<string>())
                : (payload?.PlayerACardNames ?? new List<string>());

            var rounds = (payload?.Rounds ?? new List<BattleRoundLogDto>())
                .Select(r => isPlayerA
                    ? r
                    : r with { AttackerSide = r.AttackerSide == "A" ? "B" : "A" })
                .ToList();

            string summaryText = outcome switch
            {
                BattleOutcome.Victoire => $"Victoire vs {oppName}",
                BattleOutcome.Defaite => $"Défaite vs {oppName}",
                _ => $"Égalité vs {oppName}"
            };

            return new BattleHistoryItemDto(
                bm.Id,
                bm.PlayedAt,
                opponentId,
                oppName,
                oppAvatar,
                bm.ArenaBiome,
                arenaLabel,
                outcome,
                eloDelta,
                summaryText,
                payload?.ScientificSummary ?? bm.BattleSummaryLog,
                playerCardNames,
                opponentCardNames,
                rounds
            );
        }).ToList();
    }

    public async Task<List<BattleLeaderboardEntryDto>> GetLeaderboardAsync(
        Guid? currentPlayerId = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);

        var players = await _db.Players
            .AsNoTracking()
            .OrderByDescending(p => p.EloRating)
            .ThenByDescending(p => p.TotalVictories)
            .ThenBy(p => p.Username)
            .Take(limit)
            .Select(p => new
            {
                p.Id,
                p.Username,
                p.AvatarUrl,
                p.Level,
                p.EloRating,
                p.TotalVictories,
                p.TotalDefeats
            })
            .ToListAsync(ct);

        return players.Select((p, index) =>
        {
            int total = p.TotalVictories + p.TotalDefeats;
            double winRate = total > 0 ? Math.Round((double)p.TotalVictories / total * 100.0, 1) : 0.0;
            return new BattleLeaderboardEntryDto(
                index + 1,
                p.Id,
                p.Username,
                string.IsNullOrWhiteSpace(p.AvatarUrl) ? UserProfileService.BuildDefaultAvatarSvg(p.Username) : p.AvatarUrl,
                p.Level,
                p.EloRating,
                p.TotalVictories,
                p.TotalDefeats,
                winRate,
                currentPlayerId.HasValue && p.Id == currentPlayerId.Value
            );
        }).ToList();
    }

    // ========================================================================
    // MOTEUR SCIENTIFIQUE : POIDS, DANGEROSITÉ, BIOME & ELO
    // ========================================================================

    private async Task<List<BattleDeckCardDto>> LoadAllAvailableCardsAsync(Guid playerId, CancellationToken ct)
    {
        var cards = await _db.PlayerCards
            .AsNoTracking()
            .Include(pc => pc.SpeciesCard)
            .Where(pc => pc.PlayerId == playerId && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.IsInActiveDeck)
            .ThenByDescending(pc => pc.Level)
            .ThenByDescending(pc => pc.CurrentAttack)
            .ToListAsync(ct);

        return cards.Select(MapToBattleDeckCard).ToList();
    }

    private static BattleDeckCardDto MapToBattleDeckCard(PlayerCard pc)
    {
        var sp = pc.SpeciesCard;
        var rarity = sp?.IsHybrid == true ? CardRarity.Hybride : (sp?.Rarity ?? CardRarity.Commune);
        var meta = ScientificSpeciesCatalog.Find(sp?.ScientificName);
        var biome = sp?.IsHybrid == true
            ? sp.Biome
            : (sp is not null ? sp.Biome : BiomeType.ForetTemperee);

        double weight = pc.WeightKg > 0
            ? pc.WeightKg
            : (sp?.AverageWeightKg > 0 ? sp.AverageWeightKg : (meta?.WeightKg ?? 10.0));
        int danger = sp is not null && sp.DangerScore > 0 && sp.DangerScore != 20
            ? Math.Clamp(sp.DangerScore, 1, 100)
            : Math.Clamp(meta?.DangerScore ?? sp?.DangerScore ?? 25, 1, 100);

        return new BattleDeckCardDto(
            pc.Id,
            pc.SpeciesCardId,
            pc.CustomNickname ?? sp?.CommonName ?? "Espèce",
            sp?.ScientificName ?? string.Empty,
            sp?.ImageUrl ?? string.Empty,
            rarity.ToString(),
            GachaService.RarityLabel(rarity),
            biome,
            Showcase3DService.GetBiomeLabel(biome),
            pc.Stage.ToString(),
            pc.Level,
            pc.CurrentAttack,
            pc.CurrentDefense,
            pc.CurrentSpeed,
            Math.Round(weight, 2),
            danger,
            pc.PolaroidFinish,
            pc.IsInActiveDeck
        );
    }

    private static List<BattleDeckCardDto> BuildRangerBotCards(int count)
    {
        var pool = new[]
        {
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000001"),
                Guid.Parse("e0000000-0000-0000-0000-000000000011"),
                "Rougegorge familier", "Erithacus rubecula",
                ScientificSpeciesCatalog.Find("Erithacus rubecula")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Commune), "Commune", BiomeType.ForetTemperee, Showcase3DService.GetBiomeLabel(BiomeType.ForetTemperee),
                nameof(LifeStage.Adulte), 1, 38, 34, 62, 0.02, 6, "Standard", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000002"),
                Guid.Parse("e0000000-0000-0000-0000-000000000012"),
                "Hérisson d'Europe", "Erinaceus europaeus",
                ScientificSpeciesCatalog.Find("Erinaceus europaeus")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Commune), "Commune", BiomeType.ForetTemperee, Showcase3DService.GetBiomeLabel(BiomeType.ForetTemperee),
                nameof(LifeStage.Adulte), 1, 32, 56, 36, 0.95, 14, "Standard", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000003"),
                Guid.Parse("e0000000-0000-0000-0000-000000000013"),
                "Renard roux", "Vulpes vulpes",
                ScientificSpeciesCatalog.Find("Vulpes vulpes")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Commune), "Commune", BiomeType.Taiga, Showcase3DService.GetBiomeLabel(BiomeType.Taiga),
                nameof(LifeStage.Juvenile), 1, 48, 38, 60, 7.5, 25, "Standard", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000004"),
                Guid.Parse("e0000000-0000-0000-0000-000000000014"),
                "Loutre d'Europe", "Lutra lutra",
                ScientificSpeciesCatalog.Find("Lutra lutra")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.PeuCommune), "Peu commune", BiomeType.EauDouce, Showcase3DService.GetBiomeLabel(BiomeType.EauDouce),
                nameof(LifeStage.Adulte), 2, 46, 52, 64, 9.5, 30, "Bronze", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000005"),
                Guid.Parse("e0000000-0000-0000-0000-000000000015"),
                "Castor d'Eurasie", "Castor fiber",
                ScientificSpeciesCatalog.Find("Castor fiber")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.PeuCommune), "Peu commune", BiomeType.EauDouce, Showcase3DService.GetBiomeLabel(BiomeType.EauDouce),
                nameof(LifeStage.Adulte), 2, 44, 64, 42, 24.0, 22, "Bronze", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000006"),
                Guid.Parse("e0000000-0000-0000-0000-000000000016"),
                "Loup gris", "Canis lupus",
                ScientificSpeciesCatalog.Find("Canis lupus")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Rare), "Rare", BiomeType.Taiga, Showcase3DService.GetBiomeLabel(BiomeType.Taiga),
                nameof(LifeStage.Adulte), 2, 62, 54, 66, 45.0, 72, "Or", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000007"),
                Guid.Parse("e0000000-0000-0000-0000-000000000017"),
                "Lion d'Afrique", "Panthera leo",
                ScientificSpeciesCatalog.Find("Panthera leo")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Rare), "Rare", BiomeType.Savane, Showcase3DService.GetBiomeLabel(BiomeType.Savane),
                nameof(LifeStage.Adulte), 2, 76, 58, 62, 190.0, 88, "Or", true),
            new BattleDeckCardDto(
                Guid.Parse("e0000000-0000-0000-0000-000000000008"),
                Guid.Parse("e0000000-0000-0000-0000-000000000018"),
                "Ours brun", "Ursus arctos",
                ScientificSpeciesCatalog.Find("Ursus arctos")?.DefaultPhotoUrl ?? string.Empty,
                nameof(CardRarity.Rare), "Rare", BiomeType.Taiga, Showcase3DService.GetBiomeLabel(BiomeType.Taiga),
                nameof(LifeStage.Adulte), 2, 74, 72, 48, 260.0, 85, "Or", true)
        };

        return pool.Take(Math.Clamp(count, 3, MaxTeamSize)).ToList();
    }

    private BiomeType PickArenaBiome()
    {
        var biomes = Enum.GetValues<BiomeType>();
        return biomes[_rng.Next(biomes.Length)];
    }

    private static CombatFighter BuildFighter(BattleDeckCardDto card, BiomeType arenaBiome)
    {
        var (biomeMultiplier, biomeRelationLabel) = GetBiomeAffinity(card.Biome, arenaBiome);

        double safeWeight = Math.Max(0.1, card.WeightKg);
        double weightFactor = 1.0 + Math.Min(0.45, Math.Log10(safeWeight + 1.0) * 0.16);

        double dangerFactor = 1.0 + (card.DangerScore / 100.0) * 0.40;
        double critChance = 0.06 + (card.DangerScore / 100.0) * 0.24;

        double stageFactor = string.Equals(card.Stage, nameof(LifeStage.Adulte), StringComparison.OrdinalIgnoreCase)
            ? 1.15
            : 1.0;

        int maxHp = (int)Math.Round(
            (75.0 + card.CurrentDefense * 1.45 + card.Level * 7.0)
            * weightFactor
            * biomeMultiplier
            * stageFactor);

        double attackPower = (card.CurrentAttack * 0.62 + card.DangerScore * 0.35 + card.Level * 2.5)
            * dangerFactor
            * biomeMultiplier
            * stageFactor;

        double defenseMitigation = Math.Clamp(
            (card.CurrentDefense * 0.28 + Math.Log10(safeWeight + 1.0) * 4.0) * biomeMultiplier,
            2.0,
            45.0);

        double agilityBonus = safeWeight < 15.0 ? 1.10 : 1.0;
        double effectiveSpeed = card.CurrentSpeed * biomeMultiplier * agilityBonus;

        return new CombatFighter
        {
            Card = card,
            MaxHp = Math.Max(40, maxHp),
            CurrentHp = Math.Max(40, maxHp),
            AttackPower = attackPower,
            DefenseMitigation = defenseMitigation,
            EffectiveSpeed = effectiveSpeed,
            BiomeMultiplier = biomeMultiplier,
            BiomeRelationLabel = biomeRelationLabel,
            CritChance = critChance
        };
    }

    public static (double Multiplier, string Label) GetBiomeAffinity(BiomeType cardBiome, BiomeType arenaBiome)
    {
        if (cardBiome == arenaBiome)
        {
            return (1.25, "Terrain natal maîtrisé (+25%)");
        }

        bool isCompatible = (cardBiome, arenaBiome) switch
        {
            (BiomeType.ForetTemperee, BiomeType.Taiga or BiomeType.Montagne or BiomeType.ZoneHumide) => true,
            (BiomeType.Taiga, BiomeType.ForetTemperee or BiomeType.Toundra or BiomeType.Montagne) => true,
            (BiomeType.Toundra, BiomeType.Taiga or BiomeType.Montagne) => true,
            (BiomeType.Montagne, BiomeType.ForetTemperee or BiomeType.Taiga or BiomeType.Toundra) => true,
            (BiomeType.ForetTropicale, BiomeType.ZoneHumide or BiomeType.EauDouce) => true,
            (BiomeType.ZoneHumide, BiomeType.ForetTropicale or BiomeType.EauDouce or BiomeType.ForetTemperee) => true,
            (BiomeType.EauDouce, BiomeType.ZoneHumide or BiomeType.MilieuMarin) => true,
            (BiomeType.MilieuMarin, BiomeType.EauDouce) => true,
            (BiomeType.Savane, BiomeType.Desert) => true,
            (BiomeType.Desert, BiomeType.Savane) => true,
            (BiomeType.ZoneUrbaine, BiomeType.ForetTemperee) => true,
            _ => false
        };

        if (isCompatible)
        {
            return (1.10, "Biome compatible (+10%)");
        }

        bool isHostile = (cardBiome, arenaBiome) switch
        {
            (BiomeType.MilieuMarin, BiomeType.Desert or BiomeType.Savane or BiomeType.ZoneUrbaine or BiomeType.Montagne) => true,
            (BiomeType.Desert, BiomeType.MilieuMarin or BiomeType.Toundra or BiomeType.EauDouce) => true,
            (BiomeType.Toundra, BiomeType.Desert or BiomeType.Savane or BiomeType.ForetTropicale) => true,
            (BiomeType.ForetTropicale, BiomeType.Toundra or BiomeType.Desert) => true,
            (BiomeType.Savane, BiomeType.Toundra or BiomeType.MilieuMarin) => true,
            _ => false
        };

        return isHostile
            ? (0.85, "Milieu hostile (-15%)")
            : (1.00, "Terrain neutre");
    }

    private (BattleOutcome OutcomeForA, List<BattleRoundLogDto> Rounds) SimulateCombat(
        List<CombatFighter> teamA,
        List<CombatFighter> teamB,
        string arenaLabel)
    {
        var rounds = new List<BattleRoundLogDto>();
        int idxA = 0;
        int idxB = 0;
        int roundNum = 0;

        while (idxA < teamA.Count && idxB < teamB.Count && roundNum < MaxRounds)
        {
            var fighterA = teamA[idxA];
            var fighterB = teamB[idxB];

            bool aFirst = fighterA.EffectiveSpeed >= fighterB.EffectiveSpeed;
            var first = aFirst ? (Side: "A", Fighter: fighterA) : (Side: "B", Fighter: fighterB);
            var second = aFirst ? (Side: "B", Fighter: fighterB) : (Side: "A", Fighter: fighterA);

            roundNum++;
            rounds.Add(ExecuteStrike(roundNum, first.Side, first.Fighter, second.Fighter, arenaLabel));

            if (second.Fighter.CurrentHp <= 0)
            {
                if (second.Side == "A") idxA++;
                else idxB++;
                continue;
            }

            if (roundNum >= MaxRounds) break;

            roundNum++;
            rounds.Add(ExecuteStrike(roundNum, second.Side, second.Fighter, first.Fighter, arenaLabel));

            if (first.Fighter.CurrentHp <= 0)
            {
                if (first.Side == "A") idxA++;
                else idxB++;
            }
        }

        if (idxA < teamA.Count && idxB >= teamB.Count)
        {
            return (BattleOutcome.Victoire, rounds);
        }

        if (idxB < teamB.Count && idxA >= teamA.Count)
        {
            return (BattleOutcome.Defaite, rounds);
        }

        double ratioA = (double)teamA.Sum(f => Math.Max(0, f.CurrentHp)) / Math.Max(1, teamA.Sum(f => f.MaxHp));
        double ratioB = (double)teamB.Sum(f => Math.Max(0, f.CurrentHp)) / Math.Max(1, teamB.Sum(f => f.MaxHp));

        if (Math.Abs(ratioA - ratioB) < 0.02)
        {
            return (BattleOutcome.Egalite, rounds);
        }

        return ratioA > ratioB
            ? (BattleOutcome.Victoire, rounds)
            : (BattleOutcome.Defaite, rounds);
    }

    private BattleRoundLogDto ExecuteStrike(
        int roundNum,
        string attackerSide,
        CombatFighter attacker,
        CombatFighter defender,
        string arenaLabel)
    {
        bool biomeBonus = attacker.BiomeMultiplier > 1.05;
        bool weightAdvantage = attacker.Card.WeightKg >= defender.Card.WeightKg * 1.5;
        bool isCrit = _rng.NextDouble() < attacker.CritChance;

        double variance = 0.92 + _rng.NextDouble() * 0.16;
        double rawDamage = attacker.AttackPower * variance;

        if (weightAdvantage)
        {
            rawDamage *= 1.12;
        }

        if (isCrit)
        {
            rawDamage *= 1.35;
        }

        int finalDamage = Math.Max(6, (int)Math.Round(rawDamage - defender.DefenseMitigation * 0.45));
        defender.CurrentHp = Math.Max(0, defender.CurrentHp - finalDamage);

        string actionLabel = isCrit
            ? "Assaut critique (Dangerosité)"
            : weightAdvantage
                ? "Charge lourde (Poids)"
                : biomeBonus
                    ? $"Attaque adaptée ({arenaLabel})"
                    : "Attaque tactique";

        string narrative = $"{attacker.Card.CommonName} inflige {finalDamage} dégâts à {defender.Card.CommonName}";
        if (defender.CurrentHp == 0)
        {
            narrative += " — K.O. !";
        }
        else
        {
            narrative += $" ({defender.CurrentHp}/{defender.MaxHp} PV restants).";
        }

        return new BattleRoundLogDto(
            roundNum,
            attackerSide,
            attacker.Card.CommonName,
            defender.Card.CommonName,
            actionLabel,
            finalDamage,
            defender.CurrentHp,
            biomeBonus,
            weightAdvantage,
            isCrit,
            narrative
        );
    }

    public static (int DeltaA, int DeltaB) ComputeEloDeltas(int eloA, int eloB, BattleOutcome outcomeForA)
    {
        double expectedA = 1.0 / (1.0 + Math.Pow(10.0, (eloB - eloA) / 400.0));
        double actualA = outcomeForA switch
        {
            BattleOutcome.Victoire => 1.0,
            BattleOutcome.Egalite => 0.5,
            _ => 0.0
        };

        int deltaA = (int)Math.Round(EloKFactor * (actualA - expectedA));
        if (outcomeForA == BattleOutcome.Victoire && deltaA < 1) deltaA = 1;
        if (outcomeForA == BattleOutcome.Defaite && deltaA > -1) deltaA = -1;

        return (deltaA, -deltaA);
    }

    private static BattleCombatantSummaryDto BuildCombatantSummary(
        string side,
        Guid playerId,
        string username,
        string avatarUrl,
        int eloBefore,
        int eloAfter,
        int eloDelta,
        List<CombatFighter> fighters)
    {
        var cards = fighters.Select(f => f.Card).ToList();
        int power = (int)Math.Round(fighters.Sum(f => f.AttackPower + f.MaxHp * 0.25));
        int biomeMatches = fighters.Count(f => f.BiomeMultiplier > 1.05);
        double avgDanger = cards.Count > 0 ? Math.Round(cards.Average(c => c.DangerScore), 1) : 0;
        double totalWeight = Math.Round(cards.Sum(c => c.WeightKg), 2);

        return new BattleCombatantSummaryDto(
            side,
            playerId,
            username,
            avatarUrl,
            eloBefore,
            eloAfter,
            eloDelta,
            cards,
            power,
            biomeMatches,
            avgDanger,
            totalWeight
        );
    }

    private static string BuildScientificSummary(
        string arenaLabel,
        List<CombatFighter> fightersA,
        List<CombatFighter> fightersB)
    {
        int matchesA = fightersA.Count(f => f.BiomeMultiplier > 1.05);
        int matchesB = fightersB.Count(f => f.BiomeMultiplier > 1.05);
        double weightA = Math.Round(fightersA.Sum(f => f.Card.WeightKg), 1);
        double weightB = Math.Round(fightersB.Sum(f => f.Card.WeightKg), 1);
        double dangerA = Math.Round(fightersA.Average(f => f.Card.DangerScore), 0);
        double dangerB = Math.Round(fightersB.Average(f => f.Card.DangerScore), 0);

        return $"Arène {arenaLabel} · Bonus biome : {matchesA} vs {matchesB} espèce(s) · Poids total : {weightA:N1} kg vs {weightB:N1} kg · Dangerosité moy. : {dangerA}/100 vs {dangerB}/100.";
    }

    private static BattleOutcome InvertOutcome(BattleOutcome outcomeForA) => outcomeForA switch
    {
        BattleOutcome.Victoire => BattleOutcome.Defaite,
        BattleOutcome.Defaite => BattleOutcome.Victoire,
        _ => outcomeForA
    };

    private static BattleMatchLogPayload? TryDeserializeLog(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<BattleMatchLogPayload>(json);
        }
        catch
        {
            return null;
        }
    }

    private static string FormatDelta(int delta) => delta >= 0 ? $"+{delta}" : delta.ToString();

    private static readonly (string Key, string Title, string Description)[] BiomeDuelRules =
    [
        ("SPEED_X2",     "Courants Rapides",    "Les animaux rapides (VIT ≥ 55) gagnent +2 Puissance ici."),
        ("LIGHT_BOOST",  "Futaie Agile",        "Les petits animaux (Coût 1–2) gagnent +3 Puissance ici !"),
        ("DEFENSE_X2",   "Bastion Naturel",     "Les animaux solides (DEF ≥ 55) gagnent +2 Puissance ici."),
        ("ATTACK_X2",    "Terre de Chasse",     "Les chasseurs (ATK ≥ 60) gagnent +2 Puissance ici."),
        ("RARITY_BONUS", "Sanctuaire Rare",     "+2 Puissance pour les espèces Rares, Légendaires et Hybrides."),
        ("BIOME_PURE",   "Écosystème Pur",      "Les espèces natives de ce biome gagnent +3 Puissance !"),
        ("UNDERDOG",     "Refuge Urbain",       "Les cartes de Coût 1–2 doublent leur puissance de base ici !"),
        ("HARMONY",      "Effet de Meute",      "+2 Puissance à chacune de tes cartes si tu en as ≥ 2 ici.")
    ];

    public static (int Power, string Breakdown) ComputeLaneCardPower(
        BattleDeckCardDto card,
        BiomeType laneBiome,
        string ruleKey)
    {
        double basePower = card.CurrentAttack + card.CurrentDefense + card.CurrentSpeed + (card.Level * 3);
        if (string.Equals(card.Stage, nameof(LifeStage.Adulte), StringComparison.OrdinalIgnoreCase))
        {
            basePower *= 1.12;
        }

        var (biomeMult, _) = GetBiomeAffinity(card.Biome, laneBiome);
        bool isHybrid = string.Equals(card.Rarity, nameof(CardRarity.Hybride), StringComparison.OrdinalIgnoreCase);
        if (isHybrid && biomeMult < 1.0)
        {
            biomeMult = 1.0;
        }
        if (ruleKey == "BIOME_PURE" && card.Biome == laneBiome)
        {
            biomeMult = 1.50;
        }

        double total = basePower * biomeMult;
        var notes = new List<string>();
        if (biomeMult > 1.05) notes.Add($"Biome +{(int)Math.Round((biomeMult - 1.0) * 100)}%");
        else if (biomeMult < 0.95) notes.Add($"Hostile {(int)Math.Round((biomeMult - 1.0) * 100)}%");

        switch (ruleKey)
        {
            case "SPEED_X2":
                total += card.CurrentSpeed;
                notes.Add($"VIT×2 (+{card.CurrentSpeed})");
                break;
            case "LIGHT_BOOST":
                if (card.WeightKg < 20.0)
                {
                    total += 45;
                    notes.Add("Léger +45");
                }
                break;
            case "DEFENSE_X2":
                total += card.CurrentDefense;
                notes.Add($"DEF×2 (+{card.CurrentDefense})");
                break;
            case "ATTACK_X2":
                total += card.CurrentAttack;
                notes.Add($"ATK×2 (+{card.CurrentAttack})");
                break;
            case "RARITY_BONUS":
                int rBonus = card.Rarity.ToLowerInvariant() switch
                {
                    "legendaire" or "hybride" => 40,
                    "rare" => 25,
                    "peucommune" => 10,
                    _ => 0
                };
                if (rBonus > 0)
                {
                    total += rBonus;
                    notes.Add($"Rareté +{rBonus}");
                }
                break;
            case "UNDERDOG":
                if (card.WeightKg < 10.0 || string.Equals(card.Stage, nameof(LifeStage.Juvenile), StringComparison.OrdinalIgnoreCase))
                {
                    total += 35;
                    notes.Add("Outsider +35");
                }
                break;
            case "HARMONY":
                int lvlBonus = card.Level * 6;
                total += lvlBonus;
                notes.Add($"Niv. +{lvlBonus}");
                break;
        }

        return (Math.Max(10, (int)Math.Round(total)), notes.Count > 0 ? string.Join(" · ", notes) : "Neutre");
    }

    public async Task<BiomeDuelSetupDto> PrepareBiomeDuelAsync(
        Guid playerId,
        Guid? opponentId = null,
        CancellationToken ct = default)
    {
        var player = await _db.Players
            .AsNoTracking()
            .Include(p => p.InventoryCards)
                .ThenInclude(pc => pc.SpeciesCard)
            .FirstOrDefaultAsync(p => p.Id == playerId, ct);

        if (player is null)
        {
            return new BiomeDuelSetupDto(false, "Profil joueur introuvable.", Guid.Empty, "", "", 1000, true, new(), new(), new());
        }

        var playerCards = player.InventoryCards
            .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
            .OrderByDescending(pc => pc.Level)
            .ThenByDescending(pc => pc.CurrentAttack + pc.CurrentDefense + pc.CurrentSpeed)
            .Take(MaxTeamSize)
            .Select(MapToBattleDeckCard)
            .ToList();

        if (playerCards.Count == 0)
        {
            return new BiomeDuelSetupDto(false, "Équipez au moins 1 carte disponible dans votre Deck Actif (Collection).", Guid.Empty, "", "", 1000, true, new(), new(), new());
        }

        bool isBot = !opponentId.HasValue || opponentId.Value == Guid.Empty || opponentId.Value == RangerBotId;
        Guid oppId = RangerBotId;
        string oppUsername = "Ranger Darwin (IA)";
        string oppAvatar = UserProfileService.BuildDefaultAvatarSvg("RD");
        int oppElo = Math.Max(900, player.EloRating - 10);
        List<BattleDeckCardDto> oppCards;

        if (!isBot)
        {
            var opp = await _db.Players
                .AsNoTracking()
                .Include(p => p.InventoryCards)
                    .ThenInclude(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(p => p.Id == opponentId!.Value, ct);

            if (opp is not null)
            {
                var oppDeck = opp.InventoryCards
                    .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
                    .OrderByDescending(pc => pc.Level)
                    .ThenByDescending(pc => pc.CurrentAttack)
                    .Take(MaxTeamSize)
                    .Select(MapToBattleDeckCard)
                    .ToList();

                if (oppDeck.Count > 0)
                {
                    oppId = opp.Id;
                    oppUsername = opp.Username;
                    oppAvatar = UserProfileService.ResolveAvatarUrl(opp.AvatarUrl, opp.Username);
                    oppElo = opp.EloRating;
                    oppCards = oppDeck;
                }
                else
                {
                    isBot = true;
                    oppCards = BuildRangerBotCards(playerCards.Count);
                }
            }
            else
            {
                isBot = true;
                oppCards = BuildRangerBotCards(playerCards.Count);
            }
        }
        else
        {
            oppCards = BuildRangerBotCards(playerCards.Count);
        }

        var biomePool = Enum.GetValues<BiomeType>().OrderBy(_ => _rng.Next()).Take(3).ToList();
        var rulePool = BiomeDuelRules.OrderBy(_ => _rng.Next()).Take(3).ToList();
        var lanes = new List<BiomeDuelLaneDto>(3);
        for (int i = 0; i < 3; i++)
        {
            lanes.Add(new BiomeDuelLaneDto(
                i,
                biomePool[i],
                Showcase3DService.GetBiomeLabel(biomePool[i]),
                rulePool[i].Key,
                rulePool[i].Title,
                rulePool[i].Description));
        }

        return new BiomeDuelSetupDto(
            true,
            "Duel sur 3 Biomes prêt !",
            oppId,
            oppUsername,
            oppAvatar,
            oppElo,
            isBot,
            lanes,
            playerCards,
            oppCards);
    }

    public async Task<BattleResultDto> ResolveBiomeDuelAsync(
        ResolveBiomeDuelRequestDto request,
        CancellationToken ct = default)
    {
        if (request.Lanes is null || request.Lanes.Count != 3)
        {
            return FailBattle("Les 3 biomes du duel sont requis.");
        }

        bool isBotBattle = request.IsBot || !request.OpponentId.HasValue || request.OpponentId.Value == Guid.Empty || request.OpponentId.Value == RangerBotId;
        await using var tx = isBotBattle
            ? await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct)
            : await PlayerTransactions.BeginPairAsync(_db, request.PlayerId, request.OpponentId!.Value, ct);

        var playerA = await _db.Players
            .Include(p => p.InventoryCards)
                .ThenInclude(pc => pc.SpeciesCard)
            .FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);

        if (playerA is null) return FailBattle("Profil joueur introuvable.");

        var now = _clock.GetUtcNow();
        var activeEntitiesA = playerA.InventoryCards
            .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
            .Take(MaxTeamSize)
            .ToList();

        if (activeEntitiesA.Count == 0) return FailBattle("Aucune carte disponible dans votre Deck Actif.");

        var cardsA = activeEntitiesA.Select(MapToBattleDeckCard).ToList();
        var cardsAById = cardsA.ToDictionary(c => c.PlayerCardId);

        PlayerProfile? playerB = null;
        string oppUsername = "Ranger Darwin (IA)";
        string oppAvatar = UserProfileService.BuildDefaultAvatarSvg("RD");
        int eloBBefore = Math.Max(900, playerA.EloRating - 10);
        List<BattleDeckCardDto> cardsB;

        if (!isBotBattle)
        {
            playerB = await _db.Players
                .Include(p => p.InventoryCards)
                    .ThenInclude(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(p => p.Id == request.OpponentId!.Value, ct);

            if (playerB is not null)
            {
                oppUsername = playerB.Username;
                oppAvatar = UserProfileService.ResolveAvatarUrl(playerB.AvatarUrl, playerB.Username);
                eloBBefore = playerB.EloRating;
                cardsB = playerB.InventoryCards
                    .Where(pc => pc.IsInActiveDeck && pc.State == CardState.Disponible)
                    .Take(MaxTeamSize)
                    .Select(MapToBattleDeckCard)
                    .ToList();
            }
            else
            {
                cardsB = request.BotOpponentCards ?? BuildRangerBotCards(cardsA.Count);
            }
        }
        else
        {
            cardsB = request.BotOpponentCards ?? BuildRangerBotCards(cardsA.Count);
        }

        var cardsBById = cardsB.ToDictionary(c => c.PlayerCardId);

        var eval = BiomaSnapEngine.EvaluateBoard(
            request.Lanes,
            request.PlayerPlacements,
            request.OpponentPlacements,
            cardsAById,
            cardsBById);

        var lanePowerA = eval.PlayerLanePower;
        var lanePowerB = eval.OpponentLanePower;
        var rounds = new List<BattleRoundLogDto>();

        for (int laneIdx = 0; laneIdx < 3; laneIdx++)
        {
            var lane = request.Lanes[laneIdx];
            foreach (var c in eval.PlayerLaneCards[laneIdx])
            {
                rounds.Add(new BattleRoundLogDto(
                    c.TurnPlayed, "A", c.CommonName, lane.BiomeLabel,
                    $"Pose sur {lane.BiomeLabel} ({c.EffectBadge})",
                    c.EffectivePower, lanePowerA[laneIdx], false, c.EnergyCost <= 2, false,
                    $"Tour {c.TurnPlayed} · {c.CommonName} (Coût {c.EnergyCost}) sur {lane.BiomeLabel} → {c.EffectivePower} pts ({c.Breakdown})."));
            }
            foreach (var c in eval.OpponentLaneCards[laneIdx])
            {
                rounds.Add(new BattleRoundLogDto(
                    c.TurnPlayed, "B", c.CommonName, lane.BiomeLabel,
                    $"Pose adverse ({c.EffectBadge})",
                    c.EffectivePower, lanePowerB[laneIdx], false, c.EnergyCost <= 2, false,
                    $"Tour {c.TurnPlayed} · {oppUsername} pose {c.CommonName} (Coût {c.EnergyCost}) sur {lane.BiomeLabel} → {c.EffectivePower} pts ({c.Breakdown})."));
            }
        }
        rounds = rounds.OrderBy(r => r.RoundNumber).ToList();

        int lanesWonA = eval.PlayerLanesWon;
        int lanesWonB = eval.OpponentLanesWon;
        int totalPowerA = eval.PlayerTotalPower;
        int totalPowerB = eval.OpponentTotalPower;

        BattleOutcome outcomeForA;
        if (lanesWonA > lanesWonB) outcomeForA = BattleOutcome.Victoire;
        else if (lanesWonB > lanesWonA) outcomeForA = BattleOutcome.Defaite;
        else if (totalPowerA > totalPowerB) outcomeForA = BattleOutcome.Victoire;
        else if (totalPowerB > totalPowerA) outcomeForA = BattleOutcome.Defaite;
        else outcomeForA = BattleOutcome.Egalite;

        int eloABefore = playerA.EloRating;
        int appliedDeltaA = 0;
        int appliedDeltaB = 0;
        int eloAAfter = eloABefore;
        int eloBAfter = eloBBefore;

        // L'IA (Ranger Darwin) est un mode entraînement : aucun gain ni perte d'Elo !
        if (!isBotBattle)
        {
            var (deltaA, deltaB) = ComputeEloDeltas(eloABefore, eloBBefore, outcomeForA);
            eloAAfter = Math.Max(MinEloRating, eloABefore + deltaA);
            eloBAfter = Math.Max(MinEloRating, eloBBefore + deltaB);
            appliedDeltaA = eloAAfter - eloABefore;
            appliedDeltaB = eloBAfter - eloBBefore;
            playerA.EloRating = eloAAfter;
        }
        playerA.LastCloudSyncAt = now;

        int rewardCurrency = outcomeForA switch
        {
            BattleOutcome.Victoire => 70,
            BattleOutcome.Egalite => 30,
            _ => 15
        };
        int rewardXp = outcomeForA switch
        {
            BattleOutcome.Victoire => 45,
            BattleOutcome.Egalite => 25,
            _ => 15
        };
        int cardXp = outcomeForA == BattleOutcome.Victoire ? 25 : 10;

        playerA.VirtualCurrency += rewardCurrency;
        ProgressionService.ApplyPlayerExperience(playerA, rewardXp);

        foreach (var engagedCard in activeEntitiesA)
        {
            ProgressionService.ApplyCardExperience(engagedCard, cardXp);
        }

        if (outcomeForA == BattleOutcome.Victoire)
        {
            playerA.TotalVictories++;
            if (playerB is not null) playerB.TotalDefeats++;
        }
        else if (outcomeForA == BattleOutcome.Defaite)
        {
            playerA.TotalDefeats++;
            if (playerB is not null) playerB.TotalVictories++;
        }

        if (playerB is not null)
        {
            playerB.EloRating = eloBAfter;
            playerB.LastCloudSyncAt = now;
        }

        var primaryBiome = request.Lanes[0].Biome;
        string lanesSummary = string.Join(" | ", request.Lanes.Select((l, i) => $"{l.BiomeLabel} ({lanePowerA[i]} vs {lanePowerB[i]})"));
        string scientificSummary = $"Biomes gagnés : {lanesWonA} à {lanesWonB} (Total {totalPowerA} vs {totalPowerB}) · {lanesSummary}";

        var logPayload = new BattleMatchLogPayload(
            scientificSummary,
            cardsA.Select(c => c.CommonName).ToList(),
            cardsB.Select(c => c.CommonName).ToList(),
            rounds);

        var match = new BattleMatch
        {
            PlayerAId = playerA.Id,
            PlayerBId = playerB?.Id ?? RangerBotId,
            ArenaBiome = primaryBiome,
            OutcomeForPlayerA = outcomeForA,
            EloDeltaPlayerA = appliedDeltaA,
            EloDeltaPlayerB = appliedDeltaB,
            BattleSummaryLog = JsonSerializer.Serialize(logPayload),
            PlayedAt = now
        };
        _db.BattleMatches.Add(match);

        await _db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);

        var summaryA = new BattleCombatantSummaryDto(
            "A", playerA.Id, playerA.Username,
            UserProfileService.ResolveAvatarUrl(playerA.AvatarUrl, playerA.Username),
            eloABefore, eloAAfter, appliedDeltaA, cardsA, totalPowerA, lanesWonA,
            cardsA.Count > 0 ? Math.Round(cardsA.Average(c => c.DangerScore), 0) : 0,
            Math.Round(cardsA.Sum(c => c.WeightKg), 1));

        var summaryB = new BattleCombatantSummaryDto(
            "B", playerB?.Id ?? RangerBotId, oppUsername, oppAvatar,
            eloBBefore, eloBAfter, appliedDeltaB, cardsB, totalPowerB, lanesWonB,
            cardsB.Count > 0 ? Math.Round(cardsB.Average(c => c.DangerScore), 0) : 0,
            Math.Round(cardsB.Sum(c => c.WeightKg), 1));

        string eloTag = isBotBattle ? "Entraînement IA (0 Elo)" : $"{FormatDelta(appliedDeltaA)} Elo";
        string message = outcomeForA switch
        {
            BattleOutcome.Victoire => $"Victoire {lanesWonA}-{lanesWonB} contre {oppUsername} ! ({eloTag} · +{rewardCurrency} cr. · +{cardXp} XP cartes)",
            BattleOutcome.Defaite => $"Défaite {lanesWonA}-{lanesWonB} face à {oppUsername}. ({eloTag} · +{rewardCurrency} cr. · +{cardXp} XP cartes)",
            _ => $"Égalité {lanesWonA}-{lanesWonB} face à {oppUsername}. ({eloTag} · +{rewardCurrency} cr. · +{cardXp} XP cartes)"
        };

        return new BattleResultDto(
            true, message, match.Id, primaryBiome, "Duel 3 Biomes",
            outcomeForA, summaryA, summaryB, rounds, scientificSummary,
            now, rewardCurrency, cardXp);
    }

    private static BattleResultDto FailBattle(string message) => new(
        false,
        message,
        null,
        BiomeType.ForetTemperee,
        Showcase3DService.GetBiomeLabel(BiomeType.ForetTemperee),
        BattleOutcome.EnCours,
        null,
        null,
        new List<BattleRoundLogDto>(),
        string.Empty,
        DateTimeOffset.UtcNow
    );
}
