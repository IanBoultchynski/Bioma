"""
BIOMA - Backend Python FastAPI (v3.0) :
- Chantier 1 : Intégration TukeCS/animal-classifier (106 classes + ~330 zero-shot animal_names.txt,
  contrôle optique netteté/luminosité US-10, marge d'ambiguïté Top-2 anti-triche US-11, mapping taxonomique US-12)
- Chantier 2 : Laboratoire CLIP (synergie cosinus inter-espèces US-42, cohérence hybride & visuel unique US-43,
  sémaphore de surcharge HTTP 503 pour rollback atomique US-44)
- Épique 3 & 12 : Clustering spatial DBSCAN des Hotspots Globe 3D (US-16, US-17) & visuels cohérents au biome (US-65)
"""

import asyncio
import base64
from contextlib import asynccontextmanager
import os
from typing import List, Optional

import httpx
from fastapi import FastAPI, HTTPException
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, Field

from .classifier_service import CLASSIFIER_INSTANCE
from .clip_lab_service import (
    LAB_SEMAPHORE,
    MAX_LAB_CONCURRENCY,
    compute_clip_synergy_and_coherence,
    compute_dbscan_hotspots,
    fuse_animal_images_with_clip,
    generate_biome_expedition_visual,
)
from .taxonomy_catalog import TAXONOMY_CATALOG, deduce_biome_from_coords

@asynccontextmanager
async def lifespan(_app: FastAPI):
    # Pré-charge OpenAI CLIP + cache texte au démarrage du conteneur (évite la latence à la 1re photo)
    if os.getenv("BIOMA_EAGER_LOAD", "1").lower() not in ("0", "false", "no", "off"):
        await asyncio.to_thread(CLASSIFIER_INSTANCE.try_initialize_models)
    yield


app = FastAPI(title="Bioma AI, Vision & Biodiversity API", version="3.0.0", lifespan=lifespan)

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)

GBIF_URL = "https://api.gbif.org/v1/occurrence/search"
INATURALIST_URL = "https://api.inaturalist.org/v1/observations"


# ============================================================================
# SCHÉMAS PYDANTIC
# ============================================================================
class IdentifyRequest(BaseModel):
    image_base64: str
    latitude: Optional[float] = None
    longitude: Optional[float] = None
    hint_animal: Optional[str] = None
    top_k: int = Field(default=3, ge=2, le=5)


class CandidateResult(BaseModel):
    animal: str
    common_name: str
    scientific_name: str
    confidence: float


class IdentifyResponse(BaseModel):
    success: bool
    status: str  # "CONFIRMED", "RETAKE_ANGLE", "UNRECOGNIZED"
    message: str
    confidence: float
    ambiguity_margin: float = 0.0
    animal: Optional[str] = None
    common_name: Optional[str] = None
    scientific_name: Optional[str] = None
    family: Optional[str] = None
    rarity: str = "Commune"
    detected_biome: str = "ForetTemperee"
    weight_kg: float = 10.0
    danger_score: int = 25
    base_attack: int = 40
    base_defense: int = 40
    base_speed: int = 40
    habitat: str = ""
    biology: str = ""
    image_url: str = ""
    candidates: List[CandidateResult] = []
    classifier_backend: str = "tuke-taxonomy-heuristic"


class ClipFusionRequest(BaseModel):
    parent_a_name: str
    parent_a_scientific: str
    parent_a_biome: str = "ForetTemperee"
    parent_a_weight_kg: float = 10.0
    parent_a_danger: int = 25
    parent_b_name: str
    parent_b_scientific: str
    parent_b_biome: str = "Savane"
    parent_b_weight_kg: float = 10.0
    parent_b_danger: int = 25
    hybrid_name: str
    hybrid_scientific: str
    use_catalyst_boost: bool = False
    simulate_overload: bool = False
    request_seed: str = "bioma"
    parent_a_image_url: Optional[str] = None
    parent_b_image_url: Optional[str] = None


class ClipFusionResponse(BaseModel):
    success: bool
    clip_synergy_score: float
    clip_coherence_score: float
    clip_stat_multiplier: float
    total_stat_multiplier: float
    synergy_explanation: str
    hybrid_prompt: str
    generated_image_url: str
    used_neural_clip: bool = False


class ExpeditionVisualRequest(BaseModel):
    species_name: str
    scientific_name: str
    biome: str
    hotspot_name: str
    season: str = "Hiver"


# ============================================================================
# ENDPOINTS
# ============================================================================
@app.get("/health")
async def health():
    return {
        "status": "healthy",
        "service": "Bioma Python AI (TukeCS/animal-classifier + CLIP + DBSCAN)",
        "model_ready": CLASSIFIER_INSTANCE._vision_model is not None,
        "classifier_backend": CLASSIFIER_INSTANCE.backend_mode,
        "supported_species_count": CLASSIFIER_INSTANCE.supported_species_count,
        "catalog_species_count": len(TAXONOMY_CATALOG),
        "lab_max_concurrency": MAX_LAB_CONCURRENCY,
        "connectors": ["GBIF API v1", "iNaturalist API v1", "TukeCS/animal-classifier", "CLIP Synergy"],
    }


