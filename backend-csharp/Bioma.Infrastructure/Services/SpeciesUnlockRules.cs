using System.Text;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Espèces « bloquées » : une part de chaque biome n'apparaît pas dans les tirages
/// tant que le joueur ne l'a pas débloquée en réussissant une expédition dans ce biome.
///
/// - Le verrou est déterministe : il dépend uniquement du nom scientifique (hachage stable FNV-1a),
///   donc une même espèce reste bloquée d'un lancement à l'autre, sans colonne en base.
/// - Environ <see cref="LockedSharePercent"/> % des espèces de chaque biome sont bloquées.
/// - Un déblocage est mémorisé sur la mission d'expédition (ExpeditionMission.DiscoveredSpeciesCardId) :
///   les espèces débloquées d'un joueur = les espèces découvertes par ses expéditions réussies.
/// </summary>
public static class SpeciesUnlockRules
{
    /// <summary>Part approximative des espèces de chaque biome qui sont bloquées.</summary>
    public const int LockedSharePercent = 20;

    /// <summary>Chance, après une expédition réussie, de trouver la piste d'une espèce bloquée du biome.</summary>
    public const int UnlockChancePercent = 40;

    /// <summary>Espèces de départ, jamais bloquées (elles garantissent un tirage possible sur une base minimale).</summary>
    private static readonly HashSet<string> NeverLocked = new(StringComparer.OrdinalIgnoreCase)
    {
        "Vulpes vulpes",
        "Panthera leo",
        "Haliaeetus leucocephalus"
    };

    public static bool IsLocked(SpeciesCard species) =>
        IsLocked(species.ScientificName, species.IsHybrid, species.SourceApi);

    public static bool IsLocked(string? scientificName, bool isHybrid, string? sourceApi)
    {
        if (isHybrid || string.IsNullOrWhiteSpace(scientificName)) return false;
        if (string.Equals(sourceApi, "Laboratoire", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(sourceApi, "CaptureIRL", StringComparison.OrdinalIgnoreCase)) return false;
        if (NeverLocked.Contains(scientificName.Trim())) return false;
        return StableBucket(scientificName) < LockedSharePercent;
    }

    /// <summary>Valeur de 0 à 99, identique à chaque exécution pour un même nom (contrairement à string.GetHashCode).</summary>
    public static int StableBucket(string scientificName)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(scientificName.Trim().ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 16777619;
        }
        return (int)(hash % 100);
    }

    /// <summary>
    /// Noms scientifiques des espèces débloquées par le joueur (expéditions réussies avec une découverte).
    /// </summary>
    public static async Task<HashSet<string>> GetUnlockedScientificNamesAsync(BiomaDbContext db, Guid playerId, CancellationToken ct)
    {
        var speciesIds = await db.Expeditions
            .AsNoTracking()
            .Where(e => e.PlayerId == playerId
                        && e.Status == ExpeditionStatus.Succes
                        && e.DiscoveredSpeciesCardId != null)
            .Select(e => e.DiscoveredSpeciesCardId!.Value)
            .Distinct()
            .ToListAsync(ct);

        if (speciesIds.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var names = await db.Cards
            .AsNoTracking()
            .Where(c => speciesIds.Contains(c.Id))
            .Select(c => c.ScientificName)
            .ToListAsync(ct);

        return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Une espèce peut sortir au tirage si elle n'est pas bloquée, ou si le joueur l'a débloquée.
    /// </summary>
    public static bool IsDrawableFor(SpeciesCard species, IReadOnlySet<string> unlockedScientificNames) =>
        !IsLocked(species) || unlockedScientificNames.Contains(species.ScientificName);

    /// <summary>
    /// Catalogue allégé (sans les longues descriptions) des espèces pouvant être bloquées, une entrée par nom scientifique.
    /// </summary>
    public static async Task<List<SpeciesCard>> LoadLockedCatalogueAsync(BiomaDbContext db, CancellationToken ct)
    {
        var catalogue = await db.Cards
            .AsNoTracking()
            .Where(c => !c.IsHybrid && c.SourceApi != "Laboratoire")
            .Select(c => new SpeciesCard
            {
                Id = c.Id,
                CommonName = c.CommonName,
                ScientificName = c.ScientificName,
                SourceApi = c.SourceApi,
                ImageUrl = c.ImageUrl,
                Rarity = c.Rarity,
                Biome = c.Biome,
                IsHybrid = c.IsHybrid
            })
            .ToListAsync(ct);

        return catalogue
            .Where(IsLocked)
            .GroupBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }
}
