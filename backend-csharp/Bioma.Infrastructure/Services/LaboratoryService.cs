using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 7 : Le Laboratoire &amp; Fusion Hybride guidée par CLIP (US-37 à US-46).
/// Intègre la protection anti-concurrence (verrou joueur + idempotence PlayerOperation),
/// le calcul de synergie cosinus CLIP (US-42), la génération visuelle unique (US-43),
/// le rollback atomique exact en cas de surcharge/erreur (US-44) et le repos contrôlé des parents (US-46).
/// </summary>
public class LaboratoryService : ILaboratoryService
{
    public const int BaseCostCurrency = 120;
    public const int CatalystExtraCostCurrency = 80;
    public const int FusionEnergyCost = 20;

    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;
    private readonly IPythonAiClient? _aiClient;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LaboratoryService(
        BiomaDbContext db,
        IUserProfileService userService,
        IPythonAiClient? aiClient = null,
        TimeProvider? clock = null)
    {
        _db = db;
        _userService = userService;
        _aiClient = aiClient;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<LaboratoryOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow();
            var restedCards = await _db.PlayerCards
                .Where(pc => pc.PlayerId == playerId && pc.State == CardState.AuRepos && pc.RestUntil != null && pc.RestUntil <= now)
                .ToListAsync(ct);
            if (restedCards.Count > 0)
            {
                foreach (var rc in restedCards)
                {
                    ProgressionService.AutoRefreshRestState(rc, now);
                }
                await _db.SaveChangesAsync(ct);
            }

            var player = await _db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
            var eligible = profile?.Inventory
                .Where(c => c.Stage.Equals(nameof(LifeStage.Adulte), StringComparison.OrdinalIgnoreCase)
                         && c.State.Equals(nameof(CardState.Disponible), StringComparison.OrdinalIgnoreCase))
                .ToList() ?? new List<PlayerCardDto>();

            var fusions = await _db.LaboratoryFusions
                .AsNoTracking()
                .Where(f => f.PlayerId == playerId)
                .OrderByDescending(f => f.CreatedAt)
                .Take(10)
                .ToListAsync(ct);

            var resultIds = fusions
                .Where(f => f.ResultingPlayerCardId.HasValue)
                .Select(f => f.ResultingPlayerCardId!.Value)
                .ToList();

            var resultNames = await _db.PlayerCards
                .AsNoTracking()
                .Include(pc => pc.SpeciesCard)
                .Where(pc => resultIds.Contains(pc.Id))
                .ToDictionaryAsync(pc => pc.Id, pc => pc.SpeciesCard?.CommonName ?? "Hybride", ct);

            var history = fusions.Select(f => new LaboratoryFusionHistoryDto(
                f.Id,
                f.RefundedOnOverload
                    ? "Fusion annulée (Surcharge — Remboursé)"
                    : (f.ResultingPlayerCardId.HasValue && resultNames.TryGetValue(f.ResultingPlayerCardId.Value, out var name) ? name : "Créature hybride"),
                f.UsedCatalystBoost,
                f.CurrencySpent,
                f.RefundedOnOverload,
                f.CreatedAt,
                f.ClipSynergyScore,
                f.EnergySpent)).ToList();

            return new LaboratoryOverviewDto(
                player?.VirtualCurrency ?? 0,
                player?.Energy ?? 0,
                BaseCostCurrency,
                CatalystExtraCostCurrency,
                eligible,
                history,
                FusionEnergyCost);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record LabReceipt(
        bool Success,
        bool RefundedOnOverload,
        string Message,
        Guid? HybridCardId,
        double ClipSynergyScore,
        double ClipCoherenceScore,
        string SynergyExplanation
    );

    public async Task<LaboratoryFusionResultDto> FuseCardsAsync(LaboratoryFusionRequestDto request, CancellationToken ct = default)
    {
        if (request.ParentCardAId == Guid.Empty || request.ParentCardBId == Guid.Empty)
        {
            return new LaboratoryFusionResultDto(false, false, "Sélectionnez deux cartes adultes distinctes pour lancer la fusion.", null, null);
        }

        // US-39 : Interdiction stricte de fusionner deux fois la même carte
        if (request.ParentCardAId == request.ParentCardBId)
        {
            return new LaboratoryFusionResultDto(false, false, "Impossible de fusionner deux fois la même carte (US-39).", null, null);
        }

        string? opId = request.RequestId.HasValue
            ? $"lab/{request.PlayerId}/{request.RequestId.Value}"
            : null;

        await _gate.WaitAsync(ct);
        try
        {
            // Phase 1 : Réservation atomique des cartes parentes et des ressources (empêche double-clic / race avec Échanges & Expéditions)
            int totalCost = BaseCostCurrency + (request.UseCatalystBoost ? CatalystExtraCostCurrency : 0);
            AiClipFusionRequestDto aiPayload;

            await using (var reserveTx = await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct))
            {
                if (opId is not null)
                {
                    var cached = await PlayerTransactions.TryGetReceiptAsync<LabReceipt>(_db, opId, ct);
                    if (cached is not null)
                    {
                        var cachedProfile = await _userService.GetProfileWithInventoryAsync(request.PlayerId, ct);
                        var cachedCard = cached.HybridCardId.HasValue
                            ? cachedProfile?.Inventory.FirstOrDefault(c => c.Id == cached.HybridCardId.Value)
                            : null;
                        return new LaboratoryFusionResultDto(
                            cached.Success,
                            cached.RefundedOnOverload,
                            cached.Message,
                            cachedCard,
                            cachedProfile,
                            cached.ClipSynergyScore,
                            cached.ClipCoherenceScore,
                            cached.SynergyExplanation);
                    }
                }

                var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);
                if (player is null)
                {
                    return new LaboratoryFusionResultDto(false, false, "Profil joueur introuvable.", null, null);
                }

                var cardA = await _db.PlayerCards
                    .Include(pc => pc.SpeciesCard)
                    .FirstOrDefaultAsync(pc => pc.Id == request.ParentCardAId && pc.PlayerId == request.PlayerId, ct);
                var cardB = await _db.PlayerCards
                    .Include(pc => pc.SpeciesCard)
                    .FirstOrDefaultAsync(pc => pc.Id == request.ParentCardBId && pc.PlayerId == request.PlayerId, ct);

                if (cardA is null || cardB is null)
                {
                    return new LaboratoryFusionResultDto(false, false, "Une des cartes sélectionnées est introuvable dans votre inventaire.", null, null);
                }

                var now = _clock.GetUtcNow();
                ProgressionService.AutoRefreshRestState(cardA, now);
                ProgressionService.AutoRefreshRestState(cardB, now);

                // US-38 : Cartes Adultes disponibles uniquement
                if (cardA.Stage != LifeStage.Adulte || cardB.Stage != LifeStage.Adulte)
                {
                    return new LaboratoryFusionResultDto(false, false, "Seules les cartes au stade Adulte peuvent être fusionnées au Laboratoire (US-38).", null, null);
                }

                if (cardA.State != CardState.Disponible || cardB.State != CardState.Disponible)
                {
                    return new LaboratoryFusionResultDto(false, false, "Les deux cartes parentes doivent être disponibles (ni en expédition, ni au repos, ni aux enchères).", null, null);
                }

                // US-40 : Vérification stricte de la monnaie ET de l'énergie
                if (player.VirtualCurrency < totalCost)
                {
                    return new LaboratoryFusionResultDto(false, false, $"Monnaie insuffisante ({totalCost} crédits requis, vous avez {player.VirtualCurrency}).", null, null);
                }

                if (player.Energy < FusionEnergyCost)
                {
                    return new LaboratoryFusionResultDto(false, false, $"Énergie insuffisante ({FusionEnergyCost} énergie requise, vous avez {player.Energy}). Appliquez un soin quotidien pour regagner de l'énergie.", null, null);
                }

                // Débit exact et verrouillage d'état temporaire (AuRepos) avant l'appel IA externe
                player.VirtualCurrency -= totalCost;
                player.Energy -= FusionEnergyCost;
                cardA.State = CardState.AuRepos;
                cardB.State = CardState.AuRepos;

                var spA = cardA.SpeciesCard;
                var spB = cardB.SpeciesCard;
                string nameA = (spA?.CommonName ?? "Espèce A").Split(' ')[0];
                string nameB = (spB?.CommonName ?? "Espèce B").Split(' ')[0];
                string sciA = (spA?.ScientificName ?? "spA").Split(' ').Last();
                string sciB = (spB?.ScientificName ?? "spB").Split(' ').Last();

                aiPayload = new AiClipFusionRequestDto(
                    spA?.CommonName ?? "Parent A",
                    spA?.ScientificName ?? "Animalia spA",
                    (spA?.Biome ?? BiomeType.ForetTemperee).ToString(),
                    cardA.WeightKg,
                    spA?.DangerScore ?? 25,
                    spB?.CommonName ?? "Parent B",
                    spB?.ScientificName ?? "Animalia spB",
                    (spB?.Biome ?? BiomeType.Savane).ToString(),
                    cardB.WeightKg,
                    spB?.DangerScore ?? 25,
                    $"{nameA} × {nameB}",
                    $"Hybridus {sciA.ToLowerInvariant()}-{sciB.ToLowerInvariant()}",
                    request.UseCatalystBoost,
                    request.SimulateOverload,
                    (request.RequestId ?? Guid.NewGuid()).ToString("N"));

                await _db.SaveChangesAsync(ct);
                if (reserveTx is not null) await reserveTx.CommitAsync(ct);
            }

            // Phase 2 : Appel CLIP / Générateur Hybride hors verrou SQL (évite de bloquer la base pendant l'inférence)
            AiClipFusionResponseDto clipOutcome;
            if (request.SimulateOverload)
            {
                clipOutcome = new AiClipFusionResponseDto(false, true, 0, 0, 1.0, 1.0, string.Empty, string.Empty);
            }
            else if (_aiClient is not null)
            {
                try
                {
                    clipOutcome = await _aiClient.ComputeClipFusionAsync(aiPayload, ct);
                }
                catch
                {
                    clipOutcome = new AiClipFusionResponseDto(false, true, 0, 0, 1.0, 1.0, string.Empty, string.Empty);
                }
            }
            else
            {
                clipOutcome = PythonAiClient.ComputeLocalClipFallback(aiPayload);
            }

            // Phase 3 : Finalisation atomique OU Rollback intégral garanti (US-44)
            await using (var finalizeTx = await PlayerTransactions.BeginAsync(_db, request.PlayerId, CancellationToken.None))
            {
                var player = await _db.Players.FirstAsync(p => p.Id == request.PlayerId, CancellationToken.None);
                var cardA = await _db.PlayerCards.Include(pc => pc.SpeciesCard).FirstAsync(pc => pc.Id == request.ParentCardAId, CancellationToken.None);
                var cardB = await _db.PlayerCards.Include(pc => pc.SpeciesCard).FirstAsync(pc => pc.Id == request.ParentCardBId, CancellationToken.None);
                var now = _clock.GetUtcNow();

                if (!clipOutcome.Success || clipOutcome.IsOverloaded)
                {
                    // US-44 : Restauration EXACTE des ressources débitées et de la disponibilité des 2 cartes parentes
                    player.VirtualCurrency += totalCost;
                    player.Energy += FusionEnergyCost;
                    cardA.State = CardState.Disponible;
                    cardA.RestUntil = null;
                    cardB.State = CardState.Disponible;
                    cardB.RestUntil = null;

                    const string apologyMsg = "Le laboratoire est momentanément surchargé. Veuillez nous excuser : vos crédits, votre énergie et vos deux cartes parentes ont été intégralement restaurés (US-44).";

                    _db.LaboratoryFusions.Add(new LaboratoryFusion
                    {
                        PlayerId = player.Id,
                        ParentPlayerCardAId = cardA.Id,
                        ParentPlayerCardBId = cardB.Id,
                        UsedCatalystBoost = request.UseCatalystBoost,
                        EnergySpent = 0,
                        CurrencySpent = 0,
                        RefundedOnOverload = true,
                        CreatedAt = now
                    });

                    if (opId is not null)
                    {
                        PlayerTransactions.WriteReceipt(_db, opId, new LabReceipt(false, true, apologyMsg, null, 0, 0, string.Empty));
                    }

                    await _db.SaveChangesAsync(CancellationToken.None);
                    if (finalizeTx is not null) await finalizeTx.CommitAsync(CancellationToken.None);

                    var refundedProfile = await _userService.GetProfileWithInventoryAsync(player.Id, CancellationToken.None);
                    return new LaboratoryFusionResultDto(false, true, apologyMsg, null, refundedProfile);
                }

                // US-41 & US-42 : Calcul équilibré des statistiques hybrides guidé par le multiplicateur CLIP + Boost (+10%)
                double multiplier = clipOutcome.TotalStatMultiplier > 0.5
                    ? clipOutcome.TotalStatMultiplier
                    : (1.15 * (request.UseCatalystBoost ? 1.10 : 1.0));

                int hybridAtk = (int)Math.Ceiling(((cardA.CurrentAttack + cardB.CurrentAttack) / 2.0) * multiplier);
                int hybridDef = (int)Math.Ceiling(((cardA.CurrentDefense + cardB.CurrentDefense) / 2.0) * multiplier);
                int hybridSpd = (int)Math.Ceiling(((cardA.CurrentSpeed + cardB.CurrentSpeed) / 2.0) * multiplier);
                double hybridWeight = Math.Round((cardA.WeightKg + cardB.WeightKg) / 2.0, 1);

                var spA = cardA.SpeciesCard;
                var spB = cardB.SpeciesCard;
                var rarityA = spA?.Rarity ?? CardRarity.Commune;
                var rarityB = spB?.Rarity ?? CardRarity.Commune;
                var hybridRarity = (CardRarity)Math.Max((int)rarityA, (int)rarityB);
                if (request.UseCatalystBoost && hybridRarity < CardRarity.Legendaire)
                {
                    hybridRarity = (CardRarity)((int)hybridRarity + 1);
                }

                string uniqueImageUrl = !string.IsNullOrWhiteSpace(clipOutcome.GeneratedImageUrl)
                    ? clipOutcome.GeneratedImageUrl
                    : PythonAiClient.BuildUniqueHybridSvg(aiPayload.HybridName, aiPayload.HybridScientific, aiPayload.ParentAName, aiPayload.ParentBName, aiPayload.ParentABiome, aiPayload.ParentBBiome, clipOutcome.ClipSynergyScore, request.UseCatalystBoost, aiPayload.RequestSeed);

                var hybridSpecies = new SpeciesCard
                {
                    CommonName = aiPayload.HybridName,
                    ScientificName = aiPayload.HybridScientific,
                    Family = "Hybridae",
                    Kingdom = spA?.Kingdom ?? "Animalia",
                    SourceApi = "Laboratoire",
                    ExternalId = $"lab-{Guid.NewGuid():N}",
                    ImageUrl = uniqueImageUrl,
                    CountryOrPlace = "Laboratoire Bioma (CLIP)",
                    ObservedDate = now.ToString("yyyy-MM-dd"),
                    Rarity = hybridRarity,
                    Biome = spA?.Biome ?? BiomeType.ForetTemperee,
                    AverageWeightKg = hybridWeight,
                    DangerScore = Math.Min(100, (int)Math.Ceiling(((spA?.DangerScore ?? 30) + (spB?.DangerScore ?? 30)) / 2.0 * (1.0 + clipOutcome.ClipSynergyScore * 0.15))),
                    HabitatDescription = $"Créature hybride issue de {spA?.CommonName ?? "Parent A"} et {spB?.CommonName ?? "Parent B"} ({clipOutcome.SynergyExplanation}).",
                    BiologicalDescription = $"Hybride créé au Laboratoire Bioma combinant les traits de {spA?.CommonName ?? "Parent A"} ({spA?.ScientificName}) et {spB?.CommonName ?? "Parent B"} ({spB?.ScientificName}). {clipOutcome.SynergyExplanation}",
                    BaseAttack = hybridAtk,
                    BaseDefense = hybridDef,
                    BaseSpeed = hybridSpd,
                    IsHybrid = true,
                    CreatedAt = now
                };
                _db.Cards.Add(hybridSpecies);

                // US-45 : Ajout définitif de la nouvelle carte hybride à l'inventaire
                var hybridPlayerCard = new PlayerCard
                {
                    PlayerId = player.Id,
                    SpeciesCardId = hybridSpecies.Id,
                    SpeciesCard = hybridSpecies,
                    CustomNickname = aiPayload.HybridName,
                    Level = 1,
                    ExperiencePoints = 100,
                    Stage = LifeStage.Adulte,
                    State = CardState.Disponible,
                    IsInActiveDeck = false,
                    CurrentAttack = hybridAtk,
                    CurrentDefense = hybridDef,
                    CurrentSpeed = hybridSpd,
                    WeightKg = hybridWeight,
                    PolaroidFinish = request.UseCatalystBoost ? "Holographique" : "Or",
                    ObtainedVia = "Laboratoire",
                    AcquiredAt = now
                };
                _db.PlayerCards.Add(hybridPlayerCard);

                // US-46 : Mise au repos temporisée des 2 cartes parentes + nettoyage Deck / Vitrine / Échanges en attente
                var restUntil = now.Add(ProgressionService.FusionRestDuration);
                cardA.State = CardState.AuRepos;
                cardA.RestUntil = restUntil;
                cardA.IsInActiveDeck = false;

                cardB.State = CardState.AuRepos;
                cardB.RestUntil = restUntil;
                cardB.IsInActiveDeck = false;

                var parentIds = new[] { cardA.Id, cardB.Id };
                var pedestalsToClear = await _db.ShowcasePedestals
                    .Where(p => p.DisplayedPlayerCardId != null && parentIds.Contains(p.DisplayedPlayerCardId.Value))
                    .ToListAsync(CancellationToken.None);
                foreach (var ped in pedestalsToClear)
                {
                    ped.DisplayedPlayerCardId = null;
                }

                var pendingTrades = await _db.TradeOffers
                    .Where(t => t.Status == TradeStatus.EnAttente &&
                                (parentIds.Contains(t.OfferedPlayerCardId) ||
                                 (t.RequestedPlayerCardId != null && parentIds.Contains(t.RequestedPlayerCardId.Value))))
                    .ToListAsync(CancellationToken.None);
                foreach (var offer in pendingTrades)
                {
                    offer.Status = TradeStatus.Annule;
                }

                _db.LaboratoryFusions.Add(new LaboratoryFusion
                {
                    PlayerId = player.Id,
                    ParentPlayerCardAId = cardA.Id,
                    ParentPlayerCardBId = cardB.Id,
                    UsedCatalystBoost = request.UseCatalystBoost,
                    EnergySpent = FusionEnergyCost,
                    CurrencySpent = totalCost,
                    ResultingPlayerCardId = hybridPlayerCard.Id,
                    GeneratedAiImageUrl = uniqueImageUrl,
                    ClipSynergyScore = clipOutcome.ClipSynergyScore,
                    ClipCoherenceScore = clipOutcome.ClipCoherenceScore,
                    RefundedOnOverload = false,
                    CreatedAt = now
                });

                string successMsg = $"Fusion réussie ! « {aiPayload.HybridName} » rejoint votre collection (affinité CLIP {clipOutcome.ClipSynergyScore * 100:0}% · parents au repos 2h).";
                if (opId is not null)
                {
                    PlayerTransactions.WriteReceipt(_db, opId, new LabReceipt(
                        true,
                        false,
                        successMsg,
                        hybridPlayerCard.Id,
                        clipOutcome.ClipSynergyScore,
                        clipOutcome.ClipCoherenceScore,
                        clipOutcome.SynergyExplanation));
                }

                player.LastCloudSyncAt = now;
                await _db.SaveChangesAsync(CancellationToken.None);
                if (finalizeTx is not null) await finalizeTx.CommitAsync(CancellationToken.None);

                var updatedProfile = await _userService.GetProfileWithInventoryAsync(player.Id, CancellationToken.None);
                var hybridDto = updatedProfile?.Inventory.FirstOrDefault(c => c.Id == hybridPlayerCard.Id);

                return new LaboratoryFusionResultDto(
                    true,
                    false,
                    successMsg,
                    hybridDto,
                    updatedProfile,
                    clipOutcome.ClipSynergyScore,
                    clipOutcome.ClipCoherenceScore,
                    clipOutcome.SynergyExplanation);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
