using Bioma.Application.DTOs;
using Bioma.Domain.Enums;

namespace Bioma.Infrastructure.Services;

public enum SnapEffectKind
{
    PackReveal,        // ⚡ Révélation : +2 Puissance à tes autres cartes déjà sur ce Biome
    AntiPredatorTrap,  // 🛡️ Piège Continu : -3 Puissance à chaque carte adverse de Coût ≥ 4 sur ce Biome
    PredatorReveal,    // 🔥 Révélation : -2 Puissance à la carte adverse la plus faible sur ce Biome
    GuardianOngoing,   // 🌿 Continu : +3 Puissance si tu as au moins 2 cartes sur ce Biome
    HybridOngoing      // 🧬 Continu : +2 Puissance par Biome distinct où tu as au moins 1 carte
}

public sealed record SnapCardProfile(
    int EnergyCost,
    int BasePower,
    SnapEffectKind EffectKind,
    string RoleLabel,
    string EffectBadge,
    string EffectDescription
);

public sealed record SnapCardOnBoard(
    Guid CardId,
    string CommonName,
    string ImageUrl,
    int EnergyCost,
    int BasePower,
    int EffectivePower,
    string RoleLabel,
    string EffectBadge,
    string Breakdown,
    int TurnPlayed
);

public sealed record SnapBoardEvaluation(
    int[] PlayerLanePower,
    int[] OpponentLanePower,
    List<SnapCardOnBoard>[] PlayerLaneCards,
    List<SnapCardOnBoard>[] OpponentLaneCards,
    int PlayerLanesWon,
    int OpponentLanesWon,
    int PlayerTotalPower,
    int OpponentTotalPower
);

/// <summary>
/// Moteur tactique « Bioma Snap » : 3 Biomes simultanés, 5 tours (1→5 Énergies), deck jusqu'à 8 cartes.
/// Garantit que les petits animaux (Coût 1–2) sont essentiels pour le tempo, les combos et contrer les gros prédateurs (Coût 4–5).
/// </summary>
public static class BiomaSnapEngine
{
    public const int TotalTurns = 5;
    public const int MaxCardsPerLane = 4;
    public const int StartingHandSize = 4;

    public static SnapCardProfile GetCardProfile(BattleDeckCardDto card) =>
        ComputeProfile(
            card.WeightKg,
            card.DangerScore,
            card.CurrentAttack,
            card.CurrentDefense,
            card.CurrentSpeed,
            card.Level,
            card.Stage,
            card.Rarity);

    public static SnapCardProfile GetCardProfile(PlayerCardDto card) =>
        ComputeProfile(
            card.WeightKg,
            card.DangerScore,
            card.CurrentAttack,
            card.CurrentDefense,
            card.CurrentSpeed,
            card.Level,
            card.Stage,
            card.Rarity);

