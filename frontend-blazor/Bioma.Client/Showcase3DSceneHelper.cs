using Bioma.Application.DTOs;

namespace Bioma.Client;

/// <summary>
/// Sérialiseur partagé de l'état de scène 3D (Vitrine3D & aperçu Refuge) vers BiomaVitrine3D JS.
/// </summary>
public static class Showcase3DSceneHelper
{
    public static object BuildSceneState(
        ShowcaseViewDto? showcase,
        int selectedSlotIndex = -1,
        bool placementMode = false) => new
    {
        glbUrl = showcase?.IsActiveBiomeAvailable == true ? showcase.ActiveGlbModelUrl : null,
        selectedSlotIndex,
        placementMode,
        pedestals = showcase?.Pedestals.Select(p => new
        {
            localSlotIndex = p.LocalSlotIndex,
            slotLabel = p.SlotLabel,
            positionX = p.PositionX,
            positionY = p.PositionY,
            positionZ = p.PositionZ,
            displayedCard = p.DisplayedCard is null ? null : new
            {
                id = p.DisplayedCard.Id,
                commonName = p.DisplayedCard.CommonName,
                scientificName = p.DisplayedCard.ScientificName,
                rarity = p.DisplayedCard.Rarity,
                rarityLabel = p.DisplayedCard.RarityLabel,
                biomeLabel = p.DisplayedCard.BiomeLabel,
                imageUrl = p.DisplayedCard.ImageUrl,
                currentAttack = p.DisplayedCard.CurrentAttack,
                currentDefense = p.DisplayedCard.CurrentDefense,
                currentSpeed = p.DisplayedCard.CurrentSpeed,
                level = p.DisplayedCard.Level,
                stage = p.DisplayedCard.Stage
            }
        }).ToList()
    };
}
