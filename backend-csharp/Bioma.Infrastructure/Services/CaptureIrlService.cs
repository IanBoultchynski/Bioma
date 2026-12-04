using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 2 : Capture IRL, Reconnaissance TukeCS/animal-classifier, Récompense Doublon &amp; File Hors-Ligne (US-07 à US-15).
/// </summary>
public sealed class CaptureIrlService : ICaptureIrlService
{
    private readonly BiomaDbContext _db;
    private readonly IPythonAiClient _aiClient;
    private readonly IUserProfileService _userService;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CaptureIrlService(
        BiomaDbContext db,
        IPythonAiClient aiClient,
        IUserProfileService userService,
        TimeProvider? clock = null)
    {
        _db = db;
        _aiClient = aiClient;
        _userService = userService;
        _clock = clock ?? TimeProvider.System;
    }

    private sealed record CaptureReceipt(
        bool Success,
        string Status,
        string Message,
        double Confidence,
        double AmbiguityMargin,
        string DetectedBiome,
        string DetectedBiomeLabel,
        bool IsDuplicate,
        int BonusCurrencyAwarded,
        int BonusXpAwarded,
        Guid? PlayerCardId,
        List<CaptureCandidateDto> Candidates,
        string? ClientRequestId,
        string ClassifierBackend = ""
    );

