using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public class BattleServiceTests
{
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ArfaoumoId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static (BattleService Service, BiomaDbContext Db) Create(string dbName, int seed = 42)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false).GetAwaiter().GetResult();

        return (new BattleService(db, new Random(seed)), db);
    }

    // ---------------------------------------------------------------- US-55

    [Fact]
    public async Task SearchOpponents_ExcludesSelf_NeverMatchesEmails_AndTracksOnlinePresence()
    {
        var (service, _) = Create(nameof(SearchOpponents_ExcludesSelf_NeverMatchesEmails_AndTracksOnlinePresence));

        // Signaler Arfaoumo en ligne
        await service.HeartbeatOnlineAsync(ArfaoumoId);

        var all = await service.SearchOpponentsAsync(IanId);
        var arf = Assert.Single(all, o => o.PlayerId == ArfaoumoId);
        Assert.Equal("Arfaoumo", arf.Username);
        Assert.True(arf.IsOnline);
        Assert.True(arf.ActiveDeckCount >= 1);
        Assert.DoesNotContain(all, o => o.PlayerId == IanId);

        // La recherche par e-mail ne doit jamais fonctionner
        var byEmail = await service.SearchOpponentsAsync(IanId, "arfaoumo@bioma.fr");
        Assert.Empty(byEmail);
    }

    [Fact]
    public async Task StartBattle_RejectsSelfChallenge_AndEmptyActiveDeck()
    {
        var (service, db) = Create(nameof(StartBattle_RejectsSelfChallenge_AndEmptyActiveDeck));

        var selfRes = await service.StartBattleAsync(new StartBattleRequestDto(IanId, IanId));
        Assert.False(selfRes.Success);

        // Retirer toutes les cartes du deck actif de Ian
        var ianCards = await db.PlayerCards.Where(pc => pc.PlayerId == IanId).ToListAsync();
        foreach (var c in ianCards)
        {
            c.IsInActiveDeck = false;
        }
        await db.SaveChangesAsync();

        var emptyDeckRes = await service.StartBattleAsync(new StartBattleRequestDto(IanId, ArfaoumoId));
        Assert.False(emptyDeckRes.Success);
    }

    // ---------------------------------------------------------------- US-57

    [Fact]
    public async Task StartBattle_ScientificFactors_WeightDangerAndBiome_DetermineOutcome()
    {
        var (service, db) = Create(nameof(StartBattle_ScientificFactors_WeightDangerAndBiome_DetermineOutcome));

        // Créer deux cartes maîtrisées : un prédateur lourd et dangereux adapté à l'arène Savane,
        // face à une espèce légère peu dangereuse et en milieu hostile (Toundra dans Savane).
        var apexSpecies = new SpeciesCard
        {
            CommonName = "Lion de Savane Apex",
            ScientificName = "Panthera leo apex",
            Biome = BiomeType.Savane,
            Rarity = CardRarity.Legendaire,
            AverageWeightKg = 210.0,
            DangerScore = 95,
            BaseAttack = 70,
            BaseDefense = 65,
            BaseSpeed = 60
        };
        var smallSpecies = new SpeciesCard
        {
            CommonName = "Souris Arctique",
            ScientificName = "Mus toundra",
            Biome = BiomeType.Toundra,
            Rarity = CardRarity.Commune,
            AverageWeightKg = 0.25,
            DangerScore = 5,
            BaseAttack = 25,
            BaseDefense = 25,
            BaseSpeed = 55
        };
        db.Cards.AddRange(apexSpecies, smallSpecies);

        // Vider les decks existants et équiper uniquement ces deux espèces
        var existing = await db.PlayerCards.ToListAsync();
        foreach (var pc in existing) pc.IsInActiveDeck = false;

        var ianCard = new PlayerCard
        {
            PlayerId = IanId,
            SpeciesCardId = apexSpecies.Id,
            CustomNickname = apexSpecies.CommonName,
            Level = 3,
            Stage = LifeStage.Adulte,
            State = CardState.Disponible,
            IsInActiveDeck = true,
            CurrentAttack = apexSpecies.BaseAttack,
            CurrentDefense = apexSpecies.BaseDefense,
            CurrentSpeed = apexSpecies.BaseSpeed,
            WeightKg = apexSpecies.AverageWeightKg
        };
        var arfCard = new PlayerCard
        {
            PlayerId = ArfaoumoId,
            SpeciesCardId = smallSpecies.Id,
            CustomNickname = smallSpecies.CommonName,
            Level = 1,
            Stage = LifeStage.Juvenile,
            State = CardState.Disponible,
            IsInActiveDeck = true,
            CurrentAttack = smallSpecies.BaseAttack,
            CurrentDefense = smallSpecies.BaseDefense,
            CurrentSpeed = smallSpecies.BaseSpeed,
            WeightKg = smallSpecies.AverageWeightKg
        };
        db.PlayerCards.AddRange(ianCard, arfCard);
        await db.SaveChangesAsync();

        var result = await service.StartBattleAsync(new StartBattleRequestDto(
            IanId,
            ArfaoumoId,
            BiomeType.Savane));

        Assert.True(result.Success);
        Assert.Equal(BattleOutcome.Victoire, result.Outcome);
        Assert.Equal(BiomeType.Savane, result.ArenaBiome);
        Assert.NotEmpty(result.Rounds);
        Assert.Contains("Poids", result.ScientificSummary);
        Assert.Contains("Dangerosité", result.ScientificSummary);
        Assert.Contains(result.Rounds, r => r.BiomeBonusApplied || r.WeightAdvantageApplied);
    }

    // ---------------------------------------------------------------- US-58 & US-59

    [Fact]
    public async Task StartBattle_UpdatesEloAndVictories_AndAppearsInLeaderboard()
    {
        var (service, db) = Create(nameof(StartBattle_UpdatesEloAndVictories_AndAppearsInLeaderboard));

        var ianBefore = await db.Players.AsNoTracking().FirstAsync(p => p.Id == IanId);
        var arfBefore = await db.Players.AsNoTracking().FirstAsync(p => p.Id == ArfaoumoId);

        var result = await service.StartBattleAsync(new StartBattleRequestDto(IanId, ArfaoumoId, BiomeType.Savane));
        Assert.True(result.Success);
        Assert.NotNull(result.MatchId);
        Assert.NotNull(result.PlayerSide);
        Assert.NotNull(result.OpponentSide);
        Assert.NotEmpty(result.Rounds);

        var ianAfter = await db.Players.AsNoTracking().FirstAsync(p => p.Id == IanId);
        var arfAfter = await db.Players.AsNoTracking().FirstAsync(p => p.Id == ArfaoumoId);

        if (result.Outcome == BattleOutcome.Victoire)
        {
            Assert.True(ianAfter.EloRating > ianBefore.EloRating);
            Assert.True(arfAfter.EloRating < arfBefore.EloRating);
            Assert.Equal(ianBefore.TotalVictories + 1, ianAfter.TotalVictories);
            Assert.Equal(arfBefore.TotalDefeats + 1, arfAfter.TotalDefeats);
        }
        else if (result.Outcome == BattleOutcome.Defaite)
        {
            Assert.True(ianAfter.EloRating < ianBefore.EloRating);
            Assert.True(arfAfter.EloRating > arfBefore.EloRating);
            Assert.Equal(ianBefore.TotalDefeats + 1, ianAfter.TotalDefeats);
            Assert.Equal(arfBefore.TotalVictories + 1, arfAfter.TotalVictories);
        }

        var leaderboard = await service.GetLeaderboardAsync(IanId);
        Assert.True(leaderboard.Count >= 2);
        Assert.Equal(leaderboard.OrderByDescending(l => l.EloRating).Select(l => l.PlayerId), leaderboard.Select(l => l.PlayerId));
        Assert.Contains(leaderboard, l => l.PlayerId == IanId && l.IsCurrentPlayer);
    }

    // ---------------------------------------------------------------- US-60

    [Fact]
    public async Task GetMatchHistory_ReturnsSymmetricViewForBothParticipants()
    {
        var (service, _) = Create(nameof(GetMatchHistory_ReturnsSymmetricViewForBothParticipants));

        var result = await service.StartBattleAsync(new StartBattleRequestDto(IanId, ArfaoumoId, BiomeType.Taiga));
        Assert.True(result.Success);

        var ianHistory = await service.GetMatchHistoryAsync(IanId);
        var arfHistory = await service.GetMatchHistoryAsync(ArfaoumoId);

        var ianEntry = Assert.Single(ianHistory, h => h.MatchId == result.MatchId);
        var arfEntry = Assert.Single(arfHistory, h => h.MatchId == result.MatchId);

        Assert.Equal(ArfaoumoId, ianEntry.OpponentId);
        Assert.Equal("Arfaoumo", ianEntry.OpponentUsername);
        Assert.Equal(IanId, arfEntry.OpponentId);
        Assert.Equal("Ian", arfEntry.OpponentUsername);

        Assert.Equal(result.Outcome, ianEntry.Outcome);
        if (result.Outcome == BattleOutcome.Victoire)
        {
            Assert.Equal(BattleOutcome.Defaite, arfEntry.Outcome);
            Assert.True(ianEntry.EloDelta > 0);
            Assert.True(arfEntry.EloDelta < 0);
        }
        else if (result.Outcome == BattleOutcome.Defaite)
        {
            Assert.Equal(BattleOutcome.Victoire, arfEntry.Outcome);
            Assert.True(ianEntry.EloDelta < 0);
            Assert.True(arfEntry.EloDelta > 0);
        }

        Assert.NotEmpty(ianEntry.Rounds);
        Assert.NotEmpty(arfEntry.Rounds);
    }

    [Fact]
    public async Task StartBattle_SupportsRangerBotAndHybridCardsWithRewards()
    {
        var (service, db) = Create(nameof(StartBattle_SupportsRangerBotAndHybridCardsWithRewards));

        var hybridSpecies = new SpeciesCard
        {
            CommonName = "Renard × Lion",
            ScientificName = "Hybridus vulpes-leo",
            Family = "Hybridae",
            Rarity = CardRarity.Hybride,
            Biome = BiomeType.Savane,
            AverageWeightKg = 98.0,
            DangerScore = 76,
            BaseAttack = 84,
            BaseDefense = 72,
            BaseSpeed = 76,
            IsHybrid = true
        };
        db.Cards.Add(hybridSpecies);

        foreach (var pc in await db.PlayerCards.Where(c => c.PlayerId == IanId).ToListAsync())
        {
            pc.IsInActiveDeck = false;
        }

        var hybridCard = new PlayerCard
        {
            PlayerId = IanId,
            SpeciesCardId = hybridSpecies.Id,
            CustomNickname = hybridSpecies.CommonName,
            Level = 2,
            Stage = LifeStage.Adulte,
            State = CardState.Disponible,
            IsInActiveDeck = true,
            CurrentAttack = 84,
            CurrentDefense = 72,
            CurrentSpeed = 76,
            WeightKg = 98.0,
            PolaroidFinish = "Hybride"
        };
        db.PlayerCards.Add(hybridCard);
        await db.SaveChangesAsync();

        var ianBefore = await db.Players.AsNoTracking().FirstAsync(p => p.Id == IanId);
        var res = await service.StartBattleAsync(new StartBattleRequestDto(
            IanId,
            BattleService.RangerBotId,
            BiomeType.Savane,
            new List<Guid> { hybridCard.Id },
            Guid.NewGuid()));

        Assert.True(res.Success);
        Assert.Equal("Ranger Darwin (IA)", res.OpponentSide!.Username);
        Assert.Equal("Hybride", res.PlayerSide!.Cards.Single().RarityLabel);
        Assert.True(res.RewardCurrency > 0);
        Assert.True(res.RewardXp > 0);

        var ianAfter = await db.Players.AsNoTracking().FirstAsync(p => p.Id == IanId);
        Assert.Equal(ianBefore.VirtualCurrency + res.RewardCurrency, ianAfter.VirtualCurrency);
    }
}
