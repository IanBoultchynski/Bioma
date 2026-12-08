using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// US-12 &amp; US-64 : complète les fiches des espèces avec de vraies données scientifiques, sans clé d'API.
/// - US-64 : description biologique tirée du résumé de l'article Wikipédia en français
/// - US-12 : poids moyen réel (propriété « masse » P2067 de Wikidata, convertie en kg)
/// - US-12 : milieu de vie réel (marin, eau douce, terrestre) d'après les profils d'espèce de GBIF,
///           complété par le biome principal déjà calculé par Bioma
///
/// Une espèce est considérée comme traitée dès que sa colonne HabitatDescription est remplie.
/// Les hybrides du Laboratoire sont ignorés : ils ont déjà leurs propres textes.
/// </summary>
public class SpeciesScienceEnricher
{
    private const int MaxDescriptionLength = 700;

    private readonly BiomaDbContext _db;
    private readonly HttpClient _http;

    public SpeciesScienceEnricher(HttpClient http, BiomaDbContext db)
    {
        _http = http;
        _db = db;
    }

    /// <summary>
    /// Traite jusqu'à maxSpecies espèces qui n'ont pas encore leurs données scientifiques.
    /// Renvoie le nombre d'espèces complétées.
    /// </summary>
    public async Task<int> EnrichMissingAsync(int maxSpecies = 10, CancellationToken ct = default)
    {
        var pending = await _db.Cards
            .Where(c => !c.IsHybrid &&
                        c.SourceApi != "Laboratoire" &&
                        (c.HabitatDescription == null || c.HabitatDescription == ""))
            .Take(maxSpecies)
            .ToListAsync(ct);

        int enriched = 0;
        foreach (var species in pending)
        {
            if (await EnrichAsync(species, ct))
            {
                await _db.SaveChangesAsync(ct);
                enriched++;
            }
        }

        return enriched;
    }

    /// <summary>
    /// Remplit description, poids et habitat d'une espèce. Renvoie false si aucune source n'a répondu
    /// (pas de réseau par exemple) : l'espèce sera alors retentée plus tard.
    /// </summary>
    public async Task<bool> EnrichAsync(SpeciesCard species, CancellationToken ct = default)
    {
        // Wikipédia : d'abord le nom scientifique (redirigé vers l'article), sinon le nom commun
        var description = await FetchWikipediaSummaryAsync(species.ScientificName, ct);
        if (description.Value is null)
        {
            var byCommonName = await FetchWikipediaSummaryAsync(species.CommonName, ct);
            description = new(description.Answered || byCommonName.Answered, byCommonName.Value);
        }

        var massKg = await FetchWikidataMassKgAsync(species.ScientificName, ct);
        var habitats = await FetchGbifHabitatsAsync(species.ScientificName, ct);

        bool anySourceAnswered = description.Answered || massKg.Answered || habitats.Answered;
        if (!anySourceAnswered)
        {
            return false;
        }

        // US-64 : description biologique véridique
        if (!string.IsNullOrWhiteSpace(description.Value))
        {
            species.BiologicalDescription = $"{description.Value} (Source : Wikipédia)";
        }

        // US-12 : poids moyen réel, appliqué aussi aux cartes déjà possédées par les joueurs
        if (massKg.Value is double kg)
        {
            species.AverageWeightKg = kg;

            var ownedCards = await _db.PlayerCards
                .Where(pc => pc.SpeciesCardId == species.Id)
                .ToListAsync(ct);

            foreach (var card in ownedCards)
            {
                card.WeightKg = kg;
            }
        }

        // US-12 : habitat réel
        species.HabitatDescription = BuildHabitatDescription(habitats.Value ?? new List<string>(), species.Biome, massKg.Value is not null);

        return true;
    }

    // ========================================================================
    // SOURCES
    // ========================================================================

    private sealed record SourceResult<T>(bool Answered, T? Value);

    /// <summary>Résumé de l'article Wikipédia (en français) correspondant au titre donné.</summary>
    private async Task<SourceResult<string>> FetchWikipediaSummaryAsync(string? title, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return new(false, null);
        }

