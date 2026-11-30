using System.Text.Json;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 4 : Quiz Chronométré (US-22 à US-26).
/// - US-22 : Questions de biologie générées aléatoirement et exclusivement à partir des cartes du catalogue Bioma
/// - US-23 : Chronométrage strict et équitable côté serveur (12 secondes par question)
/// - US-24 : Validation instantanée de la réponse avec explication scientifique détaillée
/// - US-25 : Gain de monnaie virtuelle (crédits) et d'XP en cas de bonne réponse dans les temps
/// - US-26 : Récompense perdue (0 crédit, 0 XP) et signalement d'erreur en cas de dépassement du temps imparti
/// - Quota quotidien : 1 session de 3 questions aléatoires par jour
/// </summary>
public class QuizService : IQuizService
{
    public const int DailyMaxQuestions = 3;
    public const int DefaultTimeLimitSeconds = 12;

    private sealed record Ticket(QuizQuestionViewDto View, BiologyQuizQuestion QuestionEntity);
    private readonly TimeProvider _clock;
    private static string ActiveKey(Guid playerId) => $"quiz/{playerId}";

    private static DateTimeOffset StartedAt(Ticket ticket) =>
        ticket.View.DeadlineUtc.AddSeconds(-ticket.View.TimeLimitSeconds);

    private async Task<Ticket?> ReadActiveAsync(Guid playerId, CancellationToken ct)
    {
        var key = ActiveKey(playerId);
        var payload = await _db.PlayerOperations.AsNoTracking().Where(o => o.Id == key)
            .Select(o => o.Payload).SingleOrDefaultAsync(ct);
        return payload == null ? null : JsonSerializer.Deserialize<Ticket>(payload);
    }

    private readonly BiomaDbContext _db;
    private readonly Random _rng;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public QuizService(BiomaDbContext db) : this(db, Random.Shared)
    {
    }

