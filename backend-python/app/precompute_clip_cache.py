"""
Script exécuté pendant le `docker build` de bioma-python :
1. Télécharge OpenAI CLIP (openai/clip-vit-base-patch32) dans le cache local Hugging Face.
2. Pré-calcule et sauvegarde les embeddings texte CLIP de toutes les espèces dans app/clip_text_embeds.npz.
Résultat : démarrage du conteneur en ~2-3s sans aucun appel réseau ni calcul texte sur CPU.
"""

from app.classifier_service import CLASSIFIER_INSTANCE, TEXT_CACHE_FILE


def main() -> None:
    loaded = CLASSIFIER_INSTANCE.try_initialize_models()
    if not loaded:
        raise RuntimeError("Impossible de pré-télécharger ou initialiser OpenAI CLIP pendant le build Docker.")
    if not TEXT_CACHE_FILE.exists():
        raise RuntimeError(f"Le cache texte CLIP {TEXT_CACHE_FILE} n'a pas été généré.")
    print(f"[Precompute] OK : {CLASSIFIER_INSTANCE.backend_mode} + {TEXT_CACHE_FILE.name} prêts.")


if __name__ == "__main__":
    main()