        try
        {
            var url = $"https://fr.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(title.Trim().Replace(' ', '_'))}";
            using var response = await _http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                // La source a répondu, mais l'article n'existe pas
                return new(true, null);
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            return new(true, ParseWikipediaSummary(json));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(false, null);
        }
    }

    /// <summary>Masse moyenne en kilogrammes, d'après Wikidata (valeurs normalisées dans l'unité SI).</summary>
    private async Task<SourceResult<double?>> FetchWikidataMassKgAsync(string scientificName, CancellationToken ct)
    {
        var safeName = SanitizeScientificName(scientificName);
        if (safeName is null)
        {
            return new(false, null);
        }

        try
        {
            var query = $$"""
                SELECT ?kg WHERE {
                  ?taxon wdt:P225 "{{safeName}}" .
                  ?taxon p:P2067/psn:P2067/wikibase:quantityAmount ?kg .
                } LIMIT 20
                """;

            var url = $"https://query.wikidata.org/sparql?format=json&query={Uri.EscapeDataString(query)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/sparql-results+json");

            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new(true, null);
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            return new(true, ParseWikidataMassKg(json));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(false, null);
        }
    }

    /// <summary>Milieux de vie (marin, eau douce, terrestre) indiqués par les profils d'espèce de GBIF.</summary>
    private async Task<SourceResult<List<string>>> FetchGbifHabitatsAsync(string scientificName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(scientificName))
        {
            return new(false, null);
        }

        try
        {
            using var match = await _http.GetAsync($"https://api.gbif.org/v1/species/match?name={Uri.EscapeDataString(scientificName.Trim())}", ct);
            if (!match.IsSuccessStatusCode)
            {
                return new(true, null);
            }

            using var matchDoc = JsonDocument.Parse(await match.Content.ReadAsStringAsync(ct));
            if (!matchDoc.RootElement.TryGetProperty("usageKey", out var keyProp) || keyProp.ValueKind != JsonValueKind.Number)
            {
                return new(true, null);
            }

            using var profiles = await _http.GetAsync($"https://api.gbif.org/v1/species/{keyProp.GetInt64()}/speciesProfiles", ct);
            if (!profiles.IsSuccessStatusCode)
            {
                return new(true, null);
            }

            return new(true, ParseGbifHabitats(await profiles.Content.ReadAsStringAsync(ct)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(false, null);
        }
    }

    // ========================================================================
    // LECTURE DES RÉPONSES (méthodes pures, testées unitairement)
    // ========================================================================

    /// <summary>Extrait le résumé d'une réponse de l'API Wikipédia, en ignorant les pages d'homonymie.</summary>
    public static string? ParseWikipediaSummary(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("type", out var type) && type.GetString() == "disambiguation")
        {
            return null;
        }

        if (!root.TryGetProperty("extract", out var extractProp))
        {
            return null;
        }

        var extract = extractProp.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(extract))
        {
            return null;
        }

        return TruncateAtSentence(extract, MaxDescriptionLength);
    }

    /// <summary>
    /// Moyenne des masses trouvées sur Wikidata (souvent une valeur pour le mâle et une pour la femelle).
    /// Les valeurs aberrantes sont ignorées.
    /// </summary>
    public static double? ParseWikidataMassKg(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) ||
            !results.TryGetProperty("bindings", out var bindings) ||
            bindings.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var masses = new List<double>();
        foreach (var binding in bindings.EnumerateArray())
        {
            if (binding.TryGetProperty("kg", out var kg) &&
                kg.TryGetProperty("value", out var value) &&
                double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mass) &&
                mass > 0.0001 && mass < 200_000)
            {
                masses.Add(mass);
            }
        }

        if (masses.Count == 0)
        {
            return null;
        }

        double average = masses.Average();
        return Math.Round(average, average < 1 ? 3 : 1);
    }

    /// <summary>Milieux de vie signalés comme vrais dans au moins un profil d'espèce GBIF.</summary>
    public static List<string> ParseGbifHabitats(string json)
    {
        using var doc = JsonDocument.Parse(json);
        bool marine = false, freshwater = false, terrestrial = false;

        if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var profile in results.EnumerateArray())
            {
                marine |= IsTrue(profile, "marine");
                freshwater |= IsTrue(profile, "freshwater");
                terrestrial |= IsTrue(profile, "terrestrial");
            }
        }

        var habitats = new List<string>();
        if (terrestrial) habitats.Add("terrestre");
        if (freshwater) habitats.Add("eau douce");
        if (marine) habitats.Add("marin");
        return habitats;
    }

    /// <summary>Texte d'habitat affiché sur la fiche de la carte.</summary>
    public static string BuildHabitatDescription(IReadOnlyList<string> habitats, BiomeType biome, bool hasRealWeight)
    {
        var biomeLabel = Showcase3DService.GetBiomeLabel(biome);
        var sources = new List<string>();
        string text;

        if (habitats.Count > 0)
        {
            string milieux = habitats.Count == 1
                ? habitats[0]
                : string.Join(", ", habitats.Take(habitats.Count - 1)) + " et " + habitats[^1];
            text = $"Milieu de vie : {milieux}. Biome principal : {biomeLabel}.";
            sources.Add("GBIF");
        }
        else
        {
            text = $"Biome principal : {biomeLabel}.";
        }

        if (hasRealWeight)
        {
            sources.Add("Wikidata pour le poids");
        }

        return sources.Count > 0 ? $"{text} (Sources : {string.Join(", ", sources)})" : text;
    }

    private static bool IsTrue(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Un nom scientifique ne contient que des lettres, des espaces, des tirets et des points.</summary>
    private static string? SanitizeScientificName(string? name)
    {
        var trimmed = name?.Trim();
        return !string.IsNullOrEmpty(trimmed) && Regex.IsMatch(trimmed, @"^[A-Za-z][A-Za-z .\-]{1,120}$")
            ? trimmed
            : null;
    }

    private static string TruncateAtSentence(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = text[..maxLength];
        int lastPeriod = cut.LastIndexOf(". ", StringComparison.Ordinal);
        return lastPeriod > maxLength / 2 ? cut[..(lastPeriod + 1)] : cut.TrimEnd() + "…";
    }
}