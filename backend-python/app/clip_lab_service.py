"""
Chantier 2 & Épique 3/12 :
1. Modèle CLIP au Laboratoire (US-41, US-42, US-43, US-44) :
   - CLIP calcule la similarité cosinus et la synergie sémantique/écologique entre les 2 espèces parentes
     afin de moduler les statistiques hybrides (US-42) et scorer la cohérence du prompt hybride (US-43).
   - Génère un visuel hybride unique déterministe/IA (US-43) au lieu de dupliquer la photo d'un parent.
   - Protège le service contre la surcharge par sémaphore non-bloquant -> HTTP 503 pour rollback atomique C# (US-44).
2. Clustering spatial DBSCAN des Hotspots de Biodiversité & Visuels d'Expédition cohérents au biome (US-16, US-17, US-65).
"""

from __future__ import annotations

import asyncio
import hashlib
import math
import os
import urllib.parse
from typing import Dict, List, Optional, Tuple

import numpy as np

from .classifier_service import CLASSIFIER_INSTANCE, mix_prompt

MAX_LAB_CONCURRENCY = int(os.getenv("BIOMA_LAB_MAX_CONCURRENCY", "4"))
LAB_SEMAPHORE = asyncio.Semaphore(MAX_LAB_CONCURRENCY)

# Vecteurs écologiques normalisés par biome (utilisés en complément ou repli déterministe de CLIP)
BIOME_TRAIT_VECTORS: Dict[str, List[float]] = {
    "ForetTemperee": [0.75, 0.55, 0.45, 0.60, 0.30, 0.50],
    "ForetTropicale": [0.90, 0.85, 0.30, 0.75, 0.25, 0.70],
    "Savane": [0.40, 0.90, 0.20, 0.85, 0.15, 0.80],
    "Desert": [0.10, 0.98, 0.05, 0.70, 0.10, 0.65],
    "Toundra": [0.15, 0.05, 0.98, 0.65, 0.55, 0.60],
    "Taiga": [0.60, 0.20, 0.88, 0.70, 0.35, 0.65],
    "EauDouce": [0.55, 0.50, 0.50, 0.45, 0.92, 0.55],
    "MilieuMarin": [0.20, 0.45, 0.60, 0.55, 1.00, 0.75],
    "ZoneHumide": [0.70, 0.70, 0.35, 0.55, 0.85, 0.60],
    "Montagne": [0.35, 0.30, 0.82, 0.80, 0.25, 0.75],
    "ZoneUrbaine": [0.45, 0.55, 0.45, 0.50, 0.20, 0.45],
}

BIOME_PALETTES: Dict[str, Tuple[str, str, str]] = {
    "ForetTemperee": ("#1B3B2B", "#3E7B52", "#D9E8C4"),
    "ForetTropicale": ("#0F3D2E", "#1F8A70", "#B6F2C2"),
    "Savane": ("#4A2E14", "#C67D30", "#F7DBA7"),
    "Desert": ("#59341C", "#D98A3C", "#FCE6B4"),
    "Toundra": ("#162C42", "#4B86B4", "#E7F4FC"),
    "Taiga": ("#142A27", "#2F665D", "#C8E6DF"),
    "EauDouce": ("#13334C", "#2E7DAF", "#C9ECFF"),
    "MilieuMarin": ("#0B1F3A", "#195E83", "#AEE6FF"),
    "ZoneHumide": ("#1F3626", "#4F7A52", "#D4ECC9"),
    "Montagne": ("#242B38", "#5A6B82", "#E2E8F0"),
    "ZoneUrbaine": ("#262930", "#5C6470", "#DCE1E8"),
}


def _cosine_similarity(vec_a: np.ndarray, vec_b: np.ndarray) -> float:
    denom = float(np.linalg.norm(vec_a) * np.linalg.norm(vec_b))
    if denom <= 1e-8:
        return 0.5
    return float(np.clip(np.dot(vec_a, vec_b) / denom, -1.0, 1.0))