    private static SnapCardProfile ComputeProfile(
        double weightKg,
        int dangerScore,
        int atk,
        int def,
        int spd,
        int level,
        string stage,
        string rarity)
    {
        bool isHybrid = string.Equals(rarity, nameof(CardRarity.Hybride), StringComparison.OrdinalIgnoreCase);
        bool isAdult = string.Equals(stage, nameof(LifeStage.Adulte), StringComparison.OrdinalIgnoreCase);

        // 1. Coût en Énergie (1 à 5) dérivé des vraies données biologiques (poids + dangerosité + stats)
        int cost;
        if (isHybrid)
        {
            cost = (atk + def + spd) >= 195 ? 5 : 4;
        }
        else if (weightKg < 5.0 && dangerScore < 35)
        {
            cost = 1;
        }
        else if (weightKg < 16.0 && dangerScore < 50)
        {
            cost = 2;
        }
        else if (weightKg < 60.0 && dangerScore < 72)
        {
            cost = 3;
        }
        else if (weightKg < 220.0 && dangerScore < 88)
        {
            cost = 4;
        }
        else
        {
            cost = 5;
        }

        // 2. Puissance de base équilibrée autour de la courbe d'énergie (les petits gardent un excellent ratio Puissance/Coût)
        double statAvg = (atk + def + spd) / 3.0;
        int statOffset = Math.Clamp((int)Math.Round((statAvg - 45.0) / 18.0), -1, 2);
        int basePower = cost switch
        {
            1 => 2 + Math.Max(0, statOffset),
            2 => 4 + statOffset,
            3 => 6 + statOffset,
            4 => 8 + statOffset,
            _ => 11 + statOffset
        };
        if (isAdult) basePower += 1;
        if (level >= 3) basePower += Math.Min(2, (level - 1) / 2);
        basePower = Math.Max(2, basePower);

        // 3. Effet automatique selon le profil (couvre 100% des espèces existantes, GBIF et Hybrides)
        if (isHybrid)
        {
            return new SnapCardProfile(
                cost, basePower, SnapEffectKind.HybridOngoing,
                "Hybride", "🧬 +2 / biome",
                "Continu : +2 Puissance pour chaque Biome où tu as au moins 1 carte (ignore les malus de biome).");
        }

        if (cost <= 2)
        {
            if (def >= atk)
            {
                return new SnapCardProfile(
                    cost, basePower, SnapEffectKind.AntiPredatorTrap,
                    "Piège", "🛡️ -3 gros",
                    "Piège Continu : inflige -3 Puissance à chaque carte adverse de Coût ≥ 4 sur ce Biome.");
            }
            return new SnapCardProfile(
                cost, basePower, SnapEffectKind.PackReveal,
                "Agile", "⚡ +2 alliés",
                "Révélation : donne +2 Puissance à chacune de tes autres cartes déjà posées sur ce Biome.");
        }

        if (dangerScore >= 55 && atk >= def)
        {
            return new SnapCardProfile(
                cost, basePower, SnapEffectKind.PredatorReveal,
                "Prédateur", "🔥 -2 ennemi",
                "Révélation : retire -2 Puissance à la carte adverse la plus faible sur ce Biome.");
        }

        if (cost == 3 && def > atk)
        {
            return new SnapCardProfile(
                cost, basePower, SnapEffectKind.AntiPredatorTrap,
                "Défenseur", "🛡️ -3 gros",
                "Piège Continu : inflige -3 Puissance à chaque carte adverse de Coût ≥ 4 sur ce Biome.");
        }

        return new SnapCardProfile(
            cost, basePower, SnapEffectKind.GuardianOngoing,
            "Gardien", "🌿 +3 groupe",
            "Continu : gagne +3 Puissance si tu contrôles au moins 2 cartes sur ce Biome.");
    }