    public QuizService(BiomaDbContext db, Random rng, TimeProvider? clock = null)
    {
        _db = db;
        _rng = rng;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<QuizDailyStatusDto> GetDailyStatusAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await GetDailyStatusCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<QuizDailyStatusDto> GetDailyStatusCoreAsync(Guid playerId, CancellationToken ct)
    {
        var todayStartUtc = new DateTimeOffset(_clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var tomorrowStartUtc = todayStartUtc.AddDays(1);
        var remaining = tomorrowStartUtc - _clock.GetUtcNow();

        var attempts = await _db.QuizAttempts
            .AsNoTracking()
            .Include(a => a.Question)
            .Where(a => a.PlayerId == playerId)
            .OrderByDescending(a => a.AnsweredAt)
            .Take(15)
            .ToListAsync(ct);

        var todayAttempts = attempts
            .Where(a => a.AnsweredAt >= todayStartUtc)
            .ToList();

        int answeredToday = todayAttempts.Count;
        bool canPlayToday = answeredToday < DailyMaxQuestions;
        int correctToday = todayAttempts.Count(a => a.IsCorrect);
        int currencyToday = todayAttempts.Sum(a => a.EarnedCurrency);
        int xpToday = todayAttempts.Sum(a => a.EarnedXp);

        string countdownText = $"{(int)remaining.TotalHours:D2}h {remaining.Minutes:D2}m";

        var historyDtos = attempts
            .Take(6)
            .Select(a => new QuizHistoryItemDto(
                a.Id,
                a.Question?.QuestionText ?? "Question biologique sur le catalogue",
                a.IsCorrect,
                a.IsTimeOut,
                Math.Round(a.ElapsedSeconds, 1),
                a.EarnedCurrency,
                a.EarnedXp,
                a.AnsweredAt))
            .ToList();

        var active = await ReadActiveAsync(playerId, ct);
        return new QuizDailyStatusDto(
            canPlayToday,
            answeredToday,
            DailyMaxQuestions,
            correctToday,
            currencyToday,
            xpToday,
            countdownText,
            historyDtos,
            active != null && StartedAt(active) >= todayStartUtc
        );
    }

    public async Task<QuizQuestionViewDto?> StartRandomCatalogueQuestionAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var transaction = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var key = ActiveKey(playerId);
            var active = await _db.PlayerOperations.FindAsync([key], ct);
            if (active != null)
            {
                var previous = JsonSerializer.Deserialize<Ticket>(active.Payload)!;
                if (StartedAt(previous).UtcDateTime.Date == _clock.GetUtcNow().UtcDateTime.Date)
                    return previous.View;
            }
            var status = await GetDailyStatusCoreAsync(playerId, ct);
            if (!status.CanPlayToday)
            {
                return null;
            }

            // Récupère exclusivement les cartes du catalogue du jeu (dédoublonnées par nom scientifique)
            var rawCards = await _db.Cards
                .AsNoTracking()
                .Where(c => !c.IsHybrid)
                .ToListAsync(ct);

            var catalogue = rawCards
                .GroupBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(x => x.CreatedAt).First())
                .ToList();

            if (catalogue.Count == 0)
            {
                return null;
            }

            var previousQuestions = status.RecentAttempts.Where(a => a.AnsweredAt.UtcDateTime.Date == _clock.GetUtcNow().UtcDateTime.Date)
                .Select(a => a.QuestionText).ToList();
            var remaining = catalogue.Where(c => !previousQuestions.Any(q => q.Contains(c.ScientificName) || q.Contains(c.CommonName))).ToList();
            var candidates = remaining.Count > 0 ? remaining : catalogue;
            var target = candidates[_rng.Next(candidates.Count)];

            var (category, questionEntity, choices) = BuildRandomQuestionFromCatalogue(target, catalogue);

            var sessionToken = Guid.NewGuid();
            var view = new QuizQuestionViewDto(
                sessionToken,
                questionEntity.Id,
                target.Id,
                target.ImageUrl,
                target.Rarity,
                GachaService.RarityLabel(target.Rarity),
                category,
                questionEntity.QuestionText,
                choices,
                questionEntity.TimeLimitSeconds,
                questionEntity.RewardCurrency,
                questionEntity.RewardXp,
                status.QuestionsAnsweredToday + 1,
                DailyMaxQuestions,
                _clock.GetUtcNow().AddSeconds(DefaultTimeLimitSeconds)
            );
            var payload = JsonSerializer.Serialize(new Ticket(view, questionEntity));
            if (active == null) _db.PlayerOperations.Add(new() { Id = key, Payload = payload });
            else active.Payload = payload;
            await _db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return view;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<QuizAnswerResultDto> SubmitAnswerAsync(SubmitQuizAnswerDto request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var submitted = _clock.GetUtcNow();
            await using var transaction = await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct);
            var receiptKey = $"answer/{request.PlayerId}/{request.QuestionId}/{request.SessionToken}";
            var receipt = await _db.PlayerOperations.FindAsync([receiptKey], ct);
            if (receipt != null) return JsonSerializer.Deserialize<QuizAnswerResultDto>(receipt.Payload)!;
            var active = await _db.PlayerOperations.FindAsync([ActiveKey(request.PlayerId)], ct);
            var ticket = active == null ? null : JsonSerializer.Deserialize<Ticket>(active.Payload);
            var player = await _db.Players
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);

            if (ticket == null || ticket.View.SessionToken != request.SessionToken || ticket.View.QuestionId != request.QuestionId || player is null || request.SelectedChoiceIndex is < -1 or > 3)
            {
                return new QuizAnswerResultDto(
                    false,
                    false,
                    request.SelectedChoiceIndex,
                    0,
                    0,
                    DefaultTimeLimitSeconds,
                    0,
                    0,
                    player?.VirtualCurrency ?? 0,
                    player?.ExperiencePoints ?? 0,
                    player?.Level ?? 1,
                    "Session de question expirée ou déjà validée",
                    "Veuillez lancer la question suivante.",
                    null
                );
            }

            _db.PlayerOperations.Remove(active!);
            double rawElapsed = Math.Max(0, DefaultTimeLimitSeconds + (submitted - ticket.View.DeadlineUtc).TotalSeconds);
            double elapsedSeconds = Math.Round(rawElapsed, 1);
            int limit = ticket.QuestionEntity.TimeLimitSeconds;

            // Le serveur utilise la même échéance que le compte à rebours.
            bool isTimeOut = request.SelectedChoiceIndex < 0 || submitted >= ticket.View.DeadlineUtc;
            bool isCorrect = !isTimeOut && request.SelectedChoiceIndex == ticket.QuestionEntity.CorrectChoiceIndex;

            int earnedCurrency = isCorrect ? ticket.QuestionEntity.RewardCurrency : 0;
            int earnedXp = isCorrect ? ticket.QuestionEntity.RewardXp : 0;

