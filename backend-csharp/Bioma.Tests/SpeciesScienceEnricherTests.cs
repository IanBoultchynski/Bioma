using Bioma.Domain.Enums;
using Bioma.Infrastructure.Services;
using Xunit;

namespace Bioma.Tests;

/// <summary>
/// US-12 &amp; US-64 : lecture des réponses de Wikipédia, Wikidata et GBIF (sans appel réseau).
/// </summary>
public class SpeciesScienceEnricherTests
{
    [Fact]
    public void Wikipedia_ReturnsTheExtract()
    {
        const string json = """{ "type": "standard", "title": "Renard roux", "extract": "Le Renard roux est une espèce de mammifères omnivores." }""";

        Assert.Equal("Le Renard roux est une espèce de mammifères omnivores.", SpeciesScienceEnricher.ParseWikipediaSummary(json));
    }

    [Fact]
    public void Wikipedia_IgnoresDisambiguationPages()
    {
        const string json = """{ "type": "disambiguation", "extract": "Lynx peut désigner plusieurs choses." }""";

        Assert.Null(SpeciesScienceEnricher.ParseWikipediaSummary(json));
    }

    [Fact]
    public void Wikipedia_TruncatesLongTextsAtTheEndOfASentence()
    {
        var longText = string.Concat(Enumerable.Repeat("Une phrase scientifique assez longue pour le test. ", 30));
        var json = $$"""{ "type": "standard", "extract": "{{longText}}" }""";

        var summary = SpeciesScienceEnricher.ParseWikipediaSummary(json)!;

        Assert.True(summary.Length <= 700);
        Assert.EndsWith(".", summary);
    }

    [Fact]
    public void Wikidata_AveragesMaleAndFemaleMasses()
    {
        const string json = """
            { "results": { "bindings": [
                { "kg": { "type": "literal", "value": "6.5" } },
                { "kg": { "type": "literal", "value": "5.5" } }
            ] } }
            """;

        Assert.Equal(6.0, SpeciesScienceEnricher.ParseWikidataMassKg(json));
    }

    [Fact]
    public void Wikidata_ReturnsNullWithoutMass()
    {
        Assert.Null(SpeciesScienceEnricher.ParseWikidataMassKg("""{ "results": { "bindings": [] } }"""));
    }

    [Fact]
    public void Gbif_CombinesTheHabitatFlagsOfAllProfiles()
    {
        const string json = """
            { "results": [
                { "terrestrial": true, "marine": false },
                { "freshwater": true }
            ] }
            """;

        Assert.Equal(new[] { "terrestre", "eau douce" }, SpeciesScienceEnricher.ParseGbifHabitats(json));
    }

    [Fact]
    public void HabitatText_MentionsMilieuBiomeAndSources()
    {
        var text = SpeciesScienceEnricher.BuildHabitatDescription(new[] { "terrestre", "eau douce" }, BiomeType.Taiga, hasRealWeight: true);

        Assert.StartsWith("Milieu de vie : terrestre et eau douce.", text);
        Assert.Contains("GBIF", text);
        Assert.Contains("Wikidata", text);
    }

    [Fact]
    public void HabitatText_WithoutGbifData_ShowsOnlyTheBiome()
    {
        var text = SpeciesScienceEnricher.BuildHabitatDescription(Array.Empty<string>(), BiomeType.Savane, hasRealWeight: false);

        Assert.StartsWith("Biome principal :", text);
        Assert.DoesNotContain("Sources", text);
    }
}