def compute_clip_synergy_and_coherence(
    species_a_name: str,
    scientific_a: str,
    biome_a: str,
    weight_a: float,
    danger_a: int,
    species_b_name: str,
    scientific_b: str,
    biome_b: str,
    weight_b: float,
    danger_b: int,
    use_catalyst_boost: bool = False,
) -> dict:
    """
    Calcule la synergie sémantique CLIP entre les deux parents (US-42) et le score d'alignement
    du concept hybride (US-43).
    Utilise les embeddings texte CLIP réels si le modèle est chargé, sinon des embeddings
    taxonomiques-écologiques normalisés déterministes dans R^12.
    """
    prompt_a = f"a photo of a {species_a_name} ({scientific_a}) adapted to {biome_a} habitat."
    prompt_b = f"a photo of a {species_b_name} ({scientific_b}) adapted to {biome_b} habitat."
    hybrid_text = mix_prompt(species_a_name.lower(), species_b_name.lower())

    used_neural_clip = False
    if CLASSIFIER_INSTANCE.try_initialize_models() and CLASSIFIER_INSTANCE._vision_model is not None:
        try:
            import torch

            proc = CLASSIFIER_INSTANCE._vision_processor
            mdl = CLASSIFIER_INSTANCE._vision_model
            dev = CLASSIFIER_INSTANCE._device
            tokens = proc(text=[prompt_a, prompt_b, hybrid_text], return_tensors="pt", padding=True, truncation=True).to(dev)
            with torch.no_grad():
                t_feats = mdl.get_text_features(**tokens)
                t_feats = getattr(t_feats, "pooler_output", t_feats)
                arr = t_feats.cpu().numpy().astype(np.float32)
            emb_a, emb_b, emb_h = arr[0], arr[1], arr[2]
            used_neural_clip = True
        except Exception:
            used_neural_clip = False

    if not used_neural_clip:
        trait_a = BIOME_TRAIT_VECTORS.get(biome_a, BIOME_TRAIT_VECTORS["ForetTemperee"])
        trait_b = BIOME_TRAIT_VECTORS.get(biome_b, BIOME_TRAIT_VECTORS["ForetTemperee"])
        mass_a = math.tanh(math.log10(max(0.05, weight_a) + 1.0) / 3.0)
        mass_b = math.tanh(math.log10(max(0.05, weight_b) + 1.0) / 3.0)
        dng_a = np.clip(danger_a / 100.0, 0.05, 1.0)
        dng_b = np.clip(danger_b / 100.0, 0.05, 1.0)
        # Signature lexicale déterministe stable (hash SHA-256 -> 4 composantes dans [0.1, 0.9])
        ha = hashlib.sha256(scientific_a.lower().encode("utf-8")).digest()
        hb = hashlib.sha256(scientific_b.lower().encode("utf-8")).digest()
        lex_a = [0.1 + (ha[i] / 255.0) * 0.8 for i in range(4)]
        lex_b = [0.1 + (hb[i] / 255.0) * 0.8 for i in range(4)]

        emb_a = np.array(trait_a + [mass_a, dng_a] + lex_a, dtype=np.float32)
        emb_b = np.array(trait_b + [mass_b, dng_b] + lex_b, dtype=np.float32)
        emb_h = 0.5 * (emb_a / np.linalg.norm(emb_a) + emb_b / np.linalg.norm(emb_b))

    parent_cos = _cosine_similarity(emb_a, emb_b)
    # Une similarité modérée-haute (complémentarité morpho-écologique) maximise la synergie hybride
    synergy_score = float(np.clip(0.55 + 0.42 * parent_cos, 0.50, 0.99))
    coherence_a = _cosine_similarity(emb_h, emb_a)
    coherence_b = _cosine_similarity(emb_h, emb_b)
    coherence_score = float(np.clip(0.5 * (coherence_a + coherence_b), 0.65, 0.99))

    # Multiplicateur CLIP de base entre 1.08 et 1.24 (+10% additionnel côté catalyseur US-41)
    clip_stat_multiplier = round(1.08 + 0.16 * synergy_score, 4)
    total_multiplier = round(clip_stat_multiplier * (1.10 if use_catalyst_boost else 1.0), 4)

    if synergy_score >= 0.85:
        tier_label = "Résonance génétique exceptionnelle"
    elif synergy_score >= 0.72:
        tier_label = "Haute compatibilité morpho-écologique"
    else:
        tier_label = "Croisement inter-biomes audacieux"

    explanation = (
        f"{tier_label} (affinité CLIP {synergy_score * 100:.0f}%, cohérence hybride {coherence_score * 100:.0f}% "
        f"-> bonus stats x{total_multiplier:.2f})."
    )

    return {
        "clip_synergy_score": round(synergy_score, 4),
        "clip_coherence_score": round(coherence_score, 4),
        "clip_stat_multiplier": clip_stat_multiplier,
        "total_stat_multiplier": total_multiplier,
        "synergy_explanation": explanation,
        "hybrid_prompt": hybrid_text,
        "used_neural_clip": used_neural_clip,
    }


