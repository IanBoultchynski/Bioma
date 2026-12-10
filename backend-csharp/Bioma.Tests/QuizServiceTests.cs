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
}
