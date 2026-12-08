using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

/// <summary>
/// Suite de tests relationnels SQLite vérifiant :
/// - Capture IRL, seuils Vision US-10/US-11, doublon US-14, déduplication hors-ligne US-15
/// - Progression, cooldown soin quotidien US-36, évolution +25% et finition Polaroïd US-33..35
/// - Laboratoire CLIP US-38..46, rollback atomique surcharge US-44, anti double-clic concurrent
/// - Échanges &amp; cadeaux concurrents US-53/US-54 (anti double-dépense)
/// - Batailles 1v1 scientifiques US-55..60 (poids/danger/biome, Elo, anti double-soumission)
/// - Expéditions US-16..21 &amp; US-65 (saisonnalité, annulation, anti double-envoi/double-claim)
/// </summary>
public sealed class BacklogAndConcurrencyTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bioma-conc-{Guid.NewGuid():N}.db");
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid ArfaoumoId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly string SampleBase64Image = Convert.ToBase64String(new byte[64]);

    private BiomaDbContext Open() => new(new DbContextOptionsBuilder<BiomaDbContext>()
        .UseSqlite($"Data Source={_path};Pooling=False").Options);

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Microservice Python hors-ligne (test local).");
    }

    private static PythonAiClient CreateOfflineAiClient() => new(new HttpClient(new OfflineHandler()) { BaseAddress = new Uri("http://localhost:8000") });

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero); // Hiver
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public async Task InitializeAsync()
    {
        await using var db = Open();
        await BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false);
    }

    public Task DisposeAsync()
    {
        if (File.Exists(_path)) File.Delete(_path);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task CaptureIrl_HandlesThresholds_DuplicateReward_AndOfflineIdempotency()
    {
        var ai = CreateOfflineAiClient();
        await using var db = Open();
        var userSvc = new UserProfileService(db);
        var capSvc = new CaptureIrlService(db, ai, userSvc);

        // US-10 : Photo floue -> rejetée sans carte
        var blur = await capSvc.IdentifyAndCaptureAsync(new CapturePhotoRequestDto(IanId, SampleBase64Image, 46.2, 6.1, "flou", "req-blur"));
        Assert.False(blur.Success);
        Assert.Equal("UNRECOGNIZED", blur.Status);
        Assert.Null(blur.CapturedCard);

        // US-11 : Ambiguïté d'angle -> rejetée avec 2+ candidats
        var amb = await capSvc.IdentifyAndCaptureAsync(new CapturePhotoRequestDto(IanId, SampleBase64Image, 46.2, 6.1, "angle", "req-amb"));
        Assert.False(amb.Success);
        Assert.Equal("RETAKE_ANGLE", amb.Status);
        Assert.True(amb.Candidates.Count >= 2);

        // US-09 & US-12 : Capture certifiée d'une nouvelle espèce (Grand dauphin)
        var first = await capSvc.IdentifyAndCaptureAsync(new CapturePhotoRequestDto(IanId, SampleBase64Image, 43.2, 5.4, "dolphin", "req-dolphin-1"));
        Assert.True(first.Success);
        Assert.False(first.IsDuplicate);
        Assert.NotNull(first.CapturedCard);
        Assert.Equal("MilieuMarin", first.DetectedBiome);

        // US-14 & US-15 : Rejeu concurrent hors-ligne du même clientRequestId pour un doublon -> récompensé UNE SEULE FOIS !
        int currencyBeforeDup;
        await using (var chk = Open()) currencyBeforeDup = (await chk.Players.FindAsync(IanId))!.VirtualCurrency;

        async Task<CapturePhotoResultDto> RunDup()
        {
            await using var c = Open();
            return await new CaptureIrlService(c, ai, new UserProfileService(c))
                .IdentifyAndCaptureAsync(new CapturePhotoRequestDto(IanId, SampleBase64Image, 43.2, 5.4, "dolphin", "offline-dup-key", true));
        }

        var parallel = await Task.WhenAll(Task.Run(RunDup), Task.Run(RunDup));
        Assert.All(parallel, r =>
        {
            Assert.True(r.Success);
            Assert.True(r.IsDuplicate);
            Assert.True(r.BonusCurrencyAwarded > 0);
        });

        await using var afterDb = Open();
        var afterPlayer = await afterDb.Players.FindAsync(IanId);
        Assert.Equal(currencyBeforeDup + parallel[0].BonusCurrencyAwarded, afterPlayer!.VirtualCurrency);
    }

    [Fact]
    public async Task DailyCare_EnforcesCooldown_AndEvolvesCardWithStatsAndFinish()
    {
        var clock = new FakeClock();
        await using var db = Open();
        var userSvc = new UserProfileService(db, clock);

        var card = await db.PlayerCards.FirstAsync(c => c.PlayerId == IanId && c.Stage == LifeStage.Juvenile);
        card.ExperiencePoints = 70;
        card.PolaroidFinish = "Standard";
        int atkBefore = card.CurrentAttack;
        int spdBefore = card.CurrentSpeed;
        await db.SaveChangesAsync();

        // 1er soin -> franchit 100 XP -> évolue Adulte (+25% ATK/DEF/VIT + Finition Or)
        var care1 = await userSvc.GiveDailyCareAsync(IanId, card.Id);
        Assert.True(care1.Success);
        Assert.True(care1.EvolvedToAdult);

        var evolvedCard = care1.Profile!.Inventory.First(c => c.Id == card.Id);
        Assert.Equal("Adulte", evolvedCard.Stage);
        Assert.Equal("Or", evolvedCard.PolaroidFinish);
        Assert.Equal((int)Math.Ceiling(atkBefore * 1.25), evolvedCard.CurrentAttack);
        Assert.Equal((int)Math.Ceiling(spdBefore * 1.25), evolvedCard.CurrentSpeed);

        // US-36 : 2e soin immédiat le même jour -> refusé par cooldown !
        var care2 = await userSvc.GiveDailyCareAsync(IanId, card.Id);
        Assert.False(care2.Success);

        // Avance l'horloge de 21h -> soin à nouveau autorisé !
        clock.Now = clock.Now.AddHours(21);
        var care3 = await userSvc.GiveDailyCareAsync(IanId, card.Id);
        Assert.True(care3.Success);
    }

    [Fact]
    public async Task Laboratory_ClipFusion_ExactOverloadRollback_AndConcurrentDoubleClickSafety()
    {
        var ai = CreateOfflineAiClient();
        Guid cardAId, cardBId;
        await using (var setup = Open())
        {
            var ian = await setup.Players.FindAsync(IanId);
            ian!.VirtualCurrency = 500;
            ian.Energy = 25; // Juste assez pour 1 fusion (20 énergie) -> teste aussi l'absence de corruption Energy sur rollback !

            var cards = await setup.PlayerCards.Where(c => c.PlayerId == IanId).Take(2).ToListAsync();
            foreach (var c in cards)
            {
                c.Stage = LifeStage.Adulte;
                c.State = CardState.Disponible;
            }
            cardAId = cards[0].Id;
            cardBId = cards[1].Id;
            await setup.SaveChangesAsync();
        }

        // US-39 : Interdiction de fusionner la même carte
        await using (var dbSame = Open())
        {
            var sameRes = await new LaboratoryService(dbSame, new UserProfileService(dbSame), ai)
                .FuseCardsAsync(new LaboratoryFusionRequestDto(IanId, cardAId, cardAId, false));
            Assert.False(sameRes.Success);
        }

        // US-44 : Surcharge -> remboursement EXACT des crédits (500), de l'énergie (25, pas 45 ni 100 !) et cartes Disponible
        await using (var dbOverload = Open())
        {
            var overloadRes = await new LaboratoryService(dbOverload, new UserProfileService(dbOverload), ai)
                .FuseCardsAsync(new LaboratoryFusionRequestDto(IanId, cardAId, cardBId, UseCatalystBoost: true, SimulateOverload: true, RequestId: Guid.NewGuid()));
            Assert.False(overloadRes.Success);
            Assert.True(overloadRes.RefundedOnOverload);
        }

        await using (var verifyRollback = Open())
        {
            var p = await verifyRollback.Players.FindAsync(IanId);
            Assert.Equal(500, p!.VirtualCurrency);
            Assert.Equal(25, p.Energy);
            Assert.Equal(CardState.Disponible, (await verifyRollback.PlayerCards.FindAsync(cardAId))!.State);
            Assert.Equal(CardState.Disponible, (await verifyRollback.PlayerCards.FindAsync(cardBId))!.State);
        }

        // Concurrence : 2 requêtes parallèles avec 2 RequestId différents sur le même couple de cartes -> 1 seule réussit !
        var req1 = Guid.NewGuid();
        var req2 = Guid.NewGuid();
        async Task<LaboratoryFusionResultDto> RunFusion(Guid rid)
        {
            await using var c = Open();
            return await new LaboratoryService(c, new UserProfileService(c), ai)
                .FuseCardsAsync(new LaboratoryFusionRequestDto(IanId, cardAId, cardBId, UseCatalystBoost: true, SimulateOverload: false, RequestId: rid));
        }

        var outcomes = await Task.WhenAll(Task.Run(() => RunFusion(req1)), Task.Run(() => RunFusion(req2)));
        var winner = Assert.Single(outcomes, r => r.Success);
        Assert.NotNull(winner.HybridCard);
        Assert.Equal("Hybride", winner.HybridCard!.Rarity);
        Assert.Equal("Hybride", winner.HybridCard.RarityLabel);
        Assert.True(winner.ClipSynergyScore >= 0.50);
        Assert.StartsWith("data:image/", winner.HybridCard.ImageUrl); // US-43 : visuel hybride unique !
        Assert.Equal("Holographique", winner.HybridCard.PolaroidFinish);

        // Rejeu idempotent du gagnant -> renvoie exactement le même hybride sans redébiter
        Guid winnerReqId = outcomes[0].Success ? req1 : req2;
        var replay = await RunFusion(winnerReqId);
        Assert.True(replay.Success);
        Assert.Equal(winner.HybridCard.Id, replay.HybridCard!.Id);

        // Les 2 parents restent disponibles après fusion et le solde exact a été débité une seule fois (500 - 200 = 300, 25 - 20 = 5)
        await using var checkFinal = Open();
        var finalPlayer = await checkFinal.Players.FindAsync(IanId);
        Assert.Equal(300, finalPlayer!.VirtualCurrency);
        Assert.Equal(5, finalPlayer.Energy);
        Assert.Equal(CardState.Disponible, (await checkFinal.PlayerCards.FindAsync(cardAId))!.State);
        Assert.Equal(CardState.Disponible, (await checkFinal.PlayerCards.FindAsync(cardBId))!.State);
    }

    [Fact]
    public async Task SocialTrade_PreventsParallelDoubleSpendOnSameCard()
    {
        Guid ianCardId, arfCard1Id, arfCard2Id;
        await using (var setup = Open())
        {
            setup.Friendships.Add(new Friendship
            {
                RequesterPlayerId = IanId,
                AddresseePlayerId = ArfaoumoId,
                IsAccepted = true
            });
            var foxSpecies = await setup.Cards.FirstAsync();
            var extraCard = new PlayerCard
            {
                PlayerId = ArfaoumoId,
                SpeciesCardId = foxSpecies.Id,
                State = CardState.Disponible
            };
            setup.PlayerCards.Add(extraCard);
            await setup.SaveChangesAsync();

            ianCardId = (await setup.PlayerCards.FirstAsync(c => c.PlayerId == IanId)).Id;
            var arfCards = await setup.PlayerCards.Where(c => c.PlayerId == ArfaoumoId).Take(2).ToListAsync();
            arfCard1Id = arfCards[0].Id;
            arfCard2Id = arfCards[1].Id;
        }

        Guid offer1Id, offer2Id;
        await using (var propDb = Open())
        {
            var svc = new SocialTradeService(propDb);
            await svc.ProposeTradeAsync(IanId, ArfaoumoId, ianCardId, arfCard1Id);
            await svc.ProposeTradeAsync(IanId, ArfaoumoId, ianCardId, arfCard2Id);
            var offers = await propDb.TradeOffers.Where(t => t.Status == TradeStatus.EnAttente).ToListAsync();
            Assert.Equal(2, offers.Count);
            offer1Id = offers[0].Id;
            offer2Id = offers[1].Id;
        }

        // Acceptation parallèle des 2 offres portant sur la même carte d'Ian -> UNE SEULE doit réussir !
        async Task<SocialActionResultDto> Accept(Guid oid)
        {
            await using var c = Open();
            return await new SocialTradeService(c).RespondToTradeAsync(ArfaoumoId, oid, accept: true, requestId: Guid.NewGuid());
        }

        var results = await Task.WhenAll(Task.Run(() => Accept(offer1Id)), Task.Run(() => Accept(offer2Id)));
        Assert.Single(results, r => r.Success);
        Assert.Single(results, r => !r.Success);
    }

    [Fact]
    public async Task Battle1v1_ScientificPower_EloUpdate_AndIdempotentSingleExecution()
    {
        // US-57 : Vérifie la matrice d'affinité biome (+25% natal vs -15% milieu hostile)
        var (savaneMult, _) = BattleService.GetBiomeAffinity(BiomeType.Savane, BiomeType.Savane);
        var (toundraMult, _) = BattleService.GetBiomeAffinity(BiomeType.Savane, BiomeType.Toundra);
        Assert.Equal(1.25, savaneMult);
        Assert.Equal(0.85, toundraMult);

        // US-58 & Anti double-soumission : 2 appels parallèles avec même RequestId -> 1 seul match, 1 seule MAJ Elo & récompenses
        var matchReqId = Guid.NewGuid();
        async Task<BattleResultDto> Fight()
        {
            await using var c = Open();
            return await new BattleService(c, new Random(42))
                .StartBattleAsync(new StartBattleRequestDto(IanId, ArfaoumoId, BiomeType.Savane, null, matchReqId));
        }

        var res = await Task.WhenAll(Task.Run(Fight), Task.Run(Fight));
        Assert.All(res, r => Assert.True(r.Success));
        Assert.Equal(res[0].MatchId, res[1].MatchId);
        Assert.Equal(res[0].PlayerSide!.EloAfter, res[1].PlayerSide!.EloAfter);
        Assert.True(res[0].RewardCurrency > 0);
        Assert.True(res[0].RewardXp > 0);

        await using var verify = Open();
        Assert.Equal(1, await verify.BattleMatches.CountAsync());
        Assert.Equal(res[0].PlayerSide!.EloAfter, (await verify.Players.FindAsync(IanId))!.EloRating);
    }

    [Fact]
    public async Task Expeditions_Seasonality_AntiDoubleSend_CancelAndCoherentVisual()
    {
        var clock = new FakeClock(); // 15 Décembre -> Hiver
        var ai = CreateOfflineAiClient();

        Guid winterHotspotId, summerHotspotId, cardId;
        await using (var db = Open())
        {
            winterHotspotId = (await db.Hotspots.FirstAsync(h => h.ActiveSeason == Season.Hiver)).Id;
            summerHotspotId = (await db.Hotspots.FirstAsync(h => h.ActiveSeason == Season.Ete)).Id;
            cardId = (await db.PlayerCards.FirstAsync(c => c.PlayerId == IanId && c.State == CardState.Disponible)).Id;
        }

        // US-19 : Hotspot d'été refusé en hiver !
        await using (var dbSeason = Open())
        {
            var blocked = await new ExpeditionService(dbSeason, new UserProfileService(dbSeason, clock), ai, clock)
                .StartExpeditionAsync(new StartExpeditionRequestDto(IanId, cardId, summerHotspotId, 15));
            Assert.False(blocked.Success);
            Assert.Contains("Été", blocked.Message);
        }

        // Anti double-envoi concurrent de la même carte -> 1 seule mission créée
        async Task<ExpeditionActionResultDto> StartExp()
        {
            await using var c = Open();
            return await new ExpeditionService(c, new UserProfileService(c, clock), ai, clock)
                .StartExpeditionAsync(new StartExpeditionRequestDto(IanId, cardId, winterHotspotId, 15, Guid.NewGuid()));
        }

        var starts = await Task.WhenAll(Task.Run(StartExp), Task.Run(StartExp));
        var started = Assert.Single(starts, s => s.Success);

        // US-21 : Annulation -> rend la carte Disponible sans récompense
        await using (var dbCancel = Open())
        {
            var cancelRes = await new ExpeditionService(dbCancel, new UserProfileService(dbCancel, clock), ai, clock)
                .CancelExpeditionAsync(IanId, started.Mission!.Id);
            Assert.True(cancelRes.Success);
            Assert.Equal(CardState.Disponible, (await dbCancel.PlayerCards.FindAsync(cardId))!.State);
        }

        // Relance + avance l'horloge + double-claim concurrent -> récompenses créditées UNE SEULE FOIS + visuel US-65 !
        var relaunch = await StartExp();
        Assert.True(relaunch.Success);
        clock.Now = clock.Now.AddSeconds(30);

        int currencyBeforeClaim;
        await using (var cBefore = Open()) currencyBeforeClaim = (await cBefore.Players.FindAsync(IanId))!.VirtualCurrency;

        async Task<ExpeditionActionResultDto> Claim()
        {
            await using var c = Open();
            return await new ExpeditionService(c, new UserProfileService(c, clock), ai, clock)
                .ClaimExpeditionAsync(IanId, relaunch.Mission!.Id);
        }

        var claims = await Task.WhenAll(Task.Run(Claim), Task.Run(Claim));
        Assert.All(claims, c => Assert.True(c.Success));
        Assert.NotNull(claims[0].Mission!.SouvenirImageUrl);
        Assert.StartsWith("data:image/svg+xml", claims[0].Mission!.SouvenirImageUrl);

        await using var cAfter = Open();
        Assert.Equal(currencyBeforeClaim + claims[0].Mission!.RewardCurrency, (await cAfter.Players.FindAsync(IanId))!.VirtualCurrency);
        Assert.Equal(CardState.Disponible, (await cAfter.PlayerCards.FindAsync(cardId))!.State);
    }
}
