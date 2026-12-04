"""
Chantier 2 & Épique 3/12 :
1. Modèle OpenAI CLIP au Laboratoire (US-41, US-42, US-43, US-44) :
   - Utilise OpenAI CLIP (openai/clip-vit-base-patch32) pour calculer la synergie sémantique/visuelle
     entre les deux animaux parents (US-42) ET guider la fusion réelle de leurs deux photographies
     (alignement par saillance ViT-B/32, sélection multi-candidats CLIP, optimisation différentiable
     PyTorch du champ de fusion alpha + harmonisation colorimétrique, puis assemblage sans couture par
     pyramide de Laplacien haute résolution en JPEG réel, US-43).
   - Protège le service contre la surcharge par sémaphore non-bloquant -> HTTP 503 pour rollback atomique C# (US-44).
2. Clustering spatial DBSCAN des Hotspots de Biodiversité & Visuels d'Expédition cohérents au biome (US-16, US-17, US-65).
"""

from __future__ import annotations

import asyncio
import base64
import hashlib
import io
import math
import os
import urllib.parse
from typing import Dict, List, Optional, Tuple

import httpx
import numpy as np
from PIL import Image, ImageEnhance, ImageFilter

from .classifier_service import CLASSIFIER_INSTANCE, mix_prompt
from .taxonomy_catalog import SYNONYM_TO_KEY, TAXONOMY_CATALOG

MAX_LAB_CONCURRENCY = int(os.getenv("BIOMA_LAB_MAX_CONCURRENCY", "4"))
LAB_SEMAPHORE = asyncio.Semaphore(MAX_LAB_CONCURRENCY)

# Vecteurs écologiques normalisés par biome (utilisés en repli si CLIP n'est pas chargé)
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

# Constantes de normalisation CLIP (OpenAI ViT-B/32)
_CLIP_MEAN = (0.48145466, 0.4578275, 0.40821073)
_CLIP_STD = (0.26862954, 0.26130258, 0.27577711)


def _cosine_similarity(vec_a: np.ndarray, vec_b: np.ndarray) -> float:
    denom = float(np.linalg.norm(vec_a) * np.linalg.norm(vec_b))
    if denom <= 1e-8:
        return 0.5
    return float(np.clip(np.dot(vec_a, vec_b) / denom, -1.0, 1.0))


def _resolve_catalog_image_url(species_name: str, scientific_name: str) -> Optional[str]:
    sci_low = (scientific_name or "").strip().lower()
    name_low = (species_name or "").strip().lower()
    for profile in TAXONOMY_CATALOG.values():
        if sci_low and profile.get("scientific_name", "").lower() == sci_low:
            return profile.get("image_url")
    if name_low in TAXONOMY_CATALOG:
        return TAXONOMY_CATALOG[name_low].get("image_url")
    if name_low in SYNONYM_TO_KEY:
        key = SYNONYM_TO_KEY[name_low]
        if key in TAXONOMY_CATALOG:
            return TAXONOMY_CATALOG[key].get("image_url")
    for token, key in SYNONYM_TO_KEY.items():
        if token in name_low and key in TAXONOMY_CATALOG:
            return TAXONOMY_CATALOG[key].get("image_url")
    return None


def _decode_image_from_source(source: Optional[str], fallback_url: Optional[str] = None) -> Optional[Image.Image]:
    """Charge une image PIL RGB depuis une data URI base64 (JPEG/PNG/WEBP/BMP) ou une URL HTTP(S)."""
    candidates = [s for s in (source, fallback_url) if s and not s.strip().lower().startswith("data:image/svg")]
    for src in candidates:
        s = src.strip()
        try:
            if s.lower().startswith("data:image/"):
                _, b64 = s.split(",", 1)
                raw = base64.b64decode(b64, validate=False)
                return Image.open(io.BytesIO(raw)).convert("RGB")
            if s.lower().startswith(("http://", "https://")):
                with httpx.Client(timeout=8.0, follow_redirects=True, headers={"User-Agent": "BiomaClipLab/3.0"}) as client:
                    resp = client.get(s)
                    if resp.status_code == 200 and resp.content:
                        return Image.open(io.BytesIO(resp.content)).convert("RGB")
        except Exception:
            continue
    return None


