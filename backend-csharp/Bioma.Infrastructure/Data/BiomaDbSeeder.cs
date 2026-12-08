using System.Text.Json;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Bioma.Infrastructure.Data;

/// <summary>
/// Initialise la structure relationnelle de la base de données (PostgreSQL Supabase ou SQLite)
/// et alimente dynamiquement le catalogue d'espèces en interrogeant directement l'API publique iNaturalist / GBIF
/// pour récupérer les vraies photographies d'espèces, les vrais noms vernaculaires français et le vrai nombre
/// d'observations dans la nature (US-28, US-30).
/// </summary>
public static class BiomaDbSeeder
{

    /// <summary>
    /// Liste des taxons scientifiques à synchroniser dynamiquement depuis l'API iNaturalist / GBIF.
    /// Aucune photo ni statistique n'est figée en dur : tout est résolu depuis l'API.
    /// </summary>
    public static bool IsDemoPlayer(Guid id) => id == Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")
        || id == Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static readonly string[] TargetSpeciesScientificNames =
    [
        "Vulpes vulpes",
        "Panthera leo",
        "Haliaeetus leucocephalus",
        "Sciurus vulgaris",
        "Anas platyrhynchos",
        "Erinaceus europaeus",
        "Erithacus rubecula",
        "Capreolus capreolus",
        "Meles meles",
        "Alcedo atthis",
        "Castor fiber",
        "Lutra lutra",
        "Salamandra salamandra",
        "Rupicapra rupicapra",
        "Bubo bubo",
        "Lynx lynx",
        "Canis lupus",
        "Ursus arctos",
        "Ursus maritimus",
        "Gulo gulo",
        "Panthera uncia",
        "Ailuropoda melanoleuca",
        "Lynx pardinus",
        "Pongo abelii"
    ];

