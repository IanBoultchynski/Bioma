using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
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
        // Grands félins & carnivores terrestres
        "Vulpes vulpes",
        "Vulpes zerda",
        "Vulpes lagopus",
        "Panthera leo",
        "Panthera tigris",
        "Panthera uncia",
        "Panthera onca",
        "Panthera pardus",
        "Neofelis nebulosa",
        "Acinonyx jubatus",
        "Puma concolor",
        "Leopardus pardalis",
        "Caracal caracal",
        "Leptailurus serval",
        "Lynx lynx",
        "Lynx pardinus",
        "Canis lupus",
        "Lycaon pictus",
        "Chrysocyon brachyurus",
        "Crocuta crocuta",
        "Ursus arctos",
        "Ursus maritimus",
        "Ursus americanus",
        "Tremarctos ornatus",
        "Ailuropoda melanoleuca",
        "Ailurus fulgens",
        "Gulo gulo",
        "Mellivora capensis",
        "Suricata suricatta",
        "Procyon lotor",
        "Meles meles",
        "Lutra lutra",
        // Primates & grands mammifères terrestres
        "Pongo abelii",
        "Gorilla beringei",
        "Pan troglodytes",
        "Lemur catta",
        "Mandrillus sphinx",
        "Loxodonta africana",
        "Elephas maximus",
        "Diceros bicornis",
        "Ceratotherium simum",
        "Giraffa camelopardalis",
        "Okapia johnstoni",
        "Equus quagga",
        "Hippopotamus amphibius",
        "Bison bison",
        "Alces alces",
        "Rangifer tarandus",
        "Capreolus capreolus",
        "Cervus elaphus",
        "Rupicapra rupicapra",
        "Capra ibex",
        "Camelus dromedarius",
        "Lama glama",
        "Vicugna vicugna",
        "Hydrochoerus hydrochaeris",
        "Myrmecophaga tridactyla",
        "Bradypus tridactylus",
        "Castor fiber",
        "Sciurus vulgaris",
        "Erinaceus europaeus",
        // Marsupiaux & monotrèmes
        "Osphranter rufus",
        "Phascolarctos cinereus",
        "Vombatus ursinus",
        "Sarcophilus harrisii",
        "Ornithorhynchus anatinus",
        // Oiseaux terrestres & rapaces
        "Haliaeetus leucocephalus",
        "Aquila chrysaetos",
        "Harpia harpyja",
        "Sagittarius serpentarius",
        "Bubo bubo",
        "Bubo scandiacus",
        "Tyto alba",
        "Falco peregrinus",
        "Alcedo atthis",
        "Erithacus rubecula",
        "Anas platyrhynchos",
        "Aptenodytes forsteri",
        "Phoenicopterus roseus",
        "Ara macao",
        "Ramphastos toco",
        "Pavo cristatus",
        "Struthio camelus",
        // Reptiles & Amphibiens terrestres
        "Salamandra salamandra",
        "Dendrobates tinctorius",
        "Ambystoma mexicanum",
        "Agalychnis callidryas",
        "Crocodylus niloticus",
        "Varanus komodoensis",
        "Chamaeleo calyptratus",
        "Iguana iguana",
        "Testudo hermanni",
        "Chelonoidis niger",
        // Faune marine sélectionnée (sans répétition) & insectes emblématiques
        "Orcinus orca",
        "Megaptera novaeangliae",
        "Tursiops truncatus",
        "Monodon monoceros",
        "Delphinapterus leucas",
        "Chelonia mydas",
        "Carcharodon carcharias",
        "Rhincodon typus",
        "Mobula birostris",
        "Octopus vulgaris",
        "Danaus plexippus",
        // Espèces originales & insolites (pour dépasser 1 000 espèces uniques)
        "Setonix brachyurus",
        "Daubentonia madagascariensis",
        "Priodontes maximus",
        "Tapirus terrestris",
        "Casuarius casuarius",
        "Balaeniceps rex",
        "Strigops habroptila",
        "Fratercula arctica",
        "Furcifer pardalis",
        "Moloch horridus",
        "Tachyglossus aculeatus",
        "Nasua narica",
        "Saiga tatarica",
        "Budorcas taxicolor",
        "Hymenopus coronatus",
        "Morpho menelaus",
        "Dynastes hercules",
        "Hippocampus kuda"
    ];

    /// <summary>
    /// Requêtes batch sur l'API publique iNaturalist (/v1/taxa) fortement orientées vers la faune terrestre et originale
    /// (mammifères, félins, canidés, primates, ongulés, marsupiaux, rongeurs, chauves-souris, paresseux/tatous, cétacés,
    /// oiseaux, rapaces, perroquets, colibris, manchots, caméléons, varans, dendrobates, papillons, mantes)
    /// avec un quota maîtrisé et dédupliqué par genre pour les poissons/requins afin d'éviter toute répétition.
    /// </summary>
    private static readonly (string Label, int TaxonId, int PerPage, bool ThreatenedOnly, int MaxPerGenus, int MaxItems)[] InaturalistBatchQueries =
    [
        // Mammifères terrestres (priorité maximale)
        ("Mammalia-populaires",     40151, 100, false, 2, 100),
        ("Mammalia-menacees",       40151, 100, true,  2, 100),
        ("Mammalia-felides",        41944,  40, false, 3,  40),
        ("Mammalia-canides",        42043,  35, false, 3,  35),
        ("Mammalia-primates",       43367,  70, false, 2,  65),
        ("Mammalia-ongules",       152870,  90, false, 2,  80),
        ("Mammalia-carnivores",     41573,  90, false, 2,  80),
        ("Mammalia-marsupiaux",     42591,  45, false, 2,  40),
        ("Mammalia-rongeurs",       43698,  70, false, 1,  45),
        ("Mammalia-chiropteres",    40268,  40, false, 1,  25),
        ("Mammalia-xenarthra",      47075,  30, false, 2,  22),
        ("Mammalia-cetaces",       152871,  40, false, 1,  22),
        // Oiseaux terrestres, rapaces & oiseaux originaux
        ("Aves-populaires",             3, 100, false, 2,  95),
        ("Aves-menacees",               3,  80, true,  2,  75),
        ("Aves-rapaces",            71261,  45, false, 2,  40),
        ("Aves-chouettes",          19350,  35, false, 2,  30),
        ("Aves-perroquets",         18874,  45, false, 2,  40),
        ("Aves-colibris",            5562,  50, false, 1,  28),
        ("Aves-coraciiformes",       2114,  40, false, 1,  24),
        ("Aves-piciformes",         17550,  40, false, 1,  25),
        ("Aves-pelicans-herons",    67561,  35, false, 1,  22),
        ("Aves-manchots",            3807,  20, false, 2,  16),
        // Reptiles & Amphibiens terrestres et exotiques
        ("Reptilia-populaires",     26036,  80, false, 2,  75),
        ("Reptilia-menacees",       26036,  60, true,  2,  55),
        ("Reptilia-tortues",        39532,  35, false, 2,  30),
        ("Reptilia-cameleons",      32828,  35, false, 2,  22),
        ("Reptilia-geckos",         54266,  35, false, 1,  22),
        ("Reptilia-varans",         79440,  25, false, 2,  15),
        ("Amphibia-populaires",     20978,  70, false, 2,  65),
        ("Amphibia-menacees",       20978,  50, true,  2,  45),
        ("Amphibia-dendrobates",    20979,  40, false, 2,  24),
        // Insectes & Arachnides originaux
        ("Insecta-iconiques",       47158,  50, false, 1,  45),
        ("Insecta-papillons",       47223,  45, false, 1,  28),
        ("Insecta-coleopteres",     47208,  45, false, 1,  28),
        ("Insecta-libellules",      47792,  35, false, 1,  22),
        ("Insecta-mantes",          48112,  30, false, 1,  18),
        ("Arachnida-iconiques",     47119,  25, false, 1,  20),
        // Compléments oiseaux, reptiles, mammifères & insectes pour dépasser 1 000 espèces sur une base propre
        ("Aves-passereaux",          7251,  90, false, 1,  55),
        ("Aves-anatides",            6888,  60, false, 2,  35),
        ("Aves-limicoles",          67566,  60, false, 1,  35),
        ("Aves-corvides",            7998,  40, false, 2,  25),
        ("Reptilia-serpents",       85553,  70, false, 1,  45),
        ("Mammalia-bovides",        42280,  60, false, 2,  35),
        ("Mammalia-cervides",       42158,  35, false, 2,  22),
        ("Mammalia-lagomorphes",    43094,  30, false, 2,  18),
        ("Insecta-hymenopteres",    47201,  50, false, 1,  25),
        // Faune aquatique sélectionnée (1 seule espèce par genre + quota strict pour éviter les doublons visuels)
        ("Actinopterygii-selection", 47178, 40, false, 1,  15),
        ("Chondrichthyes-selection", 47273, 30, false, 1,  10),
        ("Mollusca-selection",       47115, 25, false, 1,  12)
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
    /// Interroge en direct l'API publique iNaturalist (/v1/taxa) par lots taxonomiques + espèces emblématiques afin d'obtenir :
    /// - Un catalogue massif (500+ espèces animales réelles)
    /// - La vraie photographie taxonomique vérifiée de l'espèce exacte (default_photo.medium_url, jamais de placeholder)
    /// - Le vrai nom commun français (preferred_common_name, locale=fr)
    /// - Le vrai nombre d'observations mondiales dans la nature (observations_count) -> rareté cohérente
    /// - Le biome écologique cohérent avec l'espèce et sa classe taxonomique
    /// - La description biologique issue du référentiel scientifique ou de Wikipedia via iNaturalist (US-64)
    /// </summary>
    public static async Task<int> SyncCatalogueFromLiveApiAsync(
        BiomaDbContext db,
        bool forceFullSync = false,
        CancellationToken ct = default)
    {
        var existingCards = await db.Cards.ToListAsync(ct);

        // Au démarrage normal, si la base possède déjà le catalogue complet synchronisé depuis iNaturalist (>= 1 000 espèces),
        // on évite de re-télécharger à chaque redémarrage (synchronisation manuelle disponible via /api/biodiversity/sync-catalogue).
        int alreadySyncedCount = existingCards.Count(c =>
            c.SourceApi.Equals("iNaturalist", StringComparison.OrdinalIgnoreCase) &&
            c.ImageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        if (!forceFullSync && alreadySyncedCount >= 1000)
        {
            foreach (var card in existingCards.Where(c => c.ObservationCount.HasValue))
            {
                GachaService.RegisterLiveOccurrenceCount(card.ScientificName, card.ObservationCount!.Value);
            }
            return existingCards.Count;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BiomaNaturalistApp/2.0");

        var cardsBySciName = existingCards
            .GroupBy(c => c.ScientificName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var syncedSciNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var genusCountsByClass = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // 1. Nettoyage sûr des poissons/requins répétitifs non possédés lors d'une resynchronisation complète
        if (forceFullSync)
        {
            await PruneExcessFishCardsAsync(db, existingCards, cardsBySciName, ct);
        }

        // 2. Chargement massif par lots taxonomiques iNaturalist (priorité faune terrestre + déduplication par genre)
        foreach (var batch in InaturalistBatchQueries)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                string threatenedParam = batch.ThreatenedOnly ? "&threatened=true" : string.Empty;
                string url =
                    $"https://api.inaturalist.org/v1/taxa?taxon_id={batch.TaxonId}&rank=species&is_active=true&locale=fr" +
                    $"&order_by=observations_count&order=desc&per_page={batch.PerPage}{threatenedParam}";

                using var response = await GetWithRateLimitRetryAsync(http, url, ct);
                if (response is null || !response.IsSuccessStatusCode) continue;

                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    continue;

                string batchClassHint = batch.Label.Split('-')[0];
                int addedInBatch = 0;
                foreach (var taxon in results.EnumerateArray())
                {
                    if (addedInBatch >= batch.MaxItems) break;

                    string? candidateSci = taxon.TryGetProperty("name", out var cnProp) ? cnProp.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(candidateSci) || !candidateSci.Contains(' ')) continue;

                    string genusKey = $"{batchClassHint}:{candidateSci.Split(' ')[0]}";
                    genusCountsByClass.TryGetValue(genusKey, out int currentGenusCount);
                    if (currentGenusCount >= batch.MaxPerGenus && !syncedSciNames.Contains(candidateSci))
                    {
                        continue;
                    }

                    var sci = UpsertTaxonFromJson(db, taxon, cardsBySciName, existingCards, requireFrenchCommonName: true, taxonClassHint: batchClassHint);
                    if (sci is not null)
                    {
                        if (syncedSciNames.Add(sci))
                        {
                            genusCountsByClass[genusKey] = currentGenusCount + 1;
                            addedInBatch++;
                        }
                    }
                }
            }
            catch
            {
                // Continue avec le lot suivant si un appel iNaturalist expire ou renvoie une erreur réseau
            }
            await Task.Delay(100, ct);
        }

        // 2. Complément ciblé pour les espèces emblématiques de Bioma qui n'auraient pas été dans les lots
        foreach (var sciName in TargetSpeciesScientificNames)
        {
            if (ct.IsCancellationRequested) break;
            if (syncedSciNames.Contains(sciName)) continue;

            try
            {
                var url = $"https://api.inaturalist.org/v1/taxa?q={Uri.EscapeDataString(sciName)}&rank=species&is_active=true&locale=fr&per_page=5";
                using var response = await GetWithRateLimitRetryAsync(http, url, ct);
                if (response is null || !response.IsSuccessStatusCode) continue;

                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    continue;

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
                if (matchedTaxon is null) continue;

                var sci = UpsertTaxonFromJson(db, matchedTaxon.Value, cardsBySciName, existingCards, requireFrenchCommonName: false);
                if (sci is not null)
                {
                    syncedSciNames.Add(sci);
                }
            }
            catch
            {
                // Continue avec l'espèce suivante si un appel individuel expire
            }
            await Task.Delay(80, ct);
        }

        await db.SaveChangesAsync(ct);
        return existingCards.Count;
    }

    /// <summary>
    /// Exécute un GET vers l'API iNaturalist avec gestion douce du rate-limit (429 / 503) afin de ne perdre aucun lot.
    /// </summary>
    private static async Task<HttpResponseMessage?> GetWithRateLimitRetryAsync(
        HttpClient http,
        string url,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var response = await http.GetAsync(url, ct);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            bool isRateLimited = response.StatusCode == HttpStatusCode.TooManyRequests
                                 || response.StatusCode == HttpStatusCode.ServiceUnavailable;
            if (!isRateLimited || attempt == 2)
            {
                return response;
            }

            int delayMs = 1500 * (attempt + 1);
            if (response.Headers.RetryAfter?.Delta is { } delta)
            {
                delayMs = Math.Clamp((int)delta.TotalMilliseconds, 1000, 4500);
            }
            response.Dispose();
            await Task.Delay(delayMs, ct);
        }

        return null;
    }

    /// <summary>
    /// Supprime en toute sécurité les poissons/requins répétitifs (même genre ou au-delà du quota équilibré)
    /// qui ne sont possédés par aucun joueur et ne sont référencés par aucune expédition, afin de mettre en avant la faune terrestre.
    /// </summary>
    private static async Task PruneExcessFishCardsAsync(
        BiomaDbContext db,
        List<SpeciesCard> existingCards,
        Dictionary<string, List<SpeciesCard>> cardsBySciName,
        CancellationToken ct)
    {
        var protectedSpeciesIds = new HashSet<Guid>(
            await db.PlayerCards.Select(pc => pc.SpeciesCardId).Distinct().ToListAsync(ct));

        var discoveredIds = await db.Expeditions
            .Where(e => e.DiscoveredSpeciesCardId.HasValue)
            .Select(e => e.DiscoveredSpeciesCardId!.Value)
            .Distinct()
            .ToListAsync(ct);
        foreach (var id in discoveredIds) protectedSpeciesIds.Add(id);

        var targetSet = new HashSet<string>(TargetSpeciesScientificNames, StringComparer.OrdinalIgnoreCase);

        var fishCards = existingCards
            .Where(c => !c.IsHybrid &&
                        (c.Family.Equals("Actinopterygii", StringComparison.OrdinalIgnoreCase) ||
                         c.Family.Equals("Chondrichthyes", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c => targetSet.Contains(c.ScientificName))
            .ThenByDescending(c => protectedSpeciesIds.Contains(c.Id))
            .ThenByDescending(c => c.ObservationCount ?? 0)
            .ToList();

        var keptGenera = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int keptFish = 0;
        int keptSharks = 0;
        var toRemove = new List<SpeciesCard>();

        foreach (var card in fishCards)
        {
            if (protectedSpeciesIds.Contains(card.Id) || targetSet.Contains(card.ScientificName))
            {
                var g = card.ScientificName.Split(' ')[0];
                keptGenera.Add(g);
                if (card.Family.Equals("Chondrichthyes", StringComparison.OrdinalIgnoreCase)) keptSharks++;
                else keptFish++;
                continue;
            }

            string genus = card.ScientificName.Split(' ')[0];
            bool isShark = card.Family.Equals("Chondrichthyes", StringComparison.OrdinalIgnoreCase);
            bool overQuota = isShark ? keptSharks >= 10 : keptFish >= 15;

            if (overQuota || keptGenera.Contains(genus))
            {
                toRemove.Add(card);
            }
            else
            {
                keptGenera.Add(genus);
                if (isShark) keptSharks++;
                else keptFish++;
            }
        }

        if (toRemove.Count == 0) return;

        db.Cards.RemoveRange(toRemove);
        foreach (var rem in toRemove)
        {
            existingCards.Remove(rem);
            if (cardsBySciName.TryGetValue(rem.ScientificName, out var list))
            {
                list.Remove(rem);
                if (list.Count == 0) cardsBySciName.Remove(rem.ScientificName);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private static string? UpsertTaxonFromJson(
        BiomaDbContext db,
        JsonElement t,
        Dictionary<string, List<SpeciesCard>> cardsBySciName,
        List<SpeciesCard> existingCards,
        bool requireFrenchCommonName,
        string? taxonClassHint = null)
    {
        string? rank = t.TryGetProperty("rank", out var rk) ? rk.GetString() : null;
        if (!string.Equals(rank, "species", StringComparison.OrdinalIgnoreCase)) return null;

        string? sciName = t.TryGetProperty("name", out var nProp) ? nProp.GetString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(sciName) || !sciName.Contains(' ')) return null;
        if (sciName.Equals("Homo sapiens", StringComparison.OrdinalIgnoreCase)) return null;

        string? rawCommon = t.TryGetProperty("preferred_common_name", out var cn) ? cn.GetString()?.Trim() : null;
        if (requireFrenchCommonName && string.IsNullOrWhiteSpace(rawCommon)) return null;
        string commonFr = !string.IsNullOrWhiteSpace(rawCommon) ? CapitalizeFirst(rawCommon!) : sciName;

        // Vérification stricte de la cohérence photo : uniquement une vraie URL HTTPS iNaturalist (jamais de placeholder)
        string? photoUrl = null;
        if (t.TryGetProperty("default_photo", out var dp) && dp.ValueKind == JsonValueKind.Object)
        {
            photoUrl = (dp.TryGetProperty("medium_url", out var mu) ? mu.GetString() : null)
                    ?? (dp.TryGetProperty("url", out var u) ? u.GetString()?.Replace("square", "medium") : null);
        }

        if (string.IsNullOrWhiteSpace(photoUrl) ||
            !photoUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            photoUrl.Contains("/assets/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string taxonId = t.TryGetProperty("id", out var idProp) ? idProp.ToString() : sciName;
        string rawIconicTaxon = t.TryGetProperty("iconic_taxon_name", out var fam) && !string.IsNullOrWhiteSpace(fam.GetString())
            ? fam.GetString()!
            : "Animalia";
        string iconicTaxon = string.Equals(rawIconicTaxon, "Animalia", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(taxonClassHint)
            ? taxonClassHint!
            : rawIconicTaxon;

        long obsCount = t.TryGetProperty("observations_count", out var oc) && oc.ValueKind == JsonValueKind.Number
            ? Math.Max(1, oc.GetInt64())
            : 25_000;

        string? wikiSummary = t.TryGetProperty("wikipedia_summary", out var ws) && ws.ValueKind == JsonValueKind.String
            ? StripHtmlTags(ws.GetString())
            : null;

        GachaService.RegisterLiveOccurrenceCount(sciName, obsCount);
        var rarity = GachaService.ComputeRarityFromOccurrences(obsCount);
        var (atk, def, spd, defaultWeight) = GachaService.ComputeStatsFromRarity(rarity, sciName);
        var biome = Showcase3DService.ResolveBiomeForSpecies(sciName, commonFr, null, iconicTaxon);

        double weight = defaultWeight;
        int danger = EstimateDangerByIconicTaxon(iconicTaxon, sciName, rarity);
        string habitatDescription;
        string bioDescription;

        var sciProfile = ScientificSpeciesCatalog.Find(sciName);
        if (sciProfile is not null)
        {
            weight = sciProfile.WeightKg;
            danger = sciProfile.DangerScore;
            habitatDescription = sciProfile.HabitatDescription;
            bioDescription = sciProfile.BiologicalDescription;
        }
        else
        {
            weight = EstimateWeightByIconicTaxon(iconicTaxon, sciName);
            habitatDescription = $"Habitat naturel du biome {biome} (observations géoréférencées iNaturalist).";
            bioDescription = !string.IsNullOrWhiteSpace(wikiSummary)
                ? wikiSummary!
                : $"{commonFr} ({sciName}) — espèce animale du groupe {iconicTaxon}, référencée sur iNaturalist avec {obsCount:N0} observations naturelles vérifiées dans le biome {biome}.";
        }

        if (!cardsBySciName.TryGetValue(sciName, out var matchingCards) || matchingCards.Count == 0)
        {
            var newCard = new SpeciesCard
            {
                Id = Guid.NewGuid(),
                CommonName = commonFr,
                ScientificName = sciName,
                Family = iconicTaxon,
                Kingdom = "Animalia",
                SourceApi = "iNaturalist",
                ExternalId = $"inat-taxon-{taxonId}",
                ImageUrl = photoUrl,
                CountryOrPlace = "Référentiel mondial iNaturalist",
                ObservedDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                ObservationCount = obsCount,
                ObservationSource = oc.ValueKind == JsonValueKind.Number ? "iNaturalist" : "Estimation",
                Rarity = rarity,
                Biome = biome,
                AverageWeightKg = weight,
                DangerScore = danger,
                HabitatDescription = habitatDescription,
                BiologicalDescription = bioDescription,
                BaseAttack = atk,
                BaseDefense = def,
                BaseSpeed = spd,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Cards.Add(newCard);
            existingCards.Add(newCard);
            cardsBySciName[sciName] = [newCard];
        }
        else
        {
            foreach (var existing in matchingCards)
            {
                existing.CommonName = commonFr;
                existing.ImageUrl = photoUrl;
                existing.Family = iconicTaxon;
                existing.SourceApi = "iNaturalist";
                existing.ExternalId = $"inat-taxon-{taxonId}";
                existing.Rarity = rarity;
                existing.ObservationCount = obsCount;
                existing.ObservationSource = oc.ValueKind == JsonValueKind.Number ? "iNaturalist" : "Estimation";
                existing.Biome = biome;
                existing.AverageWeightKg = weight;
                existing.DangerScore = danger;
                if (string.IsNullOrWhiteSpace(existing.HabitatDescription))
                {
                    existing.HabitatDescription = habitatDescription;
                }
                if (string.IsNullOrWhiteSpace(existing.BiologicalDescription) || !string.IsNullOrWhiteSpace(wikiSummary))
                {
                    existing.BiologicalDescription = bioDescription;
                }
                existing.BaseAttack = atk;
                existing.BaseDefense = def;
                existing.BaseSpeed = spd;
            }
        }

        return sciName;
    }

    private static double EstimateWeightByIconicTaxon(string iconicTaxon, string sciName)
    {
        int hash = Math.Abs(sciName.GetHashCode(StringComparison.OrdinalIgnoreCase));
        double factor = 0.65 + (hash % 75) / 100.0;
        return iconicTaxon switch
        {
            "Mammalia" => Math.Round(18.0 * factor, 1),
            "Aves" => Math.Round(1.4 * factor, 2),
            "Reptilia" => Math.Round(4.5 * factor, 2),
            "Amphibia" => Math.Round(0.12 * factor, 3),
            "Actinopterygii" => Math.Round(3.2 * factor, 2),
            "Chondrichthyes" => Math.Round(95.0 * factor, 1),
            "Mollusca" => Math.Round(0.8 * factor, 2),
            "Insecta" => Math.Round(0.004 * factor, 4),
            "Arachnida" => Math.Round(0.015 * factor, 4),
            _ => Math.Round(5.0 * factor, 1)
        };
    }

    private static int EstimateDangerByIconicTaxon(string iconicTaxon, string sciName, CardRarity rarity)
    {
        string lower = sciName.ToLowerInvariant();
        if (lower.Contains("panthera") || lower.Contains("carcharodon") || lower.Contains("crocodylus") ||
            lower.Contains("ursus") || lower.Contains("dendrobates") || lower.Contains("vipera") ||
            lower.Contains("naja") || lower.Contains("crotalus") || lower.Contains("latrodectus"))
            return 88;

        int baseDanger = iconicTaxon switch
        {
            "Chondrichthyes" => 72,
            "Reptilia" => 48,
            "Mammalia" => 42,
            "Arachnida" => 40,
            "Aves" => 28,
            "Amphibia" => 24,
            "Actinopterygii" => 22,
            "Mollusca" => 18,
            "Insecta" => 15,
            _ => 25
        };

        int rarityBonus = rarity switch
        {
            CardRarity.Legendaire => 16,
            CardRarity.Rare => 10,
            CardRarity.PeuCommune => 5,
            _ => 0
        };

        return Math.Clamp(baseDanger + rarityBonus, 10, 95);
    }

    private static string? StripHtmlTags(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string cleaned = Regex.Replace(input, "<.*?>", string.Empty);
        cleaned = System.Net.WebUtility.HtmlDecode(cleaned).Trim();
        return cleaned.Length > 420 ? cleaned[..417] + "..." : cleaned;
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
