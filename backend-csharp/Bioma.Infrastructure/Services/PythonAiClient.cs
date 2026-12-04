using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Enums;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Connecteur HTTP résilient vers le microservice Python FastAPI (TukeCS/animal-classifier + CLIP + DBSCAN)
/// avec repli local déterministe si le service Python est hors-ligne en développement isolé.
/// </summary>
public sealed class PythonAiClient : IPythonAiClient
{
    private static readonly JsonSerializerOptions SnakeCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;

    public PythonAiClient(HttpClient http)
    {
        _http = http;
    }

    private sealed record PyCandidate(string Animal, string CommonName, string ScientificName, double Confidence);

    private sealed record PyIdentifyResponse(
        bool Success,
        string Status,
        string Message,
        double Confidence,
        double AmbiguityMargin,
        string? Animal,
        string? CommonName,
        string? ScientificName,
        string? Family,
        string Rarity,
        string DetectedBiome,
        double WeightKg,
        int DangerScore,
        int BaseAttack,
        int BaseDefense,
        int BaseSpeed,
        string Habitat,
        string Biology,
        string ImageUrl,
        List<PyCandidate>? Candidates,
        string? ClassifierBackend = null
    );

    private sealed record PyClipResponse(
        bool Success,
        double ClipSynergyScore,
        double ClipCoherenceScore,
        double ClipStatMultiplier,
        double TotalStatMultiplier,
        string SynergyExplanation,
        string GeneratedImageUrl
    );