    public async Task<CapturePhotoResultDto> IdentifyAndCaptureAsync(CapturePhotoRequestDto request, CancellationToken ct = default)
    {
        string? clientReqId = string.IsNullOrWhiteSpace(request.ClientRequestId)
            ? null
            : request.ClientRequestId.Trim();
        string? opId = clientReqId is not null
            ? $"capture/{request.PlayerId}/{clientReqId}"
            : null;

        // 1. Vérification rapide d'idempotence (évite de relancer l'IA si déjà synchronisé en hors-ligne US-15)
        if (opId is not null)
        {
            await _gate.WaitAsync(ct);
            try
            {
                var fastCached = await PlayerTransactions.TryGetReceiptAsync<CaptureReceipt>(_db, opId, ct);
                if (fastCached is not null)
                {
                    return await HydrateReceiptAsync(request.PlayerId, fastCached, ct);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        // 2. Appel Vision / TukeCS animal-classifier hors transaction SQL
        var aiResult = await _aiClient.IdentifyAnimalAsync(
            request.ImageBase64,
            request.Latitude,
            request.Longitude,
            request.HintAnimal,
            ct);

        var biomeEnum = Enum.TryParse<BiomeType>(aiResult.DetectedBiome, ignoreCase: true, out var parsedBiome)
            ? parsedBiome
            : BiomeType.ForetTemperee;
        string biomeLabel = Showcase3DService.GetBiomeLabel(biomeEnum);

        // 3. Transaction verrouillée sur le joueur : garantit l'unicité de clientRequestId et évite le double octroi de doublons (US-14 / US-15)
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, request.PlayerId, ct);

            if (opId is not null)
            {
                var cached = await PlayerTransactions.TryGetReceiptAsync<CaptureReceipt>(_db, opId, ct);
                if (cached is not null)
                {
                    return await HydrateReceiptAsync(request.PlayerId, cached, ct);
                }
            }

            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == request.PlayerId, ct);
            if (player is null)
            {
                return new CapturePhotoResultDto(
                    false, "UNRECOGNIZED", "Profil joueur introuvable.", 0, 0,
                    biomeEnum.ToString(), biomeLabel, false, 0, 0, null, new(), null, clientReqId);
            }

            var now = _clock.GetUtcNow();
            bool requiresRetakeAngle = string.Equals(aiResult.Status, "RETAKE_ANGLE", StringComparison.OrdinalIgnoreCase);

            // US-10 (flou / sombre / non reconnu) & US-11 (ambiguïté d'angle entre 2 espèces)
            if (!aiResult.Success || !string.Equals(aiResult.Status, "CONFIRMED", StringComparison.OrdinalIgnoreCase))
            {
                _db.CaptureAttempts.Add(new CaptureAttempt
                {
                    PlayerId = player.Id,
                    ImagePathOrBase64 = request.ImageBase64.Length > 256 ? "inline-photo" : request.ImageBase64,
                    Latitude = request.Latitude,
                    Longitude = request.Longitude,
                    DetectedBiome = biomeEnum,
                    PredictedSpecies = aiResult.Candidates.FirstOrDefault()?.CommonName ?? "Indéterminé",
                    ConfidenceScore = aiResult.Confidence,
                    IsRecognized = false,
                    RequiresRetakeAngle = requiresRetakeAngle,
                    WasSyncedFromOfflineQueue = request.WasSyncedFromOfflineQueue,
                    ClientRequestId = clientReqId,
                    CapturedAt = now
                });

                if (opId is not null)
                {
                    PlayerTransactions.WriteReceipt(_db, opId, new CaptureReceipt(
                        false,
                        aiResult.Status,
                        aiResult.Message,
                        aiResult.Confidence,
                        aiResult.AmbiguityMargin,
                        biomeEnum.ToString(),
                        biomeLabel,
                        false,
                        0,
                        0,
                        null,
                        aiResult.Candidates,
                        clientReqId,
                        aiResult.ClassifierBackend));
                }

                await _db.SaveChangesAsync(ct);
                if (tx is not null) await tx.CommitAsync(ct);

                var currentProfile = await _userService.GetProfileWithInventoryAsync(player.Id, ct);
                return new CapturePhotoResultDto(
                    false,
                    aiResult.Status,
                    aiResult.Message,
                    aiResult.Confidence,
                    aiResult.AmbiguityMargin,
                    biomeEnum.ToString(),
                    biomeLabel,
                    false,
                    0,
                    0,
                    null,
                    aiResult.Candidates,
                    currentProfile,
                    clientReqId,
                    aiResult.ClassifierBackend);
            }

            // US-09 & US-12 : Résolution ou création de la SpeciesCard avec vraies données scientifiques
            string sciName = string.IsNullOrWhiteSpace(aiResult.ScientificName) ? "Vulpes vulpes" : aiResult.ScientificName.Trim();
            string commonName = string.IsNullOrWhiteSpace(aiResult.CommonName) ? sciName : aiResult.CommonName.Trim();
            var rarityEnum = Enum.TryParse<CardRarity>(aiResult.Rarity, ignoreCase: true, out var rParsed)
                ? rParsed
                : CardRarity.Commune;

            var species = await _db.Cards.FirstOrDefaultAsync(
                c => !c.IsHybrid && c.ScientificName.ToLower() == sciName.ToLower(), ct);

            if (species is null)
            {
                species = new SpeciesCard
                {
                    CommonName = commonName,
                    ScientificName = sciName,
                    Family = string.IsNullOrWhiteSpace(aiResult.Family) ? "Animalia" : aiResult.Family,
                    Kingdom = "Animalia",
                    SourceApi = "CaptureIRL",
                    ExternalId = $"irl-{sciName.ToLowerInvariant().Replace(' ', '-')}",
                    ImageUrl = string.IsNullOrWhiteSpace(aiResult.ImageUrl) ? PythonAiClient.BuildUniqueHybridSvg(commonName, sciName, commonName, biomeLabel, biomeEnum.ToString(), biomeEnum.ToString(), 0.9, false, sciName) : aiResult.ImageUrl,
                    Latitude = request.Latitude,
                    Longitude = request.Longitude,
                    CountryOrPlace = request.Latitude.HasValue && request.Longitude.HasValue
                        ? $"GPS ({request.Latitude:0.00}, {request.Longitude:0.00})"
                        : $"Terrain ({biomeLabel})",
                    ObservedDate = now.ToString("yyyy-MM-dd"),
                    Rarity = rarityEnum,
                    Biome = biomeEnum,
                    AverageWeightKg = aiResult.WeightKg > 0 ? aiResult.WeightKg : 10.0,
                    DangerScore = Math.Clamp(aiResult.DangerScore, 1, 100),
                    BaseAttack = Math.Max(15, aiResult.BaseAttack),
                    BaseDefense = Math.Max(15, aiResult.BaseDefense),
                    BaseSpeed = Math.Max(15, aiResult.BaseSpeed),
                    HabitatDescription = aiResult.Habitat,
                    BiologicalDescription = aiResult.Biology,
                    CreatedAt = now
                };
                _db.Cards.Add(species);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(species.BiologicalDescription) && !string.IsNullOrWhiteSpace(aiResult.Biology))
                    species.BiologicalDescription = aiResult.Biology;
                if (string.IsNullOrWhiteSpace(species.HabitatDescription) && !string.IsNullOrWhiteSpace(aiResult.Habitat))
                    species.HabitatDescription = aiResult.Habitat;
                if (aiResult.WeightKg > 0)
                    species.AverageWeightKg = aiResult.WeightKg;
            }

            // US-14 : Vérification stricte sous verrou si le joueur possède déjà cette espèce
            var existingPlayerCard = await _db.PlayerCards
                .FirstOrDefaultAsync(pc => pc.PlayerId == player.Id && pc.SpeciesCardId == species.Id, ct);

            bool isDuplicate = existingPlayerCard is not null;
            int bonusCurrency;
            int bonusXp;
            Guid targetPlayerCardId;
            string resultMessage;

            if (isDuplicate)
            {
                bonusCurrency = rarityEnum switch
                {
                    CardRarity.Legendaire => 160,
                    CardRarity.Rare => 110,
                    CardRarity.PeuCommune => 80,
                    _ => 55
                };
                bonusXp = 40;
                player.VirtualCurrency += bonusCurrency;
                player.ExperiencePoints += bonusXp;
                player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));