@app.get("/api/search")
async def search_species(query: str = "Vulpes vulpes", limit: int = 3):
    results = []
    async with httpx.AsyncClient(timeout=5.0) as client:
        try:
            gbif_resp = await client.get(GBIF_URL, params={"q": query, "hasCoordinate": "true", "limit": limit})
            if gbif_resp.status_code == 200:
                for item in gbif_resp.json().get("results", []):
                    results.append(
                        {
                            "source": "GBIF",
                            "scientific_name": item.get("species") or item.get("scientificName") or query,
                            "country": item.get("country", "International"),
                            "latitude": item.get("decimalLatitude"),
                            "longitude": item.get("decimalLongitude"),
                        }
                    )
        except Exception:
            pass

        try:
            inat_resp = await client.get(
                INATURALIST_URL, params={"q": query, "quality_grade": "research", "per_page": limit}
            )
            if inat_resp.status_code == 200:
                for obs in inat_resp.json().get("results", []):
                    taxon = obs.get("taxon") or {}
                    results.append(
                        {
                            "source": "iNaturalist",
                            "scientific_name": taxon.get("name") or query,
                            "common_name": taxon.get("preferred_common_name") or query,
                            "place": obs.get("place_guess", "Terrain"),
                        }
                    )
        except Exception:
            pass

    return {"query": query, "count": len(results), "results": results}


@app.post("/api/identify", response_model=IdentifyResponse)
async def identify_animal(request: IdentifyRequest):
    """
    Épique 2 : Capture IRL & Reconnaissance Animale via TukeCS/animal-classifier (US-08 à US-12).
    """
    b64 = (request.image_base64 or "").strip()
    if "," in b64:
        b64 = b64.split(",", 1)[1]

    try:
        image_bytes = base64.b64decode(b64, validate=False)
        if not image_bytes:
            raise ValueError("Empty payload")
    except Exception:
        return IdentifyResponse(
            success=False,
            status="UNRECOGNIZED",
            message="Format d'image corrompu ou illisible. Veuillez reprendre la photo (US-10).",
            confidence=0.0,
            detected_biome=deduce_biome_from_coords(request.latitude, request.longitude),
        )

    outcome = await asyncio.to_thread(
        CLASSIFIER_INSTANCE.classify_image_bytes,
        image_bytes=image_bytes,
        latitude=request.latitude,
        longitude=request.longitude,
        hint_animal=request.hint_animal,
        top_k=request.top_k,
    )
    return IdentifyResponse(**outcome)


@app.post("/api/laboratory/fuse-clip", response_model=ClipFusionResponse)
async def fuse_with_clip(request: ClipFusionRequest):
    """
    Épique 7 : Laboratoire Hybride guidé par CLIP (US-41, US-42, US-43, US-44).
    """
    if request.simulate_overload or LAB_SEMAPHORE.locked():
        raise HTTPException(
            status_code=503,
            detail="Le Laboratoire IA est momentanément surchargé. Aucune ressource n'a été débitée (US-44).",
        )

    try:
        await asyncio.wait_for(LAB_SEMAPHORE.acquire(), timeout=0.25)
    except asyncio.TimeoutError as exc:
        raise HTTPException(
            status_code=503,
            detail="Capacité maximale du Laboratoire atteinte. Remboursement intégral déclenché (US-44).",
        ) from exc

    try:
        metrics = await asyncio.to_thread(
            compute_clip_synergy_and_coherence,
            species_a_name=request.parent_a_name,
            scientific_a=request.parent_a_scientific,
            biome_a=request.parent_a_biome,
            weight_a=request.parent_a_weight_kg,
            danger_a=request.parent_a_danger,
            species_b_name=request.parent_b_name,
            scientific_b=request.parent_b_scientific,
            biome_b=request.parent_b_biome,
            weight_b=request.parent_b_weight_kg,
            danger_b=request.parent_b_danger,
            use_catalyst_boost=request.use_catalyst_boost,
        )

        image_uri, visual_coherence, used_neural_fusion = await asyncio.to_thread(
            fuse_animal_images_with_clip,
            species_a_name=request.parent_a_name,
            scientific_a=request.parent_a_scientific,
            biome_a=request.parent_a_biome,
            parent_a_image_url=request.parent_a_image_url,
            species_b_name=request.parent_b_name,
            scientific_b=request.parent_b_scientific,
            biome_b=request.parent_b_biome,
            parent_b_image_url=request.parent_b_image_url,
            hybrid_name=request.hybrid_name,
            hybrid_scientific=request.hybrid_scientific,
            synergy_score=metrics["clip_synergy_score"],
            use_catalyst_boost=request.use_catalyst_boost,
            seed_token=request.request_seed,
        )

        final_coherence = visual_coherence if visual_coherence is not None else metrics["clip_coherence_score"]
        used_neural = bool(metrics["used_neural_clip"] or used_neural_fusion)

        return ClipFusionResponse(
            success=True,
            clip_synergy_score=metrics["clip_synergy_score"],
            clip_coherence_score=final_coherence,
            clip_stat_multiplier=metrics["clip_stat_multiplier"],
            total_stat_multiplier=metrics["total_stat_multiplier"],
            synergy_explanation=metrics["synergy_explanation"],
            hybrid_prompt=metrics["hybrid_prompt"],
            generated_image_url=image_uri,
            used_neural_clip=used_neural,
        )
    finally:
        LAB_SEMAPHORE.release()


@app.get("/api/expeditions/hotspots")
async def get_expedition_hotspots():
    """Épique 3 : Hotspots mondiaux calculés par clustering spatial DBSCAN (US-16, US-17)."""
    hotspots = compute_dbscan_hotspots()
    return {"count": len(hotspots), "hotspots": hotspots}


@app.post("/api/expeditions/visual")
async def create_expedition_visual(request: ExpeditionVisualRequest):
    """Épique 12 : Génère une photo souvenir d'expédition cohérente avec le biome réel de l'animal (US-65)."""
    visual_url = generate_biome_expedition_visual(
        species_name=request.species_name,
        scientific_name=request.scientific_name,
        biome=request.biome,
        hotspot_name=request.hotspot_name,
        season=request.season,
    )
    return {"biome": request.biome, "image_url": visual_url}