    public static SnapBoardEvaluation EvaluateBoard(
        IReadOnlyList<BiomeDuelLaneDto> lanes,
        IReadOnlyList<BiomeDuelPlacementDto> playerPlacements,
        IReadOnlyList<BiomeDuelPlacementDto> opponentPlacements,
        IReadOnlyDictionary<Guid, BattleDeckCardDto> playerCards,
        IReadOnlyDictionary<Guid, BattleDeckCardDto> opponentCards)
    {
        var pEntries = new List<(BattleDeckCardDto Card, SnapCardProfile Profile, int Turn, int Bonus, List<string> Notes)>[3];
        var oEntries = new List<(BattleDeckCardDto Card, SnapCardProfile Profile, int Turn, int Bonus, List<string> Notes)>[3];
        for (int i = 0; i < 3; i++)
        {
            pEntries[i] = new();
            oEntries[i] = new();
        }

        // Construit les cartes posées dans l'ordre chronologique des tours
        foreach (var p in playerPlacements.OrderBy(x => x.TurnNumber))
        {
            if (p.LaneIndex is < 0 or > 2 || !playerCards.TryGetValue(p.CardId, out var c)) continue;
            if (pEntries[p.LaneIndex].Count >= MaxCardsPerLane) continue;
            pEntries[p.LaneIndex].Add((c, GetCardProfile(c), p.TurnNumber, 0, new List<string>()));
        }

        foreach (var p in opponentPlacements.OrderBy(x => x.TurnNumber))
        {
            if (p.LaneIndex is < 0 or > 2 || !opponentCards.TryGetValue(p.CardId, out var c)) continue;
            if (oEntries[p.LaneIndex].Count >= MaxCardsPerLane) continue;
            oEntries[p.LaneIndex].Add((c, GetCardProfile(c), p.TurnNumber, 0, new List<string>()));
        }

        int playerDistinctLanes = pEntries.Count(l => l.Count > 0);
        int oppDistinctLanes = oEntries.Count(l => l.Count > 0);

        // Applique affinités de biome, règles de terrain, Révélations et Continus/Pièges
        for (int laneIdx = 0; laneIdx < 3; laneIdx++)
        {
            var lane = lanes[laneIdx];
            ApplyBiomeAndRuleModifiers(pEntries[laneIdx], lane);
            ApplyBiomeAndRuleModifiers(oEntries[laneIdx], lane);

            ApplyOngoingAndRevealEffects(pEntries[laneIdx], oEntries[laneIdx], playerDistinctLanes);
            ApplyOngoingAndRevealEffects(oEntries[laneIdx], pEntries[laneIdx], oppDistinctLanes);
        }

        var playerPower = new int[3];
        var oppPower = new int[3];
        var playerBoard = new List<SnapCardOnBoard>[3];
        var oppBoard = new List<SnapCardOnBoard>[3];

        for (int i = 0; i < 3; i++)
        {
            playerBoard[i] = pEntries[i].Select(e =>
            {
                int eff = Math.Max(0, e.Profile.BasePower + e.Bonus);
                return new SnapCardOnBoard(
                    e.Card.PlayerCardId, e.Card.CommonName, e.Card.ImageUrl,
                    e.Profile.EnergyCost, e.Profile.BasePower, eff,
                    e.Profile.RoleLabel, e.Profile.EffectBadge,
                    e.Notes.Count > 0 ? string.Join(" · ", e.Notes) : "Base",
                    e.Turn);
            }).ToList();

            oppBoard[i] = oEntries[i].Select(e =>
            {
                int eff = Math.Max(0, e.Profile.BasePower + e.Bonus);
                return new SnapCardOnBoard(
                    e.Card.PlayerCardId, e.Card.CommonName, e.Card.ImageUrl,
                    e.Profile.EnergyCost, e.Profile.BasePower, eff,
                    e.Profile.RoleLabel, e.Profile.EffectBadge,
                    e.Notes.Count > 0 ? string.Join(" · ", e.Notes) : "Base",
                    e.Turn);
            }).ToList();

            playerPower[i] = playerBoard[i].Sum(c => c.EffectivePower);
            oppPower[i] = oppBoard[i].Sum(c => c.EffectivePower);
        }

        int pWon = 0, oWon = 0;
        for (int i = 0; i < 3; i++)
        {
            if (playerPower[i] > oppPower[i]) pWon++;
            else if (oppPower[i] > playerPower[i]) oWon++;
        }

        return new SnapBoardEvaluation(
            playerPower, oppPower, playerBoard, oppBoard,
            pWon, oWon, playerPower.Sum(), oppPower.Sum());
    }