def generate_unique_hybrid_svg_data_uri(
    hybrid_name: str,
    scientific_name: str,
    parent_a_name: str,
    parent_b_name: str,
    biome_a: str,
    biome_b: str,
    synergy_score: float,
    use_catalyst_boost: bool,
    seed_token: str,
) -> str:
    """
    US-43 : Génère une illustration vectorielle procédurale unique (data:image/svg+xml) propre à chaque
    créature hybride combinant les palettes de biomes des deux parents, une double aura géométrique
    génétique unique dérivée du hash SHA-256 de la fusion, et l'empreinte de synergie CLIP.
    """
    digest = hashlib.sha256(f"{hybrid_name}|{parent_a_name}|{parent_b_name}|{seed_token}".encode("utf-8")).hexdigest()
    c1_dark, c1_mid, c1_light = BIOME_PALETTES.get(biome_a, BIOME_PALETTES["ForetTemperee"])
    c2_dark, c2_mid, c2_light = BIOME_PALETTES.get(biome_b, BIOME_PALETTES["Savane"])
    accent = "#F6D365" if use_catalyst_boost else c1_light

    r1 = 78 + (int(digest[0:2], 16) % 34)
    r2 = 52 + (int(digest[2:4], 16) % 28)
    rot = int(digest[4:6], 16) % 180
    crest_pts = []
    for idx in range(8):
        angle = (math.pi * 2 * idx) / 8.0
        rad = r1 if idx % 2 == 0 else r2
        px = 300 + math.cos(angle) * rad
        py = 195 + math.sin(angle) * rad
        crest_pts.append(f"{px:.1f},{py:.1f}")
    polygon_points = " ".join(crest_pts)

    safe_title = (hybrid_name or "Hybride").replace("&", "et").replace("<", "").replace(">", "").replace("'", " ")
    safe_sci = (scientific_name or "Hybridus").replace("&", "et").replace("<", "").replace(">", "").replace("'", " ")
    safe_parents = f"{parent_a_name} x {parent_b_name}".replace("&", "et").replace("<", "").replace(">", "").replace("'", " ")
    dna_code = digest[:10].upper()

    svg = (
        f"<svg xmlns='http://www.w3.org/2000/svg' width='600' height='480' viewBox='0 0 600 480'>"
        f"<defs>"
        f"<linearGradient id='bg' x1='0' y1='0' x2='1' y2='1'>"
        f"<stop offset='0%' stop-color='{c1_dark}'/>"
        f"<stop offset='52%' stop-color='{c1_mid}'/>"
        f"<stop offset='100%' stop-color='{c2_dark}'/>"
        f"</linearGradient>"
        f"<radialGradient id='aura' cx='50%' cy='42%' r='48%'>"
        f"<stop offset='0%' stop-color='{accent}' stop-opacity='0.78'/>"
        f"<stop offset='55%' stop-color='{c2_mid}' stop-opacity='0.35'/>"
        f"<stop offset='100%' stop-color='{c1_dark}' stop-opacity='0'/>"
        f"</radialGradient>"
        f"</defs>"
        f"<rect width='600' height='480' fill='url(#bg)'/>"
        f"<circle cx='300' cy='195' r='165' fill='url(#aura)'/>"
        f"<path d='M0 370 Q160 315 310 355 T600 335 L600 480 L0 480 Z' fill='{c2_dark}' opacity='0.72'/>"
        f"<path d='M0 405 Q210 355 390 395 T600 380 L600 480 L0 480 Z' fill='{c1_dark}' opacity='0.88'/>"
        f"<g transform='rotate({rot} 300 195)'>"
        f"<circle cx='300' cy='195' r='{r1 + 18}' fill='none' stroke='{accent}' stroke-width='1.6' stroke-dasharray='8 6' opacity='0.65'/>"
        f"<polygon points='{polygon_points}' fill='{c2_mid}' fill-opacity='0.32' stroke='{accent}' stroke-width='2.4'/>"
        f"</g>"
        f"<circle cx='300' cy='195' r='44' fill='{c1_dark}' fill-opacity='0.78' stroke='{c2_light}' stroke-width='2'/>"
        f"<text x='300' y='204' text-anchor='middle' fill='{accent}' font-family='Georgia, serif' font-size='26' font-weight='700'>ADN</text>"
        f"<text x='300' y='378' text-anchor='middle' fill='#F7F4EB' font-family='Georgia, serif' font-size='25' font-weight='700'>{safe_title}</text>"
        f"<text x='300' y='404' text-anchor='middle' fill='{c1_light}' font-family='sans-serif' font-style='italic' font-size='14'>{safe_sci}</text>"
        f"<text x='300' y='432' text-anchor='middle' fill='#D5E3DA' font-family='sans-serif' font-size='12'>{safe_parents} · CLIP {int(synergy_score * 100)}% · #{dna_code}</text>"
        f"</svg>"
    )
    return "data:image/svg+xml;utf8," + urllib.parse.quote(svg)


