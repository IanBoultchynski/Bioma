FROM python:3.11-slim

WORKDIR /app

ENV PYTHONUNBUFFERED=1 \
    HF_HUB_DISABLE_XET=1 \
    HF_HUB_DISABLE_SYMLINKS_WARNING=1 \
    HF_HOME=/app/.cache/huggingface

COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY ./app ./app

# Pré-télécharge OpenAI CLIP et pré-calcule app/clip_text_embeds.npz pendant le build (sans || true silencieux)
RUN python -m app.precompute_clip_cache

# Au runtime : 100% hors-ligne pour CLIP (zéro latence réseau Hugging Face) + pré-chargement au démarrage
ENV BIOMA_CLIP_LOCAL_ONLY=1 \
    HF_HUB_OFFLINE=1 \
    TRANSFORMERS_OFFLINE=1 \
    BIOMA_EAGER_LOAD=1

EXPOSE 8000

CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000"]