    private static void ApplyBiomeAndRuleModifiers(
        List<(BattleDeckCardDto Card, SnapCardProfile Profile, int Turn, int Bonus, List<string> Notes)> laneCards,
        BiomeDuelLaneDto lane)
    {
        for (int i = 0; i < laneCards.Count; i++)
        {
            var e = laneCards[i];
            int bonus = e.Bonus;
            var (mult, _) = BattleService.GetBiomeAffinity(e.Card.Biome, lane.Biome);
            bool isHybrid = e.Profile.EffectKind == SnapEffectKind.HybridOngoing;

            if (mult >= 1.20)
            {
                int b = lane.RuleKey == "BIOME_PURE" ? 3 : 2;
                bonus += b;
                e.Notes.Add($"Biome natal +{b}");
            }
            else if (mult >= 1.05)
            {
                bonus += 1;
                e.Notes.Add("Compatible +1");
            }
            else if (mult < 0.95 && !isHybrid)
            {
                bonus -= 1;
                e.Notes.Add("Hostile -1");
            }

            switch (lane.RuleKey)
            {
                case "LIGHT_BOOST":
                    if (e.Profile.EnergyCost <= 2) { bonus += 3; e.Notes.Add("Petit +3"); }
                    break;
                case "UNDERDOG":
                    if (e.Profile.EnergyCost <= 2) { bonus += e.Profile.BasePower; e.Notes.Add($"Coût ≤2 ×2 (+{e.Profile.BasePower})"); }
                    break;
                case "SPEED_X2":
                    if (e.Card.CurrentSpeed >= 55) { bonus += 2; e.Notes.Add("Rapide +2"); }
                    break;
                case "DEFENSE_X2":
                    if (e.Card.CurrentDefense >= 55) { bonus += 2; e.Notes.Add("Solide +2"); }
                    break;
                case "ATTACK_X2":
                    if (e.Card.CurrentAttack >= 60) { bonus += 2; e.Notes.Add("Chasseur +2"); }
                    break;
                case "RARITY_BONUS":
                    if (e.Card.Rarity.Equals("Legendaire", StringComparison.OrdinalIgnoreCase)
                        || e.Card.Rarity.Equals("Hybride", StringComparison.OrdinalIgnoreCase)
                        || e.Card.Rarity.Equals("Rare", StringComparison.OrdinalIgnoreCase))
                    {
                        bonus += 2;
                        e.Notes.Add("Rare +2");
                    }
                    break;
                case "HARMONY":
                    if (laneCards.Count >= 2) { bonus += 2; e.Notes.Add("Meute +2"); }
                    break;
            }

            laneCards[i] = (e.Card, e.Profile, e.Turn, bonus, e.Notes);
        }
    }