def generate_biome_expedition_visual(
    species_name: str,
    scientific_name: str,
    biome: str,
    hotspot_name: str,
    season: str,
) -> str:
    """
    US-65 : Génère un visuel souvenir d'expédition 100% cohérent avec le biome réel de l'animal
    (ex: banquise polaire pour Toundra, dunes dorées pour Désert, canopée humide pour Forêt Tropicale).
    """
    dark, mid, light = BIOME_PALETTES.get(biome, BIOME_PALETTES["ForetTemperee"])
    safe_sp = (species_name or "Espèce").replace("&", "et").replace("<", "").replace(">", "").replace("'", " ")
    safe_hs = (hotspot_name or "Expédition").replace("&", "et").replace("<", "").replace(">", "").replace("'", " ")
    safe_season = (season or "Saison").replace("'", " ")

    if biome == "Toundra":
        horizon = f"<polygon points='0,340 120,250 240,325 380,220 510,315 600,265 600,460 0,460' fill='{light}' opacity='0.85'/>"
    elif biome == "Desert":
        horizon = f"<path d='M0 330 Q170 265 340 325 T600 295 L600 460 L0 460 Z' fill='{mid}' opacity='0.9'/>"
    elif biome in ("MilieuMarin", "EauDouce", "ZoneHumide"):
        horizon = (
            f"<path d='M0 300 Q100 278 200 300 T400 300 T600 300 L600 460 L0 460 Z' fill='{mid}' opacity='0.82'/>"
            f"<path d='M0 338 Q120 318 240 338 T480 338 T600 338 L600 460 L0 460 Z' fill='{dark}' opacity='0.9'/>"
        )
    elif biome == "Montagne":
        horizon = f"<polygon points='0,360 150,190 290,320 430,165 600,350 600,460 0,460' fill='{mid}' opacity='0.88'/>"
    else:
        horizon = f"<path d='M0 320 Q180 265 360 315 T600 290 L600 460 L0 460 Z' fill='{mid}' opacity='0.85'/>"

    svg = (
        f"<svg xmlns='http://www.w3.org/2000/svg' width='600' height='460' viewBox='0 0 600 460'>"
        f"<defs><linearGradient id='sky' x1='0' y1='0' x2='0' y2='1'>"
        f"<stop offset='0%' stop-color='{dark}'/><stop offset='100%' stop-color='{mid}'/>"
        f"</linearGradient></defs>"
        f"<rect width='600' height='460' fill='url(#sky)'/>"
        f"<circle cx='465' cy='115' r='42' fill='{light}' opacity='0.82'/>"
        f"{horizon}"
        f"<rect x='36' y='348' width='528' height='84' rx='12' fill='{dark}' fill-opacity='0.84' stroke='{light}' stroke-opacity='0.45'/>"
        f"<text x='300' y='382' text-anchor='middle' fill='#F7F4EB' font-family='Georgia, serif' font-size='22' font-weight='700'>{safe_sp}</text>"
        f"<text x='300' y='410' text-anchor='middle' fill='{light}' font-family='sans-serif' font-size='13'>{safe_hs} · Biome {biome} · {safe_season}</text>"
        f"</svg>"
    )
    return "data:image/svg+xml;utf8," + urllib.parse.quote(svg)