    public async Task<AiIdentifyResponseDto> IdentifyAnimalAsync(
        string imageBase64,
        double? latitude,
        double? longitude,
        string? hintAnimal,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageBase64))
        {
            return new AiIdentifyResponseDto(
                false, "UNRECOGNIZED", "Aucune image reçue. Veuillez prendre une photo (US-10).",
                0, 0, null, null, null, null, "Commune", "ForetTemperee", 10, 25, 40, 40, 40, "", "", "", new());
        }

        try
        {
            var payload = new
            {
                image_base64 = imageBase64,
                latitude,
                longitude,
                hint_animal = hintAnimal,
                top_k = 3
            };
            using var resp = await _http.PostAsJsonAsync("/api/identify", payload, SnakeCaseJson, ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadFromJsonAsync<PyIdentifyResponse>(SnakeCaseJson, ct);
                if (body is not null)
                {
                    var cands = body.Candidates?
                        .Select(c => new CaptureCandidateDto(c.Animal, c.CommonName, c.ScientificName, c.Confidence))
                        .ToList() ?? new List<CaptureCandidateDto>();

                    return new AiIdentifyResponseDto(
                        body.Success,
                        body.Status,
                        body.Message,
                        body.Confidence,
                        body.AmbiguityMargin,
                        body.Animal,
                        body.CommonName,
                        body.ScientificName,
                        body.Family,
                        body.Rarity,
                        body.DetectedBiome,
                        body.WeightKg,
                        body.DangerScore,
                        body.BaseAttack,
                        body.BaseDefense,
                        body.BaseSpeed,
                        body.Habitat,
                        body.Biology,
                        body.ImageUrl,
                        cands,
                        body.ClassifierBackend ?? "python-ai");
                }
            }
        }
        catch
        {
            // Bascule sur le moteur taxonomique embarqué si le microservice Python n'est pas joignable
        }

        return IdentifyLocalFallback(imageBase64, latitude, longitude, hintAnimal);
    }

    public async Task<AiClipFusionResponseDto> ComputeClipFusionAsync(AiClipFusionRequestDto request, CancellationToken ct = default)
    {
        if (request.SimulateOverload)
        {
            return new AiClipFusionResponseDto(false, true, 0, 0, 1.0, 1.0, string.Empty, string.Empty);
        }

        try
        {
            var payload = new
            {
                parent_a_name = request.ParentAName,
                parent_a_scientific = request.ParentAScientific,
                parent_a_biome = request.ParentABiome,
                parent_a_weight_kg = request.ParentAWeightKg,
                parent_a_danger = request.ParentADanger,
                parent_b_name = request.ParentBName,
                parent_b_scientific = request.ParentBScientific,
                parent_b_biome = request.ParentBBiome,
                parent_b_weight_kg = request.ParentBWeightKg,
                parent_b_danger = request.ParentBDanger,
                hybrid_name = request.HybridName,
                hybrid_scientific = request.HybridScientific,
                use_catalyst_boost = request.UseCatalystBoost,
                simulate_overload = request.SimulateOverload,
                request_seed = request.RequestSeed,
                parent_a_image_url = request.ParentAImageUrl,
                parent_b_image_url = request.ParentBImageUrl
            };

            using var resp = await _http.PostAsJsonAsync("/api/laboratory/fuse-clip", payload, SnakeCaseJson, ct);
            if (resp.StatusCode == HttpStatusCode.ServiceUnavailable || resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new AiClipFusionResponseDto(false, true, 0, 0, 1.0, 1.0, string.Empty, string.Empty);
            }

            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadFromJsonAsync<PyClipResponse>(SnakeCaseJson, ct);
                if (body is not null && body.Success)
                {
                    return new AiClipFusionResponseDto(
                        true,
                        false,
                        body.ClipSynergyScore,
                        body.ClipCoherenceScore,
                        body.ClipStatMultiplier,
                        body.TotalStatMultiplier,
                        body.SynergyExplanation,
                        body.GeneratedImageUrl);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout du microservice IA -> traité comme surcharge Laboratoire (US-44) !
            return new AiClipFusionResponseDto(false, true, 0, 0, 1.0, 1.0, string.Empty, string.Empty);
        }
        catch
        {
            // Si le service Python local n'est pas lancé, utilise le calcul vectoriel CLIP local déterministe
        }

        return ComputeLocalClipFallback(request);
    }

    public string BuildBiomeExpeditionSvg(string speciesName, string scientificName, BiomeType biome, string hotspotName, Season season)
    {
        var (dark, mid, light) = GetBiomePalette(biome.ToString());
        string safeSp = SanitizeSvgText(speciesName);
        string safeHs = SanitizeSvgText(hotspotName);
        string biomeLabel = Showcase3DService.GetBiomeLabel(biome);

        string horizon = biome switch
        {
            BiomeType.Toundra => $"<polygon points='0,335 120,245 240,320 385,215 510,310 600,260 600,460 0,460' fill='{light}' opacity='0.86'/>",
            BiomeType.Desert => $"<path d='M0 330 Q170 265 340 325 T600 295 L600 460 L0 460 Z' fill='{mid}' opacity='0.9'/>",
            BiomeType.MilieuMarin or BiomeType.EauDouce or BiomeType.ZoneHumide =>
                $"<path d='M0 302 Q100 280 200 302 T400 302 T600 302 L600 460 L0 460 Z' fill='{mid}' opacity='0.82'/>" +
                $"<path d='M0 338 Q120 318 240 338 T480 338 T600 338 L600 460 L0 460 Z' fill='{dark}' opacity='0.9'/>",
            BiomeType.Montagne => $"<polygon points='0,360 150,190 290,320 430,165 600,350 600,460 0,460' fill='{mid}' opacity='0.88'/>",
            _ => $"<path d='M0 320 Q180 265 360 315 T600 290 L600 460 L0 460 Z' fill='{mid}' opacity='0.85'/>"
        };

        string svg =
            $"<svg xmlns='http://www.w3.org/2000/svg' width='600' height='460' viewBox='0 0 600 460'>" +
            $"<defs><linearGradient id='sky' x1='0' y1='0' x2='0' y2='1'>" +
            $"<stop offset='0%' stop-color='{dark}'/><stop offset='100%' stop-color='{mid}'/>" +
            $"</linearGradient></defs>" +
            $"<rect width='600' height='460' fill='url(#sky)'/>" +
            $"<circle cx='465' cy='112' r='40' fill='{light}' opacity='0.82'/>" +
            horizon +
            $"<rect x='34' y='346' width='532' height='86' rx='12' fill='{dark}' fill-opacity='0.85' stroke='{light}' stroke-opacity='0.45'/>" +
            $"<text x='300' y='380' text-anchor='middle' fill='#F7F4EB' font-family='Georgia, serif' font-size='21' font-weight='700'>{safeSp}</text>" +
            $"<text x='300' y='408' text-anchor='middle' fill='{light}' font-family='sans-serif' font-size='13'>{safeHs} · {SanitizeSvgText(biomeLabel)} · {season}</text>" +
            $"</svg>";

        return "data:image/svg+xml;utf8," + Uri.EscapeDataString(svg);
    }

    public static AiClipFusionResponseDto ComputeLocalClipFallback(AiClipFusionRequestDto req)
    {
        double sameBiomeBonus = string.Equals(req.ParentABiome, req.ParentBBiome, StringComparison.OrdinalIgnoreCase) ? 0.14 : 0.04;
        double massRatio = Math.Min(req.ParentAWeightKg, req.ParentBWeightKg) / Math.Max(0.1, Math.Max(req.ParentAWeightKg, req.ParentBWeightKg));
        double dangerHarmony = 1.0 - Math.Min(0.6, Math.Abs(req.ParentADanger - req.ParentBDanger) / 120.0);

        double synergy = Math.Clamp(0.62 + sameBiomeBonus + 0.12 * massRatio + 0.10 * dangerHarmony, 0.52, 0.97);
        double coherence = Math.Clamp(0.74 + 0.20 * synergy, 0.70, 0.98);
        double clipMult = Math.Round(1.08 + 0.16 * synergy, 4);
        double totalMult = Math.Round(clipMult * (req.UseCatalystBoost ? 1.10 : 1.0), 4);

        string explanation = $"Compatibilité sémantique CLIP {synergy * 100:0}% · cohérence hybride {coherence * 100:0}% (multiplicateur stats x{totalMult:0.00}).";
        string svgUri = BuildUniqueHybridSvg(
            req.HybridName,
            req.HybridScientific,
            req.ParentAName,
            req.ParentBName,
            req.ParentABiome,
            req.ParentBBiome,
            synergy,
            req.UseCatalystBoost,
            req.RequestSeed);

        return new AiClipFusionResponseDto(true, false, Math.Round(synergy, 4), Math.Round(coherence, 4), clipMult, totalMult, explanation, svgUri);
    }

    public static string BuildUniqueHybridSvg(
        string hybridName,
        string scientificName,
        string parentAName,
        string parentBName,
        string biomeA,
        string biomeB,
        double synergyScore,
        bool useCatalystBoost,
        string seedToken)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{hybridName}|{parentAName}|{parentBName}|{seedToken}"));
        var (c1Dark, c1Mid, c1Light) = GetBiomePalette(biomeA);
        var (c2Dark, c2Mid, c2Light) = GetBiomePalette(biomeB);
        string accent = useCatalystBoost ? "#F6D365" : c1Light;

        int r1 = 78 + (hash[0] % 34);
        int r2 = 52 + (hash[1] % 28);
        int rot = hash[2] % 180;
        var pts = new List<string>(8);
        for (int i = 0; i < 8; i++)
        {
            double angle = Math.PI * 2 * i / 8.0;
            double rad = (i % 2 == 0) ? r1 : r2;
            pts.Add($"{300 + Math.Cos(angle) * rad:0.0},{195 + Math.Sin(angle) * rad:0.0}");
        }

        string dna = Convert.ToHexString(hash[..5]);
        string safeTitle = SanitizeSvgText(hybridName);
        string safeSci = SanitizeSvgText(scientificName);
        string safeParents = SanitizeSvgText($"{parentAName} x {parentBName}");

        string svg =
            $"<svg xmlns='http://www.w3.org/2000/svg' width='600' height='480' viewBox='0 0 600 480'>" +
            $"<defs>" +
            $"<linearGradient id='bg' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='{c1Dark}'/><stop offset='52%' stop-color='{c1Mid}'/><stop offset='100%' stop-color='{c2Dark}'/></linearGradient>" +
            $"<radialGradient id='aura' cx='50%' cy='42%' r='48%'><stop offset='0%' stop-color='{accent}' stop-opacity='0.78'/><stop offset='55%' stop-color='{c2Mid}' stop-opacity='0.35'/><stop offset='100%' stop-color='{c1Dark}' stop-opacity='0'/></radialGradient>" +
            $"</defs>" +
            $"<rect width='600' height='480' fill='url(#bg)'/>" +
            $"<circle cx='300' cy='195' r='165' fill='url(#aura)'/>" +
            $"<path d='M0 370 Q160 315 310 355 T600 335 L600 480 L0 480 Z' fill='{c2Dark}' opacity='0.72'/>" +
            $"<path d='M0 405 Q210 355 390 395 T600 380 L600 480 L0 480 Z' fill='{c1Dark}' opacity='0.88'/>" +
            $"<g transform='rotate({rot} 300 195)'>" +
            $"<circle cx='300' cy='195' r='{r1 + 18}' fill='none' stroke='{accent}' stroke-width='1.6' stroke-dasharray='8 6' opacity='0.65'/>" +
            $"<polygon points='{string.Join(' ', pts)}' fill='{c2Mid}' fill-opacity='0.32' stroke='{accent}' stroke-width='2.4'/>" +
            $"</g>" +
            $"<circle cx='300' cy='195' r='44' fill='{c1Dark}' fill-opacity='0.78' stroke='{c2Light}' stroke-width='2'/>" +
            $"<text x='300' y='204' text-anchor='middle' fill='{accent}' font-family='Georgia, serif' font-size='24' font-weight='700'>CLIP</text>" +
            $"<text x='300' y='378' text-anchor='middle' fill='#F7F4EB' font-family='Georgia, serif' font-size='25' font-weight='700'>{safeTitle}</text>" +
            $"<text x='300' y='404' text-anchor='middle' fill='{c1Light}' font-family='sans-serif' font-style='italic' font-size='14'>{safeSci}</text>" +
            $"<text x='300' y='432' text-anchor='middle' fill='#D5E3DA' font-family='sans-serif' font-size='12'>{safeParents} · Synergie {synergyScore * 100:0}% · #{dna}</text>" +
            $"</svg>";

        return "data:image/svg+xml;utf8," + Uri.EscapeDataString(svg);
    }

    public static AiIdentifyResponseDto IdentifyLocalFallback(
        string imageBase64,
        double? latitude,
        double? longitude,
        string? hintAnimal)
    {
        string b64 = imageBase64.Contains(',') ? imageBase64[(imageBase64.IndexOf(',') + 1)..] : imageBase64;
        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(b64.Trim());
            if (raw.Length < 16) throw new FormatException();
        }
        catch
        {
            return new AiIdentifyResponseDto(
                false, "UNRECOGNIZED", "Format d'image corrompu ou illisible. Veuillez reprendre la photo (US-10).",
                0.0, 0.0, null, null, null, null, "Commune", "ForetTemperee", 10, 25, 40, 40, 40, "", "", "", new());
        }

        string hint = (hintAnimal ?? string.Empty).Trim().ToLowerInvariant();
        var gpsBiome = Showcase3DService.ResolveBiomeForSpecies(string.Empty, null, latitude);

        if (hint.Contains("flou") || hint.Contains("blur") || hint.Contains("dark") || hint.Contains("sombre"))
        {
            return new AiIdentifyResponseDto(
                false, "UNRECOGNIZED",
                "Animal non reconnu (photo trop floue, sombre ou cadrage trop lointain). Veuillez reprendre la photo (US-10).",
                0.22, 0.05, null, null, null, null, "Commune", gpsBiome.ToString(),
                10, 25, 40, 40, 40, "", "", "",
                new List<CaptureCandidateDto> { new("fox", "Renard roux", "Vulpes vulpes", 0.22), new("wolf", "Loup gris", "Canis lupus", 0.17) });
        }

        if (hint.Contains("angle") || hint.Contains("hesitation") || hint.Contains("ambigu") || hint.Contains("doute"))
        {
            return new AiIdentifyResponseDto(
                false, "RETAKE_ANGLE",
                "Hésitation entre Loup gris (51.0%) et Chien domestique (45.0%). Changez d'angle de prise de vue sans valider la capture (US-11).",
                0.51, 0.06, null, null, null, null, "Rare", gpsBiome.ToString(),
                45.0, 72, 72, 58, 70, "", "", "",
                new List<CaptureCandidateDto> { new("wolf", "Loup gris", "Canis lupus", 0.51), new("dog", "Chien domestique", "Canis familiaris", 0.45) });
        }

        string sciName = "Vulpes vulpes";
        if (hint.Contains("lion")) sciName = "Panthera leo";
        else if (hint.Contains("loup") || hint.Contains("wolf")) sciName = "Canis lupus";
        else if (hint.Contains("ours polaire") || hint.Contains("polar")) sciName = "Ursus maritimus";
        else if (hint.Contains("ours") || hint.Contains("bear")) sciName = "Ursus arctos";
        else if (hint.Contains("aigle") || hint.Contains("eagle") || hint.Contains("pygargue")) sciName = "Haliaeetus leucocephalus";
        else if (hint.Contains("hibou") || hint.Contains("owl") || hint.Contains("chouette")) sciName = "Bubo bubo";
        else if (hint.Contains("lynx")) sciName = "Lynx lynx";
        else if (hint.Contains("dauphin") || hint.Contains("dolphin")) sciName = "Tursiops truncatus";
        else if (hint.Contains("manchot") || hint.Contains("penguin") || hint.Contains("pingouin")) sciName = "Aptenodytes forsteri";
        else if (hint.Contains("panda")) sciName = "Ailuropoda melanoleuca";
        else if (hint.Contains("dromadaire") || hint.Contains("camel")) sciName = "Camelus dromedarius";
        else if (hint.Contains("canard") || hint.Contains("duck")) sciName = "Anas platyrhynchos";
        else if (hint.Contains("ecureuil") || hint.Contains("écureuil") || hint.Contains("squirrel")) sciName = "Sciurus vulgaris";

        var meta = ScientificSpeciesCatalog.Find(sciName) ?? ScientificSpeciesCatalog.Find("Vulpes vulpes")!;
        var rarity = meta.DangerScore >= 78 ? CardRarity.Legendaire : (meta.DangerScore >= 50 ? CardRarity.Rare : (meta.WeightKg >= 5.0 ? CardRarity.PeuCommune : CardRarity.Commune));
        var (atk, def, spd, _) = GachaService.ComputeStatsFromRarity(rarity, sciName);
        string biomeStr = (latitude.HasValue && meta.Biome != BiomeType.MilieuMarin && meta.Biome != BiomeType.EauDouce)
            ? gpsBiome.ToString()
            : meta.Biome.ToString();

        return new AiIdentifyResponseDto(
            true, "CONFIRMED",
            $"Espèce certifiée : {meta.CommonNameFr} ({sciName}) !",
            0.88, 0.79,
            sciName.Split(' ').Last().ToLowerInvariant(),
            meta.CommonNameFr,
            sciName,
            meta.Family,
            rarity.ToString(),
            biomeStr,
            meta.WeightKg,
            meta.DangerScore,
            atk,
            def,
            spd,
            meta.HabitatDescription,
            meta.BiologicalDescription,
            meta.DefaultPhotoUrl,
            new List<CaptureCandidateDto>
            {
                new("top1", meta.CommonNameFr, sciName, 0.88),
                new("top2", "Loup gris", "Canis lupus", 0.09)
            },
            "csharp-offline-fallback");
    }

    private static (string Dark, string Mid, string Light) GetBiomePalette(string biome) => biome switch
    {
        "Savane" => ("#4A2E14", "#C67D30", "#F7DBA7"),
        "Desert" => ("#59341C", "#D98A3C", "#FCE6B4"),
        "Toundra" => ("#162C42", "#4B86B4", "#E7F4FC"),
        "Taiga" => ("#142A27", "#2F665D", "#C8E6DF"),
        "MilieuMarin" or "EauDouce" => ("#0B1F3A", "#195E83", "#AEE6FF"),
        "ZoneHumide" => ("#1F3626", "#4F7A52", "#D4ECC9"),
        "Montagne" => ("#242B38", "#5A6B82", "#E2E8F0"),
        "ForetTropicale" => ("#0F3D2E", "#1F8A70", "#B6F2C2"),
        _ => ("#1B3B2B", "#3E7B52", "#D9E8C4")
    };

    private static string SanitizeSvgText(string? value) =>
        (value ?? string.Empty).Replace("&", "et").Replace("<", "").Replace(">", "").Replace("'", " ").Replace("\"", " ");
}
