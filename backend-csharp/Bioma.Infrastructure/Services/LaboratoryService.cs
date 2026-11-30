using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 7 : Le Laboratoire &amp; Fusion Hybride (US-37 à US-42, US-44 à US-46).
/// </summary>
public class LaboratoryService : ILaboratoryService
{
    public const int BaseCostCurrency = 120;
    public const int CatalystExtraCostCurrency = 80;
    private const int FusionEnergyCost = 20;

    private readonly BiomaDbContext _db;
    private readonly IUserProfileService _userService;

    public LaboratoryService(BiomaDbContext db, IUserProfileService userService)
    {
        _db = db;
        _userService = userService;
    }

    public async Task<LaboratoryOverviewDto> GetOverviewAsync(Guid playerId, CancellationToken ct = default)
    {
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
            .Take(8)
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
                ? "Fusion annulée (Surcharge)"
                : (f.ResultingPlayerCardId.HasValue && resultNames.TryGetValue(f.ResultingPlayerCardId.Value, out var name) ? name : "Créature hybride"),
            f.UsedCatalystBoost,
            f.CurrencySpent,
            f.RefundedOnOverload,
            f.CreatedAt)).ToList();

        return new LaboratoryOverviewDto(
            player?.VirtualCurrency ?? 0,
            player?.Energy ?? 0,
            BaseCostCurrency,
            CatalystExtraCostCurrency,
            eligible,
            history);
    }

    public async Task<LaboratoryFusionResultDto> FuseCardsAsync(LaboratoryFusionRequestDto request, CancellationToken ct = default)
    {
        // US-39 : Interdiction de fusionner deux fois la même carte
        if (request.ParentCardAId == Guid.Empty || request.ParentCardBId == Guid.Empty)
        {
            return new LaboratoryFusionResultDto(false, false, "Sélectionnez deux cartes adultes pour lancer la fusion.", null, null);
        }

        if (request.ParentCardAId == request.ParentCardBId)
        {
            return new LaboratoryFusionResultDto(false, false, "Impossible de fusionner deux fois la même carte.", null, null);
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

        // US-38 : Deux cartes Adultes disponibles uniquement
        if (cardA.Stage != LifeStage.Adulte || cardB.Stage != LifeStage.Adulte)
        {
            return new LaboratoryFusionResultDto(false, false, "Seules les cartes au stade Adulte peuvent être fusionnées au Laboratoire.", null, null);
        }

        if (cardA.State != CardState.Disponible || cardB.State != CardState.Disponible)
        {
            return new LaboratoryFusionResultDto(false, false, "Les deux cartes parentes doivent être disponibles (non en repos).", null, null);
        }

        int totalCost = BaseCostCurrency + (request.UseCatalystBoost ? CatalystExtraCostCurrency : 0);
        if (player.VirtualCurrency < totalCost)
        {
            return new LaboratoryFusionResultDto(false, false, $"Monnaie insuffisante ({totalCost} crédits requis, vous avez {player.VirtualCurrency}).", null, null);
        }

        // US-40 : Dépenser les ressources
        player.VirtualCurrency -= totalCost;
        player.Energy = Math.Max(0, player.Energy - FusionEnergyCost);

        // US-44 : Remboursement automatique en cas de surcharge du Laboratoire
        if (request.SimulateOverload)
        {
            player.VirtualCurrency += totalCost;
            player.Energy = Math.Min(100, player.Energy + FusionEnergyCost);
            _db.LaboratoryFusions.Add(new LaboratoryFusion
            {
                PlayerId = player.Id,
                ParentPlayerCardAId = cardA.Id,
                ParentPlayerCardBId = cardB.Id,
                UsedCatalystBoost = request.UseCatalystBoost,
                EnergySpent = 0,
                CurrencySpent = 0,
                RefundedOnOverload = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
            await _db.SaveChangesAsync(ct);

            var refundedProfile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
            return new LaboratoryFusionResultDto(
                false,
                true,
                "Le laboratoire est momentanément surchargé. Veuillez nous excuser : vos ressources ont été intégralement remboursées.",
                null,
                refundedProfile);
        }

        // US-42 : Héritage équilibré des statistiques + boost catalyseur (+10% si activé)
        double multiplier = 1.15 * (request.UseCatalystBoost ? 1.10 : 1.0);
        int hybridAtk = (int)Math.Ceiling(((cardA.CurrentAttack + cardB.CurrentAttack) / 2.0) * multiplier);
        int hybridDef = (int)Math.Ceiling(((cardA.CurrentDefense + cardB.CurrentDefense) / 2.0) * multiplier);
        int hybridSpd = (int)Math.Ceiling(((cardA.CurrentSpeed + cardB.CurrentSpeed) / 2.0) * multiplier);
        double hybridWeight = Math.Round((cardA.WeightKg + cardB.WeightKg) / 2.0, 1);

        var spA = cardA.SpeciesCard;
        var spB = cardB.SpeciesCard;
        string nameA = (spA?.CommonName ?? "Espèce A").Split(' ')[0];
        string nameB = (spB?.CommonName ?? "Espèce B").Split(' ')[0];
        string hybridCommonName = $"{nameA} × {nameB}";
        string sciA = (spA?.ScientificName ?? "spA").Split(' ').Last();
        string sciB = (spB?.ScientificName ?? "spB").Split(' ').Last();
        string hybridSciName = $"Hybridus {sciA.ToLowerInvariant()}-{sciB.ToLowerInvariant()}";

        var rarityA = spA?.Rarity ?? CardRarity.Commune;
        var rarityB = spB?.Rarity ?? CardRarity.Commune;
        var hybridRarity = (CardRarity)Math.Max((int)rarityA, (int)rarityB);
        if (request.UseCatalystBoost && hybridRarity < CardRarity.Legendaire)
        {
            hybridRarity = (CardRarity)((int)hybridRarity + 1);
        }

        var hybridSpecies = new SpeciesCard
        {
            CommonName = hybridCommonName,
            ScientificName = hybridSciName,
            Family = "Hybridae",
            Kingdom = spA?.Kingdom ?? "Animalia",
            SourceApi = "Laboratoire",
            ExternalId = $"lab-{Guid.NewGuid():N}",
            ImageUrl = spA?.ImageUrl ?? spB?.ImageUrl ?? string.Empty,
            CountryOrPlace = "Laboratoire Bioma",
            ObservedDate = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd"),
            Rarity = hybridRarity,
            Biome = spA?.Biome ?? BiomeType.ForetTemperee,
            AverageWeightKg = hybridWeight,
            DangerScore = Math.Min(100, (int)Math.Ceiling(((spA?.DangerScore ?? 30) + (spB?.DangerScore ?? 30)) / 2.0 * 1.1)),
            HabitatDescription = $"Créature hybride issue de {spA?.CommonName ?? "Parent A"} et {spB?.CommonName ?? "Parent B"}.",
            BiologicalDescription = $"Hybride créé au Laboratoire Bioma combinant les traits de {spA?.CommonName ?? "Parent A"} ({spA?.ScientificName}) et {spB?.CommonName ?? "Parent B"} ({spB?.ScientificName}).",
            BaseAttack = hybridAtk,
            BaseDefense = hybridDef,
            BaseSpeed = hybridSpd,
            IsHybrid = true
        };
        _db.Cards.Add(hybridSpecies);

        // US-45 : Ajout définitif de la carte hybride à l'inventaire
        var hybridPlayerCard = new PlayerCard
        {
            PlayerId = player.Id,
            SpeciesCardId = hybridSpecies.Id,
            SpeciesCard = hybridSpecies,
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
            AcquiredAt = DateTimeOffset.UtcNow
        };
        _db.PlayerCards.Add(hybridPlayerCard);

        // US-46 : Mise au repos des deux cartes parentes après fusion
        cardA.State = CardState.AuRepos;
        cardA.IsInActiveDeck = false;
        cardB.State = CardState.AuRepos;
        cardB.IsInActiveDeck = false;

        _db.LaboratoryFusions.Add(new LaboratoryFusion
        {
            PlayerId = player.Id,
            ParentPlayerCardAId = cardA.Id,
            ParentPlayerCardBId = cardB.Id,
            UsedCatalystBoost = request.UseCatalystBoost,
            EnergySpent = FusionEnergyCost,
            CurrencySpent = totalCost,
            ResultingPlayerCardId = hybridPlayerCard.Id,
            GeneratedAiImageUrl = hybridSpecies.ImageUrl,
            RefundedOnOverload = false,
            CreatedAt = DateTimeOffset.UtcNow
        });

        player.LastCloudSyncAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        var updatedProfile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
        var hybridDto = updatedProfile?.Inventory.FirstOrDefault(c => c.Id == hybridPlayerCard.Id);

        return new LaboratoryFusionResultDto(
            true,
            false,
            $"Fusion réussie ! « {hybridCommonName} » rejoint votre collection (les 2 parents sont mis au repos).",
            hybridDto,
            updatedProfile);
    }
}