# ============================================================================
# CLUSTERING DBSCAN DES HOTSPOTS MONDIAUX DE BIODIVERSITÉ (US-16, US-17, US-19)
# ============================================================================
RAW_OBSERVATION_CLUSTERS = [
    # Hiver
    {"lat": 68.9, "lon": 18.9, "biome": "Toundra", "season": "Hiver", "region": "Tromsø & Svalbard (Norvège)", "name": "Fjords Arctiques du Svalbard"},
    {"lat": 69.2, "lon": 19.3, "biome": "Toundra", "season": "Hiver", "region": "Tromsø & Svalbard (Norvège)", "name": "Fjords Arctiques du Svalbard"},
    {"lat": 61.5, "lon": 23.8, "biome": "Taiga", "season": "Hiver", "region": "Laponie & Carélie (Finlande)", "name": "Taïga Boréale de Carélie"},
    {"lat": 61.8, "lon": 24.1, "biome": "Taiga", "season": "Hiver", "region": "Laponie & Carélie (Finlande)", "name": "Taïga Boréale de Carélie"},
    {"lat": 27.9, "lon": 86.9, "biome": "Montagne", "season": "Hiver", "region": "Himalaya & Ladakh", "name": "Crêtes Glaciaires de l'Himalaya"},
    {"lat": -3.4, "lon": -62.2, "biome": "ForetTropicale", "season": "Hiver", "region": "Bassin de l'Amazone (Brésil)", "name": "Canopée Primaire d'Amazonie"},
    # Printemps
    {"lat": 46.2, "lon": 6.1, "biome": "ForetTemperee", "season": "Printemps", "region": "Massif du Jura & Alpes (France)", "name": "Clairières Tempérées du Jura"},
    {"lat": 46.5, "lon": 6.3, "biome": "ForetTemperee", "season": "Printemps", "region": "Massif du Jura & Alpes (France)", "name": "Clairières Tempérées du Jura"},
    {"lat": 43.5, "lon": 4.6, "biome": "ZoneHumide", "season": "Printemps", "region": "Delta du Rhône (France)", "name": "Lagunes Sauvages de Camargue"},
    {"lat": 30.6, "lon": 103.0, "biome": "Montagne", "season": "Printemps", "region": "Sichuan (Chine)", "name": "Sanctuaire des Bambous du Sichuan"},
    # Été
    {"lat": -2.3, "lon": 34.8, "biome": "Savane", "season": "Ete", "region": "Tanzanie & Kenya", "name": "Plaines Dorées du Serengeti"},
    {"lat": -2.5, "lon": 35.1, "biome": "Savane", "season": "Ete", "region": "Tanzanie & Kenya", "name": "Plaines Dorées du Serengeti"},
    {"lat": -18.3, "lon": 147.7, "biome": "MilieuMarin", "season": "Ete", "region": "Mer de Corail (Australie)", "name": "Récifs Pélagiques du Pacifique"},
    {"lat": 24.2, "lon": 5.5, "biome": "Desert", "season": "Ete", "region": "Hoggar & Sahara", "name": "Ergs Dorés du Hoggar"},
    # Automne
    {"lat": 45.8, "lon": -78.7, "biome": "EauDouce", "season": "Automne", "region": "Parc Algonquin (Canada)", "name": "Lacs & Rivières d'Algonquin"},
    {"lat": 44.6, "lon": -110.5, "biome": "Montagne", "season": "Automne", "region": "Yellowstone (États-Unis)", "name": "Vallées Sauvages de Yellowstone"},
    {"lat": 48.8, "lon": 2.35, "biome": "ZoneUrbaine", "season": "Automne", "region": "Corridors Écologiques d'Europe", "name": "Parcs & Refuges Périurbains"},
]


def compute_dbscan_hotspots(eps_km: float = 180.0) -> List[dict]:
    """
    Regroupe spatialement les points d'occurrences par DBSCAN haversine (ou agrégation géodésique
    si scikit-learn n'est pas installé) pour alimenter le Globe 3D (US-16, US-17).
    """
    coords_rad = np.radians([[pt["lat"], pt["lon"]] for pt in RAW_OBSERVATION_CLUSTERS])
    try:
        from sklearn.cluster import DBSCAN

        clustering = DBSCAN(eps=eps_km / 6371.0, min_samples=1, metric="haversine").fit(coords_rad)
        labels = clustering.labels_.tolist()
    except Exception:
        # Regroupement équivalent par proximité angulaire si sklearn absent
        labels = []
        centers: List[np.ndarray] = []
        for c in coords_rad:
            assigned = -1
            for idx, ref in enumerate(centers):
                if float(np.linalg.norm(c - ref)) * 6371.0 <= eps_km:
                    assigned = idx
                    break
            if assigned == -1:
                assigned = len(centers)
                centers.append(c)
            labels.append(assigned)

    grouped: Dict[int, List[dict]] = {}
    for lbl, item in zip(labels, RAW_OBSERVATION_CLUSTERS):
        grouped.setdefault(int(lbl), []).append(item)

    hotspots = []
    for cluster_id, pts in grouped.items():
        first = pts[0]
        mean_lat = round(float(np.mean([p["lat"] for p in pts])), 4)
        mean_lon = round(float(np.mean([p["lon"] for p in pts])), 4)
        density = min(99, 72 + len(pts) * 11 + (cluster_id * 3) % 12)
        hotspots.append(
            {
                "cluster_id": cluster_id,
                "name": first["name"],
                "country_or_region": first["region"],
                "latitude": mean_lat,
                "longitude": mean_lon,
                "biome": first["biome"],
                "active_season": first["season"],
                "species_density_score": density,
            }
        )
    return hotspots