    private static void ApplyOngoingAndRevealEffects(
        List<(BattleDeckCardDto Card, SnapCardProfile Profile, int Turn, int Bonus, List<string> Notes)> allies,
        List<(BattleDeckCardDto Card, SnapCardProfile Profile, int Turn, int Bonus, List<string> Notes)> enemies,
        int distinctLanesControlled)
    {
        for (int i = 0; i < allies.Count; i++)
        {
            var src = allies[i];
            switch (src.Profile.EffectKind)
            {
                case SnapEffectKind.PackReveal:
                    // Donne +2 à chaque autre allié sur ce Biome posé au même tour ou avant
                    for (int j = 0; j < allies.Count; j++)
                    {
                        if (j == i || allies[j].Turn > src.Turn) continue;
                        var target = allies[j];
                        target.Notes.Add($"Soutien {src.Card.CommonName} +2");
                        allies[j] = (target.Card, target.Profile, target.Turn, target.Bonus + 2, target.Notes);
                    }
                    break;

                case SnapEffectKind.AntiPredatorTrap:
                    // Piège Continu : -3 à chaque carte adverse de Coût ≥ 4 sur ce Biome
                    for (int j = 0; j < enemies.Count; j++)
                    {
                        if (enemies[j].Profile.EnergyCost < 4) continue;
                        var target = enemies[j];
                        target.Notes.Add($"Piège {src.Card.CommonName} -3");
                        enemies[j] = (target.Card, target.Profile, target.Turn, target.Bonus - 3, target.Notes);
                    }
                    break;

                case SnapEffectKind.PredatorReveal:
                    // Retire -2 à la carte adverse la plus faible présente au moment du tour
                    int weakestIdx = -1;
                    int weakestPow = int.MaxValue;
                    for (int j = 0; j < enemies.Count; j++)
                    {
                        if (enemies[j].Turn > src.Turn) continue;
                        int p = enemies[j].Profile.BasePower + enemies[j].Bonus;
                        if (p < weakestPow)
                        {
                            weakestPow = p;
                            weakestIdx = j;
                        }
                    }
                    if (weakestIdx >= 0)
                    {
                        var target = enemies[weakestIdx];
                        target.Notes.Add($"Prédateur {src.Card.CommonName} -2");
                        enemies[weakestIdx] = (target.Card, target.Profile, target.Turn, target.Bonus - 2, target.Notes);
                    }
                    break;

                case SnapEffectKind.GuardianOngoing:
                    if (allies.Count >= 2)
                    {
                        src.Notes.Add("Gardien +3");
                        allies[i] = (src.Card, src.Profile, src.Turn, src.Bonus + 3, src.Notes);
                    }
                    break;

                case SnapEffectKind.HybridOngoing:
                    int hybBonus = distinctLanesControlled * 2;
                    if (hybBonus > 0)
                    {
                        src.Notes.Add($"Hybride +{hybBonus}");
                        allies[i] = (src.Card, src.Profile, src.Turn, src.Bonus + hybBonus, src.Notes);
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// IA tactique de l'adversaire pour un tour donné (1..5 Énergies) : choisit les meilleures cartes à poser
    /// selon les règles de biomes, les pièges et l'objectif de contrôler 2 biomes sur 3.
    /// </summary>
    public static List<BiomeDuelPlacementDto> ChooseOpponentTurnPlacements(
        int turnNumber,
        int turnEnergy,
        IReadOnlyList<BiomeDuelLaneDto> lanes,
        List<BattleDeckCardDto> opponentHand,
        IReadOnlyList<BiomeDuelPlacementDto> existingOppPlacements,
        IReadOnlyList<BiomeDuelPlacementDto> existingPlayerPlacements,
        IReadOnlyDictionary<Guid, BattleDeckCardDto> playerCardsById,
        Random rng)
    {
        var chosen = new List<BiomeDuelPlacementDto>();
        int remainingEnergy = turnEnergy;
        var laneCounts = new int[3];
        foreach (var p in existingOppPlacements)
            if (p.LaneIndex is >= 0 and <= 2) laneCounts[p.LaneIndex]++;

        var candidates = opponentHand
            .Select(c => (Card: c, Profile: GetCardProfile(c)))
            .OrderByDescending(x => x.Profile.EnergyCost)
            .ThenByDescending(x => x.Profile.BasePower)
            .ToList();

        foreach (var cand in candidates)
        {
            if (cand.Profile.EnergyCost > remainingEnergy) continue;

            int bestLane = -1;
            double bestScore = double.MinValue;
            for (int l = 0; l < 3; l++)
            {
                if (laneCounts[l] >= MaxCardsPerLane) continue;
                var lane = lanes[l];
                double score = cand.Profile.BasePower + rng.NextDouble() * 1.5;

                var (mult, _) = BattleService.GetBiomeAffinity(cand.Card.Biome, lane.Biome);
                if (mult >= 1.20) score += 3.0;
                else if (mult < 0.95 && cand.Profile.EffectKind != SnapEffectKind.HybridOngoing) score -= 2.0;

                if ((lane.RuleKey is "LIGHT_BOOST" or "UNDERDOG") && cand.Profile.EnergyCost <= 2)
                    score += 3.5;

                if (cand.Profile.EffectKind == SnapEffectKind.PackReveal && laneCounts[l] >= 1)
                    score += laneCounts[l] * 2.0;

                if (cand.Profile.EffectKind == SnapEffectKind.AntiPredatorTrap)
                {
                    bool playerHasBigHere = existingPlayerPlacements.Any(pp =>
                        pp.LaneIndex == l && playerCardsById.TryGetValue(pp.CardId, out var pc) && GetCardProfile(pc).EnergyCost >= 4);
                    if (playerHasBigHere) score += 4.0;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestLane = l;
                }
            }

            if (bestLane >= 0)
            {
                chosen.Add(new BiomeDuelPlacementDto(turnNumber, bestLane, cand.Card.PlayerCardId));
                laneCounts[bestLane]++;
                remainingEnergy -= cand.Profile.EnergyCost;
            }

            if (remainingEnergy <= 0) break;
        }

        return chosen;
    }
}