            // Enregistre la question générée et la tentative dans Supabase PostgreSQL
            _db.QuizQuestions.Add(ticket.QuestionEntity);

            var attempt = new QuizAttemptRecord
            {
                Id = Guid.NewGuid(),
                PlayerId = player.Id,
                QuestionId = ticket.QuestionEntity.Id,
                SelectedChoiceIndex = request.SelectedChoiceIndex,
                ElapsedSeconds = Math.Min(elapsedSeconds, limit + 5.0),
                IsTimeOut = isTimeOut,
                IsCorrect = isCorrect,
                EarnedCurrency = earnedCurrency,
                EarnedXp = earnedXp,
                // Attribute a question spanning midnight to the UTC day that reserved its slot.
                AnsweredAt = submitted.UtcDateTime.Date == StartedAt(ticket).UtcDateTime.Date
                    ? submitted : StartedAt(ticket)
            };
            _db.QuizAttempts.Add(attempt);

            if (isCorrect)
            {
                player.VirtualCurrency += earnedCurrency;
                player.ExperiencePoints += earnedXp;
                player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));

                // Les cartes équipées dans le Deck actif gagnent aussi de l'expérience biologique
                foreach (var deckCard in player.InventoryCards.Where(c => c.IsInActiveDeck))
                {
                    deckCard.ExperiencePoints += 15;
                    if (deckCard.ExperiencePoints >= 100 && deckCard.Stage == LifeStage.Juvenile)
                    {
                        deckCard.Stage = LifeStage.Adulte;
                        deckCard.Level += 1;
                        deckCard.CurrentAttack += 6;
                        deckCard.CurrentDefense += 5;
                    }
                }
            }

            player.LastCloudSyncAt = _clock.GetUtcNow();
            await _db.SaveChangesAsync(ct);

            var subjectCard = await _db.Cards
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == ticket.View.SpeciesCardId, ct);

            CardDto? cardDto = null;
            if (subjectCard is not null)
            {
                long occ = subjectCard.ObservationCount ?? GachaService.GetEstimatedNaturalOccurrences(subjectCard.ScientificName, subjectCard.Rarity);
                cardDto = new CardDto(
                    subjectCard.Id,
                    subjectCard.CommonName,
                    subjectCard.ScientificName,
                    subjectCard.Family,
                    subjectCard.SourceApi,
                    subjectCard.ImageUrl,
                    "Catalogue Bioma",
                    subjectCard.CountryOrPlace,
                    subjectCard.ObservedDate,
                    subjectCard.Rarity,
                    GachaService.RarityLabel(subjectCard.Rarity),
                    occ,
                    GachaService.DropRateForRarity(subjectCard.Rarity),
                    subjectCard.BaseAttack,
                    subjectCard.BaseDefense,
                    subjectCard.BaseSpeed,
                    ObservationSource: subjectCard.ObservationSource ?? "Estimation"
                );
            }

            string statusTitle = isTimeOut
                ? $"Temps dépassé ({elapsedSeconds:F1}s / {limit}s) — Récompense perdue"
                : isCorrect
                    ? $"Bonne réponse en {elapsedSeconds:F1}s (+{earnedCurrency} crédits, +{earnedXp} XP)"
                    : "Mauvaise réponse — Aucune récompense obtenue";

            var result = new QuizAnswerResultDto(
                isCorrect,
                isTimeOut,
                request.SelectedChoiceIndex,
                ticket.QuestionEntity.CorrectChoiceIndex,
                elapsedSeconds,
                limit,
                earnedCurrency,
                earnedXp,
                player.VirtualCurrency,
                player.ExperiencePoints,
                player.Level,
                statusTitle,
                ticket.QuestionEntity.ScientificExplanation,
                cardDto
            );
            _db.PlayerOperations.Add(new() { Id = receiptKey, Payload = JsonSerializer.Serialize(result) });
            await _db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetDemoAsync(Guid playerId, CancellationToken ct = default)
    {
        if (!BiomaDbSeeder.IsDemoPlayer(playerId) || !_db.Database.IsSqlite()
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BIOMA_DEMO_PASSWORD")))
            throw new UnauthorizedAccessException();

        await _gate.WaitAsync(ct);
        try
        {
            await using var transaction = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var today = new DateTimeOffset(_clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
            await _db.QuizAttempts.Where(a => a.PlayerId == playerId && a.AnsweredAt >= today).ExecuteDeleteAsync(ct);
            var key = ActiveKey(playerId);
            await _db.PlayerOperations.Where(o => o.Id == key).ExecuteDeleteAsync(ct);
            await transaction!.CommitAsync(ct);
        }
        finally { _gate.Release(); }
    }

    private (string Category, BiologyQuizQuestion QuestionEntity, List<string> Choices) BuildRandomQuestionFromCatalogue(
        SpeciesCard target,
        List<SpeciesCard> catalogue)
    {
        long targetOccurrences = target.ObservationCount ?? GachaService.GetEstimatedNaturalOccurrences(target.ScientificName, target.Rarity);
        string rarityLabel = GachaService.RarityLabel(target.Rarity);
        double dropRate = GachaService.DropRateForRarity(target.Rarity);

        var (rewardCurrency, rewardXp) = target.Rarity switch
        {
            CardRarity.Legendaire => (150, 80),
            CardRarity.Rare       => (110, 55),
            CardRarity.PeuCommune => (80, 40),
            _                     => (60, 30)
        };

        var distractors = catalogue
            .Where(c => !c.ScientificName.Equals(target.ScientificName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(_ => _rng.Next())
            .Take(3)
            .ToList();

        // Choisit aléatoirement le type de question parmi 3 variantes basées sur les cartes du catalogue
        int mode = _rng.Next(3);
        if (mode == 1 && distractors.Select(c => c.CommonName).Append(target.CommonName).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 4)
            mode = 0;

        string category;
        string questionText;
        string correctText;
        List<string> options;

        if (mode == 0)
        {
            category = "Taxonomie & Nom Scientifique";
            questionText = $"Quel est le nom scientifique exact de l'espèce « {target.CommonName} » présente dans le catalogue Bioma ?";
            correctText = target.ScientificName;
            options = new List<string> { correctText };
            options.AddRange(distractors.Select(d => d.ScientificName));
            if (options.Count < 4)
                options = options.Concat(["Vulpes vulpes", "Lutra lutra", "Anas platyrhynchos", "Panthera leo"])
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        }
        else if (mode == 1)
        {
            category = "Identification Visuelle du Catalogue";
            questionText = $"Quelle espèce du catalogue Bioma correspond à cette photographie et au taxon « {target.ScientificName} » ?";
            correctText = target.CommonName;
            options = new List<string> { correctText };
            options.AddRange(distractors.Select(d => d.CommonName));
        }
        else
        {
            category = "Biologie & Rareté dans la Nature";
            questionText = $"Avec environ {targetOccurrences:N0} observations ({target.ObservationSource ?? "Estimation"}), quel est le niveau de rareté de « {target.CommonName} » ({target.ScientificName}) dans Bioma ?";
            correctText = rarityLabel;
            options = new List<string> { "Commune", "Peu commune", "Rare", "Légendaire" };
        }

        // Mélange aléatoire des 4 choix (sauf pour l'ordre des raretés où l'on peut aussi mélanger ou garder les 4 choix distincts)
        var shuffled = options
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(_ => _rng.Next())
            .ToList();

        int correctIndex = shuffled.FindIndex(c => c.Equals(correctText, StringComparison.OrdinalIgnoreCase));
        if (correctIndex < 0)
        {
            shuffled[0] = correctText;
            correctIndex = 0;
        }

        string explanation = $"{target.CommonName} ({target.ScientificName}) appartient au groupe {target.Family}. " +
                             $"Dans la nature, cette espèce compte environ {targetOccurrences:N0} observations ({target.ObservationSource ?? "Estimation"}), " +
                             $"ce qui la classe au rang « {rarityLabel} » ({dropRate} % au tirage) avec ATK {target.BaseAttack} / DEF {target.BaseDefense} / SPD {target.BaseSpeed}.";

        var questionEntity = new BiologyQuizQuestion
        {
            Id = Guid.NewGuid(),
            QuestionText = questionText,
            ChoiceA = shuffled[0],
            ChoiceB = shuffled[1],
            ChoiceC = shuffled[2],
            ChoiceD = shuffled[3],
            CorrectChoiceIndex = correctIndex,
            ScientificExplanation = explanation,
            TimeLimitSeconds = DefaultTimeLimitSeconds,
            RewardCurrency = rewardCurrency,
            RewardXp = rewardXp
        };

        return (category, questionEntity, shuffled);
    }
}