    public static async Task SeedAsync(BiomaDbContext db, bool demo = false, bool syncCatalogue = true)
    {
        if (!db.Database.IsNpgsql())
        {
            await SeedCoreAsync(db, demo, syncCatalogue);
            return;
        }

        // Both hosts can start together against the same PostgreSQL database.
        await db.Database.OpenConnectionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(70521491)");
            try { await SeedCoreAsync(db, demo, syncCatalogue); }
            finally { await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(70521491)"); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task SeedCoreAsync(BiomaDbContext db, bool demo, bool syncCatalogue)
    {
        if (db.Database.IsNpgsql())
        {
            var exists = await db.Database.SqlQueryRaw<bool>(
                """SELECT EXISTS (SELECT FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'SpeciesCards') AS "Value" """).SingleAsync();
            if (!exists)
                await db.Database.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        }
        else await db.Database.EnsureCreatedAsync();

        if (db.Database.IsRelational())
        {
            await using var upgrade = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS "PlayerOperations" ("Id" text PRIMARY KEY, "Payload" text NOT NULL)""");
            if (db.Database.IsNpgsql())
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "PasswordResetTokens" (
                        "Id" uuid PRIMARY KEY,
                        "PlayerId" uuid NOT NULL REFERENCES "Players"("Id") ON DELETE CASCADE,
                        "TokenHash" varchar(128) NOT NULL,
                        "CodeHash" varchar(128) NOT NULL,
                        "CreatedAt" timestamp with time zone NOT NULL,
                        "ExpiresAt" timestamp with time zone NOT NULL,
                        "UsedAt" timestamp with time zone NULL,
                        "FailedAttempts" integer NOT NULL DEFAULT 0
                    )
                    """);
                await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasswordResetTokens_TokenHash" ON "PasswordResetTokens" ("TokenHash")""");
                await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_PlayerId_CreatedAt" ON "PasswordResetTokens" ("PlayerId", "CreatedAt")""");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "SpeciesCards" ADD COLUMN IF NOT EXISTS "ObservationCount" bigint, ADD COLUMN IF NOT EXISTS "ObservationSource" text""");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CaptureAttempts" ADD COLUMN IF NOT EXISTS "ClientRequestId" text, ADD COLUMN IF NOT EXISTS "IsDuplicateReward" boolean NOT NULL DEFAULT false, ADD COLUMN IF NOT EXISTS "BonusCurrencyAwarded" integer NOT NULL DEFAULT 0, ADD COLUMN IF NOT EXISTS "BonusXpAwarded" integer NOT NULL DEFAULT 0""");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "PlayerCards" ADD COLUMN IF NOT EXISTS "RestUntil" timestamp with time zone""");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "ExpeditionMissions" ADD COLUMN IF NOT EXISTS "SouvenirImageUrl" text""");
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "LaboratoryFusions" ADD COLUMN IF NOT EXISTS "ClipSynergyScore" double precision NOT NULL DEFAULT 0, ADD COLUMN IF NOT EXISTS "ClipCoherenceScore" double precision NOT NULL DEFAULT 0""");
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "PasswordResetTokens" (
                        "Id" TEXT PRIMARY KEY,
                        "PlayerId" TEXT NOT NULL REFERENCES "Players"("Id") ON DELETE CASCADE,
                        "TokenHash" TEXT NOT NULL,
                        "CodeHash" TEXT NOT NULL,
                        "CreatedAt" INTEGER NOT NULL,
                        "ExpiresAt" INTEGER NOT NULL,
                        "UsedAt" INTEGER NULL,
                        "FailedAttempts" INTEGER NOT NULL DEFAULT 0
                    )
                    """);
                await db.Database.ExecuteSqlRawAsync("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasswordResetTokens_TokenHash" ON "PasswordResetTokens" ("TokenHash")""");
                await db.Database.ExecuteSqlRawAsync("""CREATE INDEX IF NOT EXISTS "IX_PasswordResetTokens_PlayerId_CreatedAt" ON "PasswordResetTokens" ("PlayerId", "CreatedAt")""");
                var columns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('SpeciesCards')").ToListAsync();
                if (!columns.Contains("ObservationCount"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "SpeciesCards" ADD COLUMN "ObservationCount" INTEGER""");
                if (!columns.Contains("ObservationSource"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "SpeciesCards" ADD COLUMN "ObservationSource" TEXT""");

                var capCols = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('CaptureAttempts')").ToListAsync();
                if (!capCols.Contains("ClientRequestId"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CaptureAttempts" ADD COLUMN "ClientRequestId" TEXT""");
                if (!capCols.Contains("IsDuplicateReward"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CaptureAttempts" ADD COLUMN "IsDuplicateReward" INTEGER NOT NULL DEFAULT 0""");
                if (!capCols.Contains("BonusCurrencyAwarded"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CaptureAttempts" ADD COLUMN "BonusCurrencyAwarded" INTEGER NOT NULL DEFAULT 0""");
                if (!capCols.Contains("BonusXpAwarded"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CaptureAttempts" ADD COLUMN "BonusXpAwarded" INTEGER NOT NULL DEFAULT 0""");

                var pcCols = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('PlayerCards')").ToListAsync();
                if (!pcCols.Contains("RestUntil"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "PlayerCards" ADD COLUMN "RestUntil" INTEGER""");

                var expCols = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('ExpeditionMissions')").ToListAsync();
                if (!expCols.Contains("SouvenirImageUrl"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "ExpeditionMissions" ADD COLUMN "SouvenirImageUrl" TEXT""");

                var labCols = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('LaboratoryFusions')").ToListAsync();
                if (!labCols.Contains("ClipSynergyScore"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "LaboratoryFusions" ADD COLUMN "ClipSynergyScore" REAL NOT NULL DEFAULT 0""");
                if (!labCols.Contains("ClipCoherenceScore"))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "LaboratoryFusions" ADD COLUMN "ClipCoherenceScore" REAL NOT NULL DEFAULT 0""");
            }
            await upgrade.CommitAsync();
        }

        // 2. Socle minimal hors-ligne (uniquement les 3 espèces de départ requises si l'environnement de test n'a pas d'accès réseau)
        var fox = await EnsureStarterSpeciesAsync(
            db,
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "Renard roux",
            "Vulpes vulpes",
            "Canidae",
            CardRarity.Commune,
            220_000);

        var lion = await EnsureStarterSpeciesAsync(
            db,
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            "Lion d'Afrique",
            "Panthera leo",
            "Felidae",
            CardRarity.Rare,
            11_500);

        var eagle = await EnsureStarterSpeciesAsync(
            db,
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "Pygargue à tête blanche",
            "Haliaeetus leucocephalus",
            "Accipitridae",
            CardRarity.PeuCommune,
            65_000);

        await EnsureDefaultHotspotsAsync(db);
        await db.SaveChangesAsync();

        // 3. Synchronisation dynamique avec l'API publique iNaturalist / GBIF (uniquement sur base relationnelle réelle)
        bool isRelational = db.Database.IsRelational();
        if (isRelational && syncCatalogue)
        {
            await SyncCatalogueFromLiveApiAsync(db);
        }

        // 4. Comptes fondateurs (Ian & Arfaoumo)
        if (isRelational && !demo) return;
        var hashedPwd = UserProfileService.HashPassword(Environment.GetEnvironmentVariable("BIOMA_DEMO_PASSWORD")
            ?? Guid.NewGuid().ToString());

        var ianUser = await db.Players
            .Include(p => p.InventoryCards)
            .FirstOrDefaultAsync(p => p.Username == "Ian" || p.Email == "ian@bioma.fr");

        if (ianUser is null)
        {
            ianUser = new PlayerProfile
            {
                Id = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                Username = "Ian",
                Email = "ian@bioma.fr",
                PasswordHash = hashedPwd,
                AvatarUrl = UserProfileService.BuildDefaultAvatarSvg("Ian"),
                VirtualCurrency = 1000,
                ExperiencePoints = 250,
                Level = 2,
                Energy = 100,
                EloRating = 1100,
                TotalVictories = 5,
                TotalDefeats = 1,
                PushNotificationsEnabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                LastCloudSyncAt = DateTimeOffset.UtcNow
            };
            db.Players.Add(ianUser);
            await db.SaveChangesAsync();

            db.PlayerCards.AddRange(
                new PlayerCard
                {
                    PlayerId = ianUser.Id,
                    SpeciesCardId = fox.Id,
                    CustomNickname = fox.CommonName,
                    Level = 2,
                    ExperiencePoints = 120,
                    Stage = LifeStage.Adulte,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = fox.BaseAttack,
                    CurrentDefense = fox.BaseDefense,
                    CurrentSpeed = fox.BaseSpeed,
                    WeightKg = fox.AverageWeightKg,
                    PolaroidFinish = "Standard",
                    ObtainedVia = "Starter"
                },
                new PlayerCard
                {
                    PlayerId = ianUser.Id,
                    SpeciesCardId = lion.Id,
                    CustomNickname = lion.CommonName,
                    Level = 1,
                    ExperiencePoints = 40,
                    Stage = LifeStage.Juvenile,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = lion.BaseAttack,
                    CurrentDefense = lion.BaseDefense,
                    CurrentSpeed = lion.BaseSpeed,
                    WeightKg = lion.AverageWeightKg,
                    PolaroidFinish = "Or",
                    ObtainedVia = "Starter"
                },
                new PlayerCard
                {
                    PlayerId = ianUser.Id,
                    SpeciesCardId = eagle.Id,
                    CustomNickname = eagle.CommonName,
                    Level = 1,
                    ExperiencePoints = 20,
                    Stage = LifeStage.Juvenile,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = eagle.BaseAttack,
                    CurrentDefense = eagle.BaseDefense,
                    CurrentSpeed = eagle.BaseSpeed,
                    WeightKg = eagle.AverageWeightKg,
                    PolaroidFinish = "Standard",
                    ObtainedVia = "Starter"
                }
            );
            await db.SaveChangesAsync();
        }

        var arfaoumoUser = await db.Players
            .Include(p => p.InventoryCards)
            .FirstOrDefaultAsync(p => p.Username == "Arfaoumo" || p.Email == "arfaoumo@bioma.fr");

        if (arfaoumoUser is null)
        {
            arfaoumoUser = new PlayerProfile
            {
                Id = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                Username = "Arfaoumo",
                Email = "arfaoumo@bioma.fr",
                PasswordHash = hashedPwd,
                AvatarUrl = UserProfileService.BuildDefaultAvatarSvg("Arfaoumo"),
                VirtualCurrency = 1000,
                ExperiencePoints = 250,
                Level = 2,
                Energy = 100,
                EloRating = 1100,
                TotalVictories = 5,
                TotalDefeats = 1,
                PushNotificationsEnabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                LastCloudSyncAt = DateTimeOffset.UtcNow
            };
            db.Players.Add(arfaoumoUser);
            await db.SaveChangesAsync();

            db.PlayerCards.AddRange(
                new PlayerCard
                {
                    PlayerId = arfaoumoUser.Id,
                    SpeciesCardId = lion.Id,
                    CustomNickname = lion.CommonName,
                    Level = 2,
                    ExperiencePoints = 140,
                    Stage = LifeStage.Adulte,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = lion.BaseAttack,
                    CurrentDefense = lion.BaseDefense,
                    CurrentSpeed = lion.BaseSpeed,
                    WeightKg = lion.AverageWeightKg,
                    PolaroidFinish = "Or",
                    ObtainedVia = "Starter"
                },
                new PlayerCard
                {
                    PlayerId = arfaoumoUser.Id,
                    SpeciesCardId = eagle.Id,
                    CustomNickname = eagle.CommonName,
                    Level = 2,
                    ExperiencePoints = 110,
                    Stage = LifeStage.Adulte,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = eagle.BaseAttack,
                    CurrentDefense = eagle.BaseDefense,
                    CurrentSpeed = eagle.BaseSpeed,
                    WeightKg = eagle.AverageWeightKg,
                    PolaroidFinish = "Standard",
                    ObtainedVia = "Starter"
                },
                new PlayerCard
                {
                    PlayerId = arfaoumoUser.Id,
                    SpeciesCardId = fox.Id,
                    CustomNickname = fox.CommonName,
                    Level = 1,
                    ExperiencePoints = 30,
                    Stage = LifeStage.Juvenile,
                    State = CardState.Disponible,
                    IsInActiveDeck = true,
                    CurrentAttack = fox.BaseAttack,
                    CurrentDefense = fox.BaseDefense,
                    CurrentSpeed = fox.BaseSpeed,
                    WeightKg = fox.AverageWeightKg,
                    PolaroidFinish = "Standard",
                    ObtainedVia = "Starter"
                }
            );
            await db.SaveChangesAsync();
        }
    }

    private static async Task<SpeciesCard> EnsureStarterSpeciesAsync(
        BiomaDbContext db,
        Guid id,
        string commonName,
        string scientificName,
        string family,
        CardRarity rarity,
        long defaultOccurrences)
    {
        GachaService.RegisterLiveOccurrenceCount(scientificName, defaultOccurrences);
        var (atk, def, spd, weight) = GachaService.ComputeStatsFromRarity(rarity, scientificName);
        var biome = Showcase3DService.ResolveBiomeForSpecies(scientificName, commonName);
        var meta = ScientificSpeciesCatalog.Find(scientificName);

        var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == id || c.ScientificName == scientificName);
        if (card is null)
        {
            card = new SpeciesCard
            {
                Id = id,
                CommonName = commonName,
                ScientificName = scientificName,
                Family = family,
                Kingdom = "Animalia",
                SourceApi = "iNaturalist",
                ExternalId = $"seed-{scientificName.ToLowerInvariant().Replace(' ', '-')}",
                ImageUrl = meta?.DefaultPhotoUrl ?? BuildCleanSvgPlaceholder(commonName, scientificName),
                CountryOrPlace = "Observation naturelle",
                ObservedDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                Rarity = rarity,
                ObservationCount = defaultOccurrences,
                ObservationSource = "Estimation",
                Biome = biome,
                AverageWeightKg = meta?.WeightKg ?? weight,
                DangerScore = meta?.DangerScore ?? 25,
                HabitatDescription = meta?.HabitatDescription ?? string.Empty,
                BiologicalDescription = meta?.BiologicalDescription ?? string.Empty,
                BaseAttack = atk,
                BaseDefense = def,
                BaseSpeed = spd
            };
            db.Cards.Add(card);
        }
        else
        {
            card.Biome = biome;
            if (meta is not null)
            {
                card.AverageWeightKg = meta.WeightKg;
                card.DangerScore = meta.DangerScore;
                if (string.IsNullOrWhiteSpace(card.HabitatDescription)) card.HabitatDescription = meta.HabitatDescription;
                if (string.IsNullOrWhiteSpace(card.BiologicalDescription)) card.BiologicalDescription = meta.BiologicalDescription;
            }
        }
        return card;
    }

    private static async Task EnsureDefaultHotspotsAsync(BiomaDbContext db)
    {
        var existingIds = await db.Hotspots.Select(h => h.Id).ToListAsync();
        var existingSet = existingIds.ToHashSet();

        var presets = new (Guid Id, string Name, string Region, double Lat, double Lon, BiomeType Biome, Season Season, int Density)[]
        {
            (Guid.Parse("70000000-0000-0000-0000-000000000001"), "Fjords Arctiques du Svalbard", "Norvège", 78.22, 15.63, BiomeType.Toundra, Season.Hiver, 94),
            (Guid.Parse("70000000-0000-0000-0000-000000000002"), "Taïga Boréale de Carélie", "Finlande", 63.10, 29.80, BiomeType.Taiga, Season.Hiver, 89),
            (Guid.Parse("70000000-0000-0000-0000-000000000003"), "Crêtes Glaciaires de l'Himalaya", "Népal & Ladakh", 27.98, 86.92, BiomeType.Montagne, Season.Hiver, 86),
            (Guid.Parse("70000000-0000-0000-0000-000000000004"), "Clairières Tempérées du Jura", "France", 46.55, 6.08, BiomeType.ForetTemperee, Season.Printemps, 88),
            (Guid.Parse("70000000-0000-0000-0000-000000000005"), "Lagunes Sauvages de Camargue", "France", 43.52, 4.62, BiomeType.ZoneHumide, Season.Printemps, 85),
            (Guid.Parse("70000000-0000-0000-0000-000000000006"), "Sanctuaire des Bambous du Sichuan", "Chine", 30.65, 103.05, BiomeType.Montagne, Season.Printemps, 92),
            (Guid.Parse("70000000-0000-0000-0000-000000000007"), "Plaines Dorées du Serengeti", "Tanzanie", -2.33, 34.83, BiomeType.Savane, Season.Ete, 97),
            (Guid.Parse("70000000-0000-0000-0000-000000000008"), "Récifs Pélagiques de la Mer de Corail", "Australie", -18.28, 147.70, BiomeType.MilieuMarin, Season.Ete, 95),
            (Guid.Parse("70000000-0000-0000-0000-000000000009"), "Ergs Dorés du Hoggar", "Sahara", 23.28, 5.53, BiomeType.Desert, Season.Ete, 78),
            (Guid.Parse("70000000-0000-0000-0000-000000000010"), "Lacs & Rivières d'Algonquin", "Canada", 45.83, -78.38, BiomeType.EauDouce, Season.Automne, 87),
            (Guid.Parse("70000000-0000-0000-0000-000000000011"), "Vallées Sauvages de Yellowstone", "États-Unis", 44.60, -110.50, BiomeType.Montagne, Season.Automne, 91),
            (Guid.Parse("70000000-0000-0000-0000-000000000012"), "Canopée Primaire d'Amazonie", "Brésil", -3.46, -62.21, BiomeType.ForetTropicale, Season.Automne, 98),
        };

        foreach (var h in presets)
        {
            if (existingSet.Contains(h.Id)) continue;
            db.Hotspots.Add(new BiodiversityHotspot
            {
                Id = h.Id,
                Name = h.Name,
                CountryOrRegion = h.Region,
                Latitude = h.Lat,
                Longitude = h.Lon,
                Biome = h.Biome,
                ActiveSeason = h.Season,
                SpeciesDensityScore = h.Density
            });
        }
    }

    /// <summary>
    /// Interroge en direct l'API publique iNaturalist (/v1/taxa) pour chaque espèce afin d'obtenir :
    /// - La vraie photographie taxonomique de l'animal (default_photo.medium_url)
    /// - Le vrai nom commun français (preferred_common_name)
    /// - Le vrai nombre d'observations mondiales dans la nature (observations_count)
    /// - Le niveau de rareté réel corrélé aux observations naturelles
    /// Met également à jour les cartes existantes en base Supabase pour corriger toute image erronée.
    /// </summary>
    private static async Task SyncCatalogueFromLiveApiAsync(BiomaDbContext db)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaNaturalistApp/1.0");

        var existingCards = await db.Cards.ToListAsync();

        foreach (var sciName in TargetSpeciesScientificNames)
        {
            try
            {
                var url = $"https://api.inaturalist.org/v1/taxa?q={Uri.EscapeDataString(sciName)}&rank=species&locale=fr&per_page=5";
                using var response = await http.GetAsync(url);
                if (!response.IsSuccessStatusCode) continue;

                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                JsonElement? matchedTaxon = null;
                foreach (var taxon in results.EnumerateArray())
                {
                    var name = taxon.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (string.Equals(name, sciName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedTaxon = taxon;
                        break;
                    }
                }
                matchedTaxon ??= results.GetArrayLength() > 0 ? results[0] : null;
                if (matchedTaxon is null) continue;

                var t = matchedTaxon.Value;
                string taxonId = t.TryGetProperty("id", out var idProp) ? idProp.ToString() : sciName;
                string commonFr = t.TryGetProperty("preferred_common_name", out var cn) && !string.IsNullOrWhiteSpace(cn.GetString())
                    ? CapitalizeFirst(cn.GetString()!)
                    : sciName;
                string family = t.TryGetProperty("iconic_taxon_name", out var fam) && !string.IsNullOrWhiteSpace(fam.GetString())
                    ? fam.GetString()!
                    : "Animalia";
                long obsCount = t.TryGetProperty("observations_count", out var oc) && oc.ValueKind == JsonValueKind.Number
                    ? oc.GetInt64()
                    : 25_000;

                string? photoUrl = null;
                if (t.TryGetProperty("default_photo", out var dp) && dp.ValueKind == JsonValueKind.Object)
                {
                    photoUrl = (dp.TryGetProperty("medium_url", out var mu) ? mu.GetString() : null)
                            ?? (dp.TryGetProperty("url", out var u) ? u.GetString()?.Replace("square", "medium") : null);
                }

                if (string.IsNullOrWhiteSpace(photoUrl)) continue;

                GachaService.RegisterLiveOccurrenceCount(sciName, obsCount);
                var rarity = GachaService.ComputeRarityFromOccurrences(obsCount);
                var (atk, def, spd, weight) = GachaService.ComputeStatsFromRarity(rarity, sciName);
                var biome = Showcase3DService.ResolveBiomeForSpecies(sciName, commonFr);

                var matchingCards = existingCards
                    .Where(c => c.ScientificName.Equals(sciName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matchingCards.Count == 0)
                {
                    var newCard = new SpeciesCard
                    {
                        Id = Guid.NewGuid(),
                        CommonName = commonFr,
                        ScientificName = sciName,
                        Family = family,
                        Kingdom = "Animalia",
                        SourceApi = "iNaturalist",
                        ExternalId = $"inat-taxon-{taxonId}",
                        ImageUrl = photoUrl,
                        CountryOrPlace = "Référentiel mondial iNaturalist / GBIF",
                        ObservedDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                        ObservationCount = obsCount,
                        ObservationSource = oc.ValueKind == JsonValueKind.Number ? "iNaturalist" : "Estimation",
                        Rarity = rarity,
                        Biome = biome,
                        AverageWeightKg = weight,
                        BaseAttack = atk,
                        BaseDefense = def,
                        BaseSpeed = spd,
                        CreatedAt = DateTimeOffset.UtcNow
                    };
                    db.Cards.Add(newCard);
                    existingCards.Add(newCard);
                }
                else
                {
                    // Met à jour les cartes existantes avec la vraie photo de l'espèce, le biome et la vraie rareté issue de l'API
                    foreach (var existing in matchingCards)
                    {
                        existing.CommonName = commonFr;
                        existing.ImageUrl = photoUrl;
                        existing.Family = family;
                        existing.Rarity = rarity;
                        existing.ObservationCount = obsCount;
                        existing.ObservationSource = oc.ValueKind == JsonValueKind.Number ? "iNaturalist" : "Estimation";
                        existing.Biome = biome;
                        existing.BaseAttack = atk;
                        existing.BaseDefense = def;
                        existing.BaseSpeed = spd;
                    }
                }
            }
            catch
            {
                // Continue avec l'espèce suivante si un appel individuel expire
            }
        }

        await EnsureDefaultHotspotsAsync(db);
        await db.SaveChangesAsync();
    }

    private static string CapitalizeFirst(string s) =>
        string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..];

    private static string BuildCleanSvgPlaceholder(string commonName, string scientificName)
    {
        string safeCommon = Uri.EscapeDataString(commonName);
        string safeSci = Uri.EscapeDataString(scientificName);
        return $"data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='600' height='420' viewBox='0 0 600 420'><rect width='600' height='420' fill='%23162D20'/><text x='300' y='200' text-anchor='middle' fill='%23F5F1E6' font-family='serif' font-weight='700' font-size='24'>{safeCommon}</text><text x='300' y='235' text-anchor='middle' fill='%238FA898' font-family='sans-serif' font-style='italic' font-size='16'>{safeSci}</text></svg>";
    }
}