                bool evolved = ProgressionService.ApplyCardExperience(existingPlayerCard!, 30);
                targetPlayerCardId = existingPlayerCard!.Id;
                resultMessage = evolved
                    ? $"Doublon observé : {commonName} ! +{bonusCurrency} crédits, +{bonusXp} XP joueur et votre carte évolue au stade Adulte (US-14 & US-33) !"
                    : $"Doublon observé : {commonName} déjà dans votre collection ! Récompense d'observation : +{bonusCurrency} crédits & +{bonusXp} XP (+30 XP sur la carte, US-14).";
            }
            else
            {
                bonusCurrency = 15;
                bonusXp = 30;
                player.VirtualCurrency += bonusCurrency;
                player.ExperiencePoints += bonusXp;
                player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));

                var newCard = new PlayerCard
                {
                    PlayerId = player.Id,
                    SpeciesCardId = species.Id,
                    SpeciesCard = species,
                    CustomNickname = species.CommonName,
                    Level = 1,
                    ExperiencePoints = 0,
                    Stage = LifeStage.Juvenile,
                    State = CardState.Disponible,
                    IsInActiveDeck = false,
                    CurrentAttack = species.BaseAttack,
                    CurrentDefense = species.BaseDefense,
                    CurrentSpeed = species.BaseSpeed,
                    WeightKg = species.AverageWeightKg,
                    PolaroidFinish = GachaService.PolaroidFinishForRarity(species.Rarity),
                    ObtainedVia = "Capture",
                    AcquiredAt = now
                };
                _db.PlayerCards.Add(newCard);
                targetPlayerCardId = newCard.Id;
                resultMessage = $"Nouvelle espèce capturée : {commonName} ({sciName}) débloquée dans le biome {biomeLabel} (+{bonusCurrency} cr., +{bonusXp} XP) !";
            }

            _db.CaptureAttempts.Add(new CaptureAttempt
            {
                PlayerId = player.Id,
                ImagePathOrBase64 = request.ImageBase64.Length > 256 ? species.ImageUrl : request.ImageBase64,
                Latitude = request.Latitude,
                Longitude = request.Longitude,
                DetectedBiome = biomeEnum,
                PredictedSpecies = commonName,
                ConfidenceScore = aiResult.Confidence,
                IsRecognized = true,
                RequiresRetakeAngle = false,
                WasSyncedFromOfflineQueue = request.WasSyncedFromOfflineQueue,
                ClientRequestId = clientReqId,
                IsDuplicateReward = isDuplicate,
                BonusCurrencyAwarded = bonusCurrency,
                BonusXpAwarded = bonusXp,
                UnlockedPlayerCardId = targetPlayerCardId,
                CapturedAt = now
            });

            var receipt = new CaptureReceipt(
                true,
                "CONFIRMED",
                resultMessage,
                aiResult.Confidence,
                aiResult.AmbiguityMargin,
                biomeEnum.ToString(),
                biomeLabel,
                isDuplicate,
                bonusCurrency,
                bonusXp,
                targetPlayerCardId,
                aiResult.Candidates,
                clientReqId,
                aiResult.ClassifierBackend);

            if (opId is not null)
            {
                PlayerTransactions.WriteReceipt(_db, opId, receipt);
            }

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await HydrateReceiptAsync(player.Id, receipt, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OfflineCaptureSyncResultDto> SyncOfflineCapturesAsync(
        Guid playerId,
        List<CapturePhotoRequestDto> queuedCaptures,
        CancellationToken ct = default)
    {
        var results = new List<CapturePhotoResultDto>();
        foreach (var item in queuedCaptures ?? Enumerable.Empty<CapturePhotoRequestDto>())
        {
            var normalized = item with
            {
                PlayerId = playerId,
                WasSyncedFromOfflineQueue = true,
                ClientRequestId = string.IsNullOrWhiteSpace(item.ClientRequestId)
                    ? Guid.NewGuid().ToString("N")
                    : item.ClientRequestId
            };
            var res = await IdentifyAndCaptureAsync(normalized, ct);
            results.Add(res);
        }

        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        int confirmed = results.Count(r => r.Success);
        return new OfflineCaptureSyncResultDto(
            results.Count,
            confirmed,
            results.Count - confirmed,
            results,
            profile);
    }

    public async Task<List<CaptureHistoryItemDto>> GetCaptureHistoryAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var items = await _db.CaptureAttempts
                .AsNoTracking()
                .Where(c => c.PlayerId == playerId)
                .OrderByDescending(c => c.CapturedAt)
                .Take(15)
                .ToListAsync(ct);

            return items.Select(c => new CaptureHistoryItemDto(
                c.Id,
                c.PredictedSpecies ?? "Inconnu",
                c.ConfidenceScore,
                Showcase3DService.GetBiomeLabel(c.DetectedBiome),
                c.IsRecognized,
                c.RequiresRetakeAngle,
                c.WasSyncedFromOfflineQueue,
                c.IsDuplicateReward,
                c.BonusCurrencyAwarded,
                c.BonusXpAwarded,
                c.CapturedAt)).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CapturePhotoResultDto> HydrateReceiptAsync(Guid playerId, CaptureReceipt receipt, CancellationToken ct)
    {
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        var cardDto = receipt.PlayerCardId.HasValue
            ? profile?.Inventory.FirstOrDefault(c => c.Id == receipt.PlayerCardId.Value)
            : null;

        return new CapturePhotoResultDto(
            receipt.Success,
            receipt.Status,
            receipt.Message,
            receipt.Confidence,
            receipt.AmbiguityMargin,
            receipt.DetectedBiome,
            receipt.DetectedBiomeLabel,
            receipt.IsDuplicate,
            receipt.BonusCurrencyAwarded,
            receipt.BonusXpAwarded,
            cardDto,
            receipt.Candidates,
            profile,
            receipt.ClientRequestId,
            receipt.ClassifierBackend);
    }
}