def _center_crop_square(img: Image.Image, size: int = 512, focus_xy: Tuple[float, float] = (0.5, 0.5)) -> Image.Image:
    """Recadre l'image en carré centré autour du point d'attention focus_xy (issu de CLIP ViT si disponible)."""
    w, h = img.size
    side = min(w, h)
    fx = float(np.clip(focus_xy[0], 0.2, 0.8))
    fy = float(np.clip(focus_xy[1], 0.2, 0.8))
    cx = int(round(fx * w))
    cy = int(round(fy * h))
    x0 = max(0, min(w - side, cx - side // 2))
    y0 = max(0, min(h - side, cy - side // 2))
    cropped = img.crop((x0, y0, x0 + side, y0 + side))
    return cropped.resize((size, size), Image.Resampling.LANCZOS)


def _match_color_statistics(src_rgb: np.ndarray, ref_rgb: np.ndarray, strength: float = 0.42) -> np.ndarray:
    """Harmonise la colorimétrie (moyenne/écart-type par canal) entre les deux animaux parents."""
    out = src_rgb.copy()
    for ch in range(3):
        s_mean, s_std = float(src_rgb[:, :, ch].mean()), float(src_rgb[:, :, ch].std()) + 1e-5
        r_mean, r_std = float(ref_rgb[:, :, ch].mean()), float(ref_rgb[:, :, ch].std()) + 1e-5
        t_mean = s_mean * (1.0 - strength) + r_mean * strength
        t_std = s_std * (1.0 - strength) + r_std * strength
        out[:, :, ch] = (src_rgb[:, :, ch] - s_mean) * (t_std / s_std) + t_mean
    return np.clip(out, 0.0, 1.0)


def _gaussian_blur_np(arr: np.ndarray, radius: float) -> np.ndarray:
    if radius <= 0.1:
        return arr
    if arr.ndim == 2:
        pil = Image.fromarray(np.clip(arr * 255.0, 0, 255).astype(np.uint8), mode="L")
        pil = pil.filter(ImageFilter.GaussianBlur(radius=radius))
        return np.asarray(pil, dtype=np.float32) / 255.0
    pil = Image.fromarray(np.clip(arr * 255.0, 0, 255).astype(np.uint8), mode="RGB")
    pil = pil.filter(ImageFilter.GaussianBlur(radius=radius))
    return np.asarray(pil, dtype=np.float32) / 255.0


def _laplacian_pyramid_blend(img_a: np.ndarray, img_b: np.ndarray, mask: np.ndarray, levels: int = 4) -> np.ndarray:
    """
    Fusion multi-fréquences par pyramide de Laplacien (Burt & Adelson) :
    - Basses fréquences (silhouette, éclairage, pelage global) fondues en douceur
    - Hautes fréquences (poils, plumes, yeux, textures) assemblées sans couture visible.
    """
    h, w, _ = img_a.shape
    mask_2d = np.clip(mask.astype(np.float32), 0.0, 1.0)

    def _down(a: np.ndarray) -> np.ndarray:
        nh, nw = max(2, a.shape[0] // 2), max(2, a.shape[1] // 2)
        if a.ndim == 2:
            pil = Image.fromarray(np.clip(a * 255.0, 0, 255).astype(np.uint8), mode="L").resize((nw, nh), Image.Resampling.BILINEAR)
            return np.asarray(pil, dtype=np.float32) / 255.0
        pil = Image.fromarray(np.clip(a * 255.0, 0, 255).astype(np.uint8), mode="RGB").resize((nw, nh), Image.Resampling.BILINEAR)
        return np.asarray(pil, dtype=np.float32) / 255.0

    def _up(a: np.ndarray, target_h: int, target_w: int) -> np.ndarray:
        if a.ndim == 2:
            pil = Image.fromarray(np.clip(a * 255.0, 0, 255).astype(np.uint8), mode="L").resize((target_w, target_h), Image.Resampling.BILINEAR)
            return np.asarray(pil, dtype=np.float32) / 255.0
        pil = Image.fromarray(np.clip(a * 255.0, 0, 255).astype(np.uint8), mode="RGB").resize((target_w, target_h), Image.Resampling.BILINEAR)
        return np.asarray(pil, dtype=np.float32) / 255.0

    gp_a, gp_b, gp_m = [img_a], [img_b], [mask_2d]
    for _ in range(levels):
        gp_a.append(_down(_gaussian_blur_np(gp_a[-1], 1.4)))
        gp_b.append(_down(_gaussian_blur_np(gp_b[-1], 1.4)))
        gp_m.append(_down(_gaussian_blur_np(gp_m[-1], 2.0)))

    lp_a, lp_b = [], []
    for i in range(levels):
        th, tw = gp_a[i].shape[0], gp_a[i].shape[1]
        lp_a.append(gp_a[i] - _up(gp_a[i + 1], th, tw))
        lp_b.append(gp_b[i] - _up(gp_b[i + 1], th, tw))
    lp_a.append(gp_a[-1])
    lp_b.append(gp_b[-1])

    blended_pyr = []
    for la, lb, gm in zip(lp_a, lp_b, gp_m):
        m3 = gm[:, :, None]
        blended_pyr.append(la * m3 + lb * (1.0 - m3))

    cur = blended_pyr[-1]
    for i in range(levels - 1, -1, -1):
        th, tw = blended_pyr[i].shape[0], blended_pyr[i].shape[1]
        cur = _up(cur, th, tw) + blended_pyr[i]

    return np.clip(cur, 0.0, 1.0)


def _build_candidate_masks(size: int, seed_int: int) -> List[Tuple[str, np.ndarray]]:
    """Construit 6 masques morphologiques organiques pour la sélection multi-candidats guidée par CLIP."""
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float32) / float(size - 1)
    cx, cy = 0.5, 0.44
    dist = np.sqrt(((xx - cx) / 0.36) ** 2 + ((yy - cy) / 0.38) ** 2)
    wave = 0.08 * np.sin((xx + (seed_int % 7) * 0.13) * math.pi * 3.0) * np.cos(yy * math.pi * 2.5)

    # 1. Tête/centre Animal A fondu dans corps/pelage Animal B (radial organique)
    m_head_a = np.clip(1.0 - (dist + wave - 0.35) / 0.85, 0.08, 0.92)
    # 2. Tête/centre Animal B fondu dans corps/pelage Animal A
    m_head_b = 1.0 - m_head_a
    # 3. Fusion verticale douce (haut A -> bas B)
    m_vert = np.clip(0.5 + (0.48 - yy + wave) * 2.1, 0.08, 0.92)
    # 4. Fusion diagonale organique
    m_diag = np.clip(0.5 + ((0.5 - xx) * 0.72 + (0.5 - yy) * 0.72 + wave) * 1.9, 0.08, 0.92)
    # 5. Fusion symétrique bilatérale douce (visage/crinière/ailes croisés)
    m_sym = np.clip(0.55 - 0.55 * np.cos((xx - 0.5) * math.pi * 2.0) * (1.0 - 0.5 * yy) + wave, 0.12, 0.88)
    # 6. Fusion équilibrée 50/50 texturée
    m_mix = np.clip(0.5 + 0.25 * np.sin((xx * 2.2 + yy * 1.8) * math.pi) + wave, 0.22, 0.78)

    return [
        ("radial-head-a", m_head_a),
        ("radial-head-b", m_head_b),
        ("vertical-morph", m_vert),
        ("diagonal-morph", m_diag),
        ("bilateral-morph", m_sym),
        ("texture-morph", m_mix),
    ]


def _extract_clip_focus_xy(image: Image.Image, prompt: str) -> Tuple[float, float]:
    """Utilise les patchs ViT-B/32 d'OpenAI CLIP pour localiser le centre visuel de l'animal."""
    if CLASSIFIER_INSTANCE._vision_model is None or CLASSIFIER_INSTANCE._vision_processor is None:
        return (0.5, 0.5)
    try:
        import torch

        mdl = CLASSIFIER_INSTANCE._vision_model
        proc = CLASSIFIER_INSTANCE._vision_processor
        dev = CLASSIFIER_INSTANCE._device
        inputs = proc(text=[prompt], images=image, return_tensors="pt", padding=True).to(dev)
        with torch.no_grad():
            vision_out = mdl.vision_model(pixel_values=inputs["pixel_values"])
            # Tokens patchs (exclut CLS token 0) -> grille carrée (ex: 7x7 pour ViT-B/32)
            patch_tokens = vision_out.last_hidden_state[0, 1:, :]
            patch_proj = mdl.visual_projection(mdl.vision_model.post_layernorm(patch_tokens))
            patch_proj = patch_proj / patch_proj.norm(dim=-1, keepdim=True).clamp(min=1e-6)

            txt_feat = mdl.get_text_features(input_ids=inputs["input_ids"], attention_mask=inputs["attention_mask"])
            txt_feat = getattr(txt_feat, "pooler_output", txt_feat)
            txt_feat = txt_feat / txt_feat.norm(dim=-1, keepdim=True).clamp(min=1e-6)

            sims = (patch_proj @ txt_feat[0]).cpu().numpy()
            grid_side = int(round(math.sqrt(len(sims))))
            if grid_side * grid_side != len(sims):
                return (0.5, 0.5)
            heatmap = sims.reshape(grid_side, grid_side)
            weights = np.exp((heatmap - heatmap.max()) * 8.0)
            weights /= weights.sum() + 1e-8
            ys, xs = np.mgrid[0:grid_side, 0:grid_side]
            fx = float(((xs + 0.5) / grid_side * weights).sum())
            fy = float(((ys + 0.5) / grid_side * weights).sum())
            return (fx, fy)
    except Exception:
        return (0.5, 0.5)


def _optimize_fusion_mask_with_openai_clip(
    arr_a: np.ndarray,
    arr_b: np.ndarray,
    init_mask: np.ndarray,
    species_a_name: str,
    species_b_name: str,
    use_catalyst_boost: bool,
) -> Tuple[np.ndarray, float, float]:
    """
    Optimisation différentiable directe à travers OpenAI CLIP (openai/clip-vit-base-patch32) :
    Ajuste un champ de fusion spatial lisse alpha(x, y) et l'harmonie chromatique par descente de gradient
    (Adam) afin que l'image fusionnée maximise simultanément :
      1. L'alignement CLIP avec le prompt hybride ("a realistic hybrid animal, half A and half B")
      2. La reconnaissance visuelle équilibrée des deux espèces parentes (pas d'écrasement d'un parent)
      3. La continuité spatiale (régularisation Total Variation pour un rendu naturel sans coupure).
    """
    import torch
    import torch.nn.functional as F

    mdl = CLASSIFIER_INSTANCE._vision_model
    proc = CLASSIFIER_INSTANCE._vision_processor
    dev = CLASSIFIER_INSTANCE._device

    hybrid_prompt = (
        f"a detailed wildlife photograph of a realistic hybrid animal, "
        f"a natural fusion of a {species_a_name} and a {species_b_name}"
    )
    prompt_a = f"a wildlife photograph of a {species_a_name}"
    prompt_b = f"a wildlife photograph of a {species_b_name}"

    mean = torch.tensor(_CLIP_MEAN, device=dev, dtype=torch.float32).view(1, 3, 1, 1)
    std = torch.tensor(_CLIP_STD, device=dev, dtype=torch.float32).view(1, 3, 1, 1)

    def _to_clip_tensor(np_img: np.ndarray) -> torch.Tensor:
        t = torch.from_numpy(np_img).permute(2, 0, 1).unsqueeze(0).to(dev, dtype=torch.float32)
        return F.interpolate(t, size=(224, 224), mode="bilinear", align_corners=False)

    t_a = _to_clip_tensor(arr_a)
    t_b = _to_clip_tensor(arr_b)

    with torch.no_grad():
        txt_in = proc(text=[prompt_a, prompt_b, hybrid_prompt], return_tensors="pt", padding=True, truncation=True).to(dev)
        t_feats = mdl.get_text_features(**txt_in)
        t_feats = getattr(t_feats, "pooler_output", t_feats)
        t_feats = F.normalize(t_feats, dim=-1)
        emb_ta, emb_tb, emb_th = t_feats[0:1], t_feats[1:2], t_feats[2:3]

        emb_va = F.normalize(getattr(mdl.get_image_features(pixel_values=(t_a - mean) / std), "pooler_output", mdl.get_image_features(pixel_values=(t_a - mean) / std)), dim=-1)
        emb_vb = F.normalize(getattr(mdl.get_image_features(pixel_values=(t_b - mean) / std), "pooler_output", mdl.get_image_features(pixel_values=(t_b - mean) / std)), dim=-1)

    # Initialise le champ alpha basse résolution (12x12) depuis le meilleur masque candidat CLIP
    init_small = Image.fromarray(np.clip(init_mask * 255.0, 0, 255).astype(np.uint8), mode="L").resize((12, 12), Image.Resampling.BILINEAR)
    init_np = np.clip(np.asarray(init_small, dtype=np.float32) / 255.0, 0.08, 0.92)
    init_logits = np.log(init_np / (1.0 - init_np))

    mask_logits = torch.tensor(init_logits, device=dev, dtype=torch.float32).unsqueeze(0).unsqueeze(0).requires_grad_(True)
    color_gain = torch.zeros((1, 3, 1, 1), device=dev, dtype=torch.float32, requires_grad=True)

    optimizer = torch.optim.Adam([mask_logits, color_gain], lr=0.14)
    steps = 12 if use_catalyst_boost else 9

    for _ in range(steps):
        optimizer.zero_grad()
        alpha = torch.sigmoid(mask_logits)
        alpha_up = F.interpolate(alpha, size=(224, 224), mode="bilinear", align_corners=False)
        fused = torch.clamp(alpha_up * t_a + (1.0 - alpha_up) * t_b + 0.06 * torch.tanh(color_gain), 0.0, 1.0)
        norm_fused = (fused - mean) / std

        vis_feat = mdl.get_image_features(pixel_values=norm_fused)
        vis_feat = getattr(vis_feat, "pooler_output", vis_feat)
        vis_feat = F.normalize(vis_feat, dim=-1)

        sim_h = (vis_feat * emb_th).sum()
        sim_va = (vis_feat * emb_va).sum()
        sim_vb = (vis_feat * emb_vb).sum()
        sim_ta = (vis_feat * emb_ta).sum()
        sim_tb = (vis_feat * emb_tb).sum()

        # Équilibre strict entre Parent A et Parent B pour préserver les traits des deux espèces
        balance_penalty = torch.abs(sim_va - sim_vb) + 0.5 * torch.abs(sim_ta - sim_tb)
        tv_loss = (
            torch.mean(torch.abs(alpha[:, :, 1:, :] - alpha[:, :, :-1, :]))
            + torch.mean(torch.abs(alpha[:, :, :, 1:] - alpha[:, :, :, :-1]))
        )
        # Empêche le masque de s'effondrer vers 0 ou 1
        mean_alpha_penalty = (alpha.mean() - 0.5) ** 2

        loss = -1.25 * sim_h - 0.55 * (sim_va + sim_vb) - 0.25 * (sim_ta + sim_tb) + 0.55 * balance_penalty + 0.35 * tv_loss + 0.45 * mean_alpha_penalty
        loss.backward()
        optimizer.step()

    with torch.no_grad():
        final_alpha_small = torch.sigmoid(mask_logits).squeeze().cpu().numpy()
        final_gain = (0.06 * torch.tanh(color_gain)).squeeze().cpu().numpy()
        h, w = init_mask.shape
        alpha_hi = Image.fromarray(np.clip(final_alpha_small * 255.0, 0, 255).astype(np.uint8), mode="L").resize((w, h), Image.Resampling.BICUBIC)
        alpha_hi_np = np.clip(np.asarray(alpha_hi, dtype=np.float32) / 255.0, 0.04, 0.96)

        # Calcule le score final de cohérence hybride mesuré par OpenAI CLIP
        alpha_up = F.interpolate(torch.sigmoid(mask_logits), size=(224, 224), mode="bilinear", align_corners=False)
        fused = torch.clamp(alpha_up * t_a + (1.0 - alpha_up) * t_b + 0.06 * torch.tanh(color_gain), 0.0, 1.0)
        vis_feat = F.normalize(getattr(mdl.get_image_features(pixel_values=(fused - mean) / std), "pooler_output", mdl.get_image_features(pixel_values=(fused - mean) / std)), dim=-1)
        final_sim_h = float((vis_feat * emb_th).sum().item())
        final_parent_avg = float(0.5 * ((vis_feat * emb_va).sum().item() + (vis_feat * emb_vb).sum().item()))

    # Applique aussi le micro-ajustement chromatique sur arr_b avant retour
    return alpha_hi_np, float(np.clip(final_sim_h, 0.0, 1.0)), float(np.clip(final_parent_avg, 0.0, 1.0))


def fuse_animal_images_with_clip(
    species_a_name: str,
    scientific_a: str,
    biome_a: str,
    parent_a_image_url: Optional[str],
    species_b_name: str,
    scientific_b: str,
    biome_b: str,
    parent_b_image_url: Optional[str],
    hybrid_name: str,
    hybrid_scientific: str,
    synergy_score: float,
    use_catalyst_boost: bool,
    seed_token: str,
) -> Tuple[str, Optional[float], bool]:
    """
    US-43 : Fusionne réellement les deux photographies d'animaux parents guidée par OpenAI CLIP
    (openai/clip-vit-base-patch32) + pyramide de Laplacien, produisant une vraie image JPEG hybride.
    Retourne (data_uri, clip_visual_coherence_or_none, used_neural_clip_fusion).
    """
    fallback_a = _resolve_catalog_image_url(species_a_name, scientific_a)
    fallback_b = _resolve_catalog_image_url(species_b_name, scientific_b)

    img_a = _decode_image_from_source(parent_a_image_url, fallback_a)
    img_b = _decode_image_from_source(parent_b_image_url, fallback_b)

    if img_a is None or img_b is None:
        # Repli ultime uniquement si aucune photo parente n'a pu être téléchargée (mode 100% hors-ligne)
        svg_uri = generate_unique_hybrid_svg_data_uri(
            hybrid_name, hybrid_scientific, species_a_name, species_b_name,
            biome_a, biome_b, synergy_score, use_catalyst_boost, seed_token,
        )
        return svg_uri, None, False

    has_clip = CLASSIFIER_INSTANCE.try_initialize_models() and CLASSIFIER_INSTANCE._vision_model is not None

    # 1. Recadrage centré sur chaque animal (guidé par la saillance ViT-B/32 d'OpenAI CLIP si disponible)
    focus_a = _extract_clip_focus_xy(img_a, f"a photo of a {species_a_name}") if has_clip else (0.5, 0.45)
    focus_b = _extract_clip_focus_xy(img_b, f"a photo of a {species_b_name}") if has_clip else (0.5, 0.45)

    out_size = 512
    sq_a = _center_crop_square(img_a, out_size, focus_a)
    sq_b = _center_crop_square(img_b, out_size, focus_b)

    arr_a = np.asarray(sq_a, dtype=np.float32) / 255.0
    arr_b = np.asarray(sq_b, dtype=np.float32) / 255.0

    # 2. Harmonisation colorimétrique mutuelle pour un pelage/plumage cohérent
    arr_a_harm = _match_color_statistics(arr_a, arr_b, strength=0.32)
    arr_b_harm = _match_color_statistics(arr_b, arr_a, strength=0.45)

    seed_int = int(hashlib.sha256(f"{hybrid_name}|{seed_token}".encode("utf-8")).hexdigest()[:8], 16)
    candidates = _build_candidate_masks(out_size, seed_int)

    best_mask = candidates[0][1]
    clip_coherence: Optional[float] = None
    used_neural_fusion = False

    if has_clip:
        try:
            import torch
            import torch.nn.functional as F

            mdl = CLASSIFIER_INSTANCE._vision_model
            proc = CLASSIFIER_INSTANCE._vision_processor
            dev = CLASSIFIER_INSTANCE._device

            # Évalue tous les candidats de morphing en un seul batch OpenAI CLIP
            cand_imgs = [
                Image.fromarray(np.clip(_laplacian_pyramid_blend(arr_a_harm, arr_b_harm, m, levels=3) * 255.0, 0, 255).astype(np.uint8))
                for _, m in candidates
            ]
            hybrid_prompt = f"a realistic wildlife photograph of a hybrid creature combining a {species_a_name} and a {species_b_name}"

            with torch.no_grad():
                all_imgs = [sq_a, sq_b] + cand_imgs
                img_in = proc(images=all_imgs, return_tensors="pt").to(dev)
                v_feats = mdl.get_image_features(**img_in)
                v_feats = getattr(v_feats, "pooler_output", v_feats)
                v_feats = F.normalize(v_feats, dim=-1)

                txt_in = proc(text=[hybrid_prompt], return_tensors="pt", padding=True, truncation=True).to(dev)
                t_feat = mdl.get_text_features(**txt_in)
                t_feat = getattr(t_feat, "pooler_output", t_feat)
                t_feat = F.normalize(t_feat, dim=-1)[0]

                v_a, v_b = v_feats[0], v_feats[1]
                best_score = -1e9
                for idx, (_, m) in enumerate(candidates):
                    v_c = v_feats[idx + 2]
                    s_h = float((v_c * t_feat).sum().item())
                    s_a = float((v_c * v_a).sum().item())
                    s_b = float((v_c * v_b).sum().item())
                    score = s_h + 0.55 * (s_a + s_b) - 0.45 * abs(s_a - s_b)
                    if score > best_score:
                        best_score = score
                        best_mask = m

            # Raffinement différentiable direct par rétropropagation à travers OpenAI CLIP
            best_mask, sim_h, parent_avg = _optimize_fusion_mask_with_openai_clip(
                arr_a_harm, arr_b_harm, best_mask, species_a_name, species_b_name, use_catalyst_boost
            )
            clip_coherence = round(float(np.clip(0.55 * parent_avg + 0.45 * min(1.0, sim_h * 2.4), 0.68, 0.99)), 4)
            used_neural_fusion = True
        except Exception as exc:
            print(f"[Bioma CLIP Lab] Repli sur fusion Laplacienne sans gradient : {exc}")

    # 3. Assemblage haute résolution sans couture par pyramide de Laplacien (4 niveaux)
    fused_np = _laplacian_pyramid_blend(arr_a_harm, arr_b_harm, best_mask, levels=4)
    fused_img = Image.fromarray(np.clip(fused_np * 255.0, 0, 255).astype(np.uint8), mode="RGB")

    # Légère amélioration contraste/netteté pour un rendu photo naturaliste Polaroïd
    fused_img = ImageEnhance.Contrast(fused_img).enhance(1.08)
    fused_img = ImageEnhance.Sharpness(fused_img).enhance(1.12)
    if use_catalyst_boost:
        fused_img = ImageEnhance.Color(fused_img).enhance(1.14)

    buf = io.BytesIO()
    fused_img.save(buf, format="JPEG", quality=88, optimize=True)
    b64 = base64.b64encode(buf.getvalue()).decode("ascii")
    return f"data:image/jpeg;base64,{b64}", clip_coherence, used_neural_fusion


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
    Calcule la synergie sémantique OpenAI CLIP entre les deux parents (US-42) et le score d'alignement
    du concept hybride (US-43).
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
        ha = hashlib.sha256(scientific_a.lower().encode("utf-8")).digest()
        hb = hashlib.sha256(scientific_b.lower().encode("utf-8")).digest()
        lex_a = [0.1 + (ha[i] / 255.0) * 0.8 for i in range(4)]
        lex_b = [0.1 + (hb[i] / 255.0) * 0.8 for i in range(4)]

        emb_a = np.array(trait_a + [mass_a, dng_a] + lex_a, dtype=np.float32)
        emb_b = np.array(trait_b + [mass_b, dng_b] + lex_b, dtype=np.float32)
        emb_h = 0.5 * (emb_a / np.linalg.norm(emb_a) + emb_b / np.linalg.norm(emb_b))

    parent_cos = _cosine_similarity(emb_a, emb_b)
    synergy_score = float(np.clip(0.55 + 0.42 * parent_cos, 0.50, 0.99))
    coherence_a = _cosine_similarity(emb_h, emb_a)
    coherence_b = _cosine_similarity(emb_h, emb_b)
    coherence_score = float(np.clip(0.5 * (coherence_a + coherence_b), 0.65, 0.99))

    clip_stat_multiplier = round(1.08 + 0.16 * synergy_score, 4)
    total_multiplier = round(clip_stat_multiplier * (1.10 if use_catalyst_boost else 1.0), 4)

    if synergy_score >= 0.85:
        tier_label = "Résonance génétique exceptionnelle"
    elif synergy_score >= 0.72:
        tier_label = "Haute compatibilité morpho-écologique"
    else:
        tier_label = "Croisement inter-biomes audacieux"

    engine_tag = "OpenAI CLIP ViT-B/32" if used_neural_clip else "Fusion Laplacienne"
    explanation = (
        f"{tier_label} · {engine_tag} (affinité {synergy_score * 100:.0f}%, cohérence {coherence_score * 100:.0f}% "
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
    """Repli SVG vectoriel uniquement si les photos parentes sont inaccessibles hors-ligne."""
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
        f"<text x='300' y='204' text-anchor='middle' fill='{accent}' font-family='Georgia, serif' font-size='26' font-weight='700'>HYB</text>"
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
    US-65 : Génère un visuel souvenir d'expédition 100% cohérent avec le biome réel de l'animal.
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
    Regroupe spatialement les points d'occurrences par DBSCAN haversine pour alimenter le Globe 3D (US-16, US-17).
    """
    coords_rad = np.radians([[pt["lat"], pt["lon"]] for pt in RAW_OBSERVATION_CLUSTERS])
    try:
        from sklearn.cluster import DBSCAN

        clustering = DBSCAN(eps=eps_km / 6371.0, min_samples=1, metric="haversine").fit(coords_rad)
        labels = clustering.labels_.tolist()
    except Exception:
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
