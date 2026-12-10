using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Helpers partagés pour le mapping SpeciesCard/PlayerCard et le nettoyage des références (podiums, échanges).
/// Évite la duplication entre UserProfileService, Showcase3DService, BiomaGameService, QuizService,
/// LaboratoryService, ExpeditionService, GachaService, CaptureIrlService et SocialTradeService.
/// </summary>
internal static class CardMappingHelpers
{
    public static PlayerCardDto MapToPlayerCardDto(PlayerCard pc)
    {
        var species = pc.SpeciesCard;
        var rarityEnum = species?.IsHybrid == true ? CardRarity.Hybride : (species?.Rarity ?? CardRarity.Commune);
        string sciName = species?.ScientificName ?? "Species incognita";
        var meta = ScientificSpeciesCatalog.Find(sciName);
        var biomeEnum = species?.IsHybrid == true
            ? species.Biome
            : Showcase3DService.ResolveBiomeForSpecies(sciName, species?.CommonName, species?.Latitude);
        string bioDesc = !string.IsNullOrWhiteSpace(species?.BiologicalDescription)
            ? species!.BiologicalDescription
            : (meta?.BiologicalDescription ?? $"{species?.CommonName ?? "Cette espèce"} ({sciName}) appartient à la famille des {species?.Family ?? "Animalia"} et évolue principalement dans le biome {Showcase3DService.GetBiomeLabel(biomeEnum)}.");
        string habDesc = !string.IsNullOrWhiteSpace(species?.HabitatDescription)
            ? species!.HabitatDescription
            : (meta?.HabitatDescription ?? $"Habitat naturel : {Showcase3DService.GetBiomeLabel(biomeEnum)} ({species?.CountryOrPlace ?? "Distribution mondiale"}).");
        int dangerScore = species?.DangerScore > 0 && species?.DangerScore != 20
            ? species!.DangerScore
            : (meta?.DangerScore ?? species?.DangerScore ?? 25);

        return new PlayerCardDto(
            pc.Id,
            pc.SpeciesCardId,
            species?.CommonName ?? "Espèce inconnue",
            sciName,
            species?.Family ?? "Animalia",
            rarityEnum.ToString(),
            biomeEnum.ToString(),
            species?.ImageUrl ?? string.Empty,
            pc.CustomNickname,
            pc.Level,
            pc.ExperiencePoints,
            pc.Stage.ToString(),
            pc.State.ToString(),
            pc.IsInActiveDeck,
            pc.CurrentAttack,
            pc.CurrentDefense,
            pc.CurrentSpeed,
            pc.WeightKg,
            pc.PolaroidFinish,
            pc.ObtainedVia,
            pc.AcquiredAt,
            GachaService.RarityLabel(rarityEnum),
            species?.ObservationCount ?? GachaService.GetEstimatedNaturalOccurrences(sciName, rarityEnum),
            GachaService.DropRateForRarity(rarityEnum),
            Showcase3DService.GetBiomeLabel(biomeEnum),
            species?.ObservationSource ?? "Estimation",
            pc.LastDailyCareAt,
            bioDesc,
            habDesc,
            pc.RestUntil,
            dangerScore
        );
    }

    public static CardDto MapToCardDto(SpeciesCard card, long? occurrencesOverride = null)
    {
        long occurrences = occurrencesOverride
            ?? card.ObservationCount
            ?? GachaService.GetEstimatedNaturalOccurrences(card.ScientificName, card.Rarity);

        string coords = card.Latitude.HasValue && card.Longitude.HasValue
            ? $"{card.Latitude.Value:F2}°, {card.Longitude.Value:F2}°"
            : "Référentiel API";

        var biome = card.IsHybrid
            ? card.Biome
            : Showcase3DService.ResolveBiomeForSpecies(card.ScientificName, card.CommonName, card.Latitude);

        return new CardDto(
            card.Id,
            card.CommonName,
            card.ScientificName,
            card.Family,
            card.SourceApi,
            card.ImageUrl,
            coords,
            card.CountryOrPlace,
            card.ObservedDate,
            card.Rarity,
            GachaService.RarityLabel(card.Rarity),
            occurrences,
            GachaService.DropRateForRarity(card.Rarity),
            card.BaseAttack,
            card.BaseDefense,
            card.BaseSpeed,
            biome,
            Showcase3DService.GetBiomeLabel(biome),
            card.ObservationSource ?? "Estimation"
        );
    }

    public static PlayerCard CreatePlayerCard(
        Guid playerId,
        SpeciesCard species,
        string obtainedVia,
        DateTimeOffset acquiredAt,
        bool isInActiveDeck = false,
        string? polaroidFinish = null)
    {
        return new PlayerCard
        {
            PlayerId = playerId,
            SpeciesCardId = species.Id,
            SpeciesCard = species,
            CustomNickname = species.CommonName,
            Level = 1,
            ExperiencePoints = 0,
            Stage = LifeStage.Juvenile,
            State = CardState.Disponible,
            IsInActiveDeck = isInActiveDeck,
            CurrentAttack = species.BaseAttack,
            CurrentDefense = species.BaseDefense,
            CurrentSpeed = species.BaseSpeed,
            WeightKg = species.AverageWeightKg,
            PolaroidFinish = polaroidFinish ?? GachaService.PolaroidFinishForRarity(species.Rarity),
            ObtainedVia = obtainedVia,
            AcquiredAt = acquiredAt
        };
    }

    public static async Task ClearPedestalsForCardsAsync(
        BiomaDbContext db,
        IReadOnlyCollection<Guid> cardIds,
        CancellationToken ct)
    {
        if (cardIds.Count == 0) return;

        var pedestals = await db.ShowcasePedestals
            .Where(sp => sp.DisplayedPlayerCardId.HasValue && cardIds.Contains(sp.DisplayedPlayerCardId.Value))
            .ToListAsync(ct);

        foreach (var p in pedestals)
            p.DisplayedPlayerCardId = null;
    }

    public static async Task CancelPendingTradesForCardsAsync(
        BiomaDbContext db,
        IReadOnlyCollection<Guid> cardIds,
        Guid? exceptTradeId,
        CancellationToken ct)
    {
        if (cardIds.Count == 0) return;

        var query = db.TradeOffers.Where(t =>
            t.Status == TradeStatus.EnAttente
            && (cardIds.Contains(t.OfferedPlayerCardId)
                || (t.RequestedPlayerCardId.HasValue && cardIds.Contains(t.RequestedPlayerCardId.Value))));

        if (exceptTradeId.HasValue)
            query = query.Where(t => t.Id != exceptTradeId.Value);

        var pending = await query.ToListAsync(ct);
        foreach (var offer in pending)
        {
            offer.Status = TradeStatus.Annule;
        }
    }
}
