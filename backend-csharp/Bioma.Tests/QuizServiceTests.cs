using System.Text.Json;
using Bioma.Application.DTOs;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public class QuizServiceTests
{
    private static readonly Guid IanId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 14, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (QuizService Service, BiomaDbContext Db, FixedClock Clock) Create(string dbName, int seed = 7)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db, demo: true, syncCatalogue: false).GetAwaiter().GetResult();

        var clock = new FixedClock();
        return (new QuizService(db, new Random(seed), clock), db, clock);
    }

    [Fact]
    public void CuratedAnimalBank_CoversStarterSpecies_WithValidDistinctChoices()
    {
        string[] keySpecies =
        [
            "Vulpes vulpes", "Panthera leo", "Haliaeetus leucocephalus", "Castor fiber",
            "Ursus maritimus", "Tursiops truncatus", "Aptenodytes forsteri", "Camelus dromedarius"
        ];

        foreach (var sci in keySpecies)
        {
            var prompts = AnimalQuizBank.GetCuratedPrompts(sci);
            Assert.NotEmpty(prompts);

            foreach (var p in prompts)
            {
                Assert.False(string.IsNullOrWhiteSpace(p.Category));
                Assert.False(string.IsNullOrWhiteSpace(p.QuestionText));
                Assert.False(string.IsNullOrWhiteSpace(p.CorrectAnswer));
                Assert.False(string.IsNullOrWhiteSpace(p.ScientificExplanation));
                Assert.True(p.Distractors.Count >= 3);
                Assert.DoesNotContain(p.CorrectAnswer, p.Distractors, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task StartRandomCatalogueQuestion_GeneratesAnimalFocusedQuestions_AndAvoidsDailyRepeats()
    {
        var (quiz, db, _) = Create(nameof(StartRandomCatalogueQuestion_GeneratesAnimalFocusedQuestions_AndAvoidsDailyRepeats), seed: 12);

        var seenQuestions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < QuizService.DailyMaxQuestions; i++)
        {
            var q = await quiz.StartRandomCatalogueQuestionAsync(IanId);
            Assert.NotNull(q);
            Assert.Equal(4, q!.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.DoesNotContain("niveau de rareté", q.QuestionText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("au tirage", q.QuestionText, StringComparison.OrdinalIgnoreCase);
            Assert.True(seenQuestions.Add(q.QuestionText));

            var op = await db.PlayerOperations.AsNoTracking().SingleAsync(o => o.Id == $"quiz/{IanId}");
            using var doc = JsonDocument.Parse(op.Payload);
            int correctIdx = doc.RootElement.GetProperty("QuestionEntity").GetProperty("CorrectChoiceIndex").GetInt32();

            var result = await quiz.SubmitAnswerAsync(new SubmitQuizAnswerDto(IanId, q.SessionToken, q.QuestionId, correctIdx));
            Assert.True(result.IsCorrect);
            Assert.False(string.IsNullOrWhiteSpace(result.ScientificExplanation));
            Assert.True(result.EarnedCurrency > 0);
        }

        Assert.Null(await quiz.StartRandomCatalogueQuestionAsync(IanId));
    }

    [Fact]
    public void DynamicPrompts_WorkForCustomGbifOrInaturalistSpecies()
    {
        var custom = new SpeciesCard
        {
            CommonName = "Narval",
            ScientificName = "Monodon monoceros",
            Family = "Monodontidae",
            Biome = BiomeType.MilieuMarin,
            AverageWeightKg = 1200,
            HabitatDescription = "Eaux arctiques profondes et lisières de banquise.",
            BiologicalDescription = "Cétacé doté d'une longue défense spiralée correspondant à une canine gauche hypertrophiée."
        };

        var catalogue = new List<SpeciesCard>
        {
            custom,
            new() { CommonName = "Renard roux", ScientificName = "Vulpes vulpes", Family = "Canidae", Biome = BiomeType.Taiga },
            new() { CommonName = "Lion d'Afrique", ScientificName = "Panthera leo", Family = "Felidae", Biome = BiomeType.Savane },
            new() { CommonName = "Loutre d'Europe", ScientificName = "Lutra lutra", Family = "Mustelidae", Biome = BiomeType.EauDouce }
        };

        var prompts = AnimalQuizBank.BuildDynamicAnimalPrompts(custom, catalogue);

        Assert.Contains(prompts, p => p.Category == "Habitat & Biome Naturel" && p.CorrectAnswer == Showcase3DService.GetBiomeLabel(BiomeType.MilieuMarin));
        Assert.Contains(prompts, p => p.Category == "Classification Zoologique" && p.CorrectAnswer == "Monodontidae");
        Assert.Contains(prompts, p => p.Category == "Morphologie & Gabarit" && p.CorrectAnswer == AnimalQuizBank.FormatWeight(1200));
        Assert.Contains(prompts, p => p.Category == "Biologie & Identification" && p.CorrectAnswer == "Narval");
    }

    [Fact]
    public void DynamicPrompts_InaturalistSpecies_UsesClassLabelAndMasksSpoilerInClue()
    {
        var fennec = new SpeciesCard
        {
            CommonName = "Fennec",
            ScientificName = "Vulpes zerda",
            Family = "Mammalia",
            Biome = BiomeType.Desert,
            AverageWeightKg = 1.5,
            BiologicalDescription = "Le Fennec (Vulpes zerda) est un petit canidé nocturne du Sahara doté de très grandes oreilles thermorégulatrices."
        };

        var catalogue = new List<SpeciesCard>
        {
            fennec,
            new() { CommonName = "Renard roux", ScientificName = "Vulpes vulpes", Family = "Mammalia", Biome = BiomeType.Taiga },
            new() { CommonName = "Aigle royal", ScientificName = "Aquila chrysaetos", Family = "Aves", Biome = BiomeType.Montagne },
            new() { CommonName = "Dragon de Komodo", ScientificName = "Varanus komodoensis", Family = "Reptilia", Biome = BiomeType.Savane }
        };

        var prompts = AnimalQuizBank.BuildDynamicAnimalPrompts(fennec, catalogue);

        var classPrompt = Assert.Single(prompts, p => p.Category == "Classification Zoologique");
        Assert.Contains("classe zoologique", classPrompt.QuestionText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Mammifères (Mammalia)", classPrompt.CorrectAnswer);

        var idPrompt = Assert.Single(prompts, p => p.Category == "Biologie & Identification");
        Assert.DoesNotContain("Fennec", idPrompt.QuestionText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Vulpes zerda", idPrompt.QuestionText, StringComparison.OrdinalIgnoreCase);
    }
}
