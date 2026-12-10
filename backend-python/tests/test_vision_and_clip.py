import base64
import io
import sys
import pathlib
import unittest

import numpy as np
from PIL import Image, ImageDraw

ROOT = pathlib.Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app.classifier_service import BiomaAnimalClassifier
from app.clip_lab_service import (
    compute_clip_synergy_and_coherence,
    compute_dbscan_hotspots,
    fuse_animal_images_with_clip,
    generate_biome_expedition_visual,
    generate_unique_hybrid_svg_data_uri,
)


def _jpeg_bytes(color=(180, 95, 45), draw_detail=True) -> bytes:
    img = Image.new("RGB", (140, 140), color)
    if draw_detail:
        d = ImageDraw.Draw(img)
        d.rectangle([18, 18, 122, 122], outline=(250, 240, 210), width=5)
        d.line([20, 70, 120, 70], fill=(40, 20, 10), width=4)
    buf = io.BytesIO()
    img.save(buf, format="JPEG")
    return buf.getvalue()


class TestVisionAndClip(unittest.TestCase):
    def setUp(self):
        self.clf = BiomaAnimalClassifier()

    def test_tuke_catalog_loads_over_400_species(self):
        self.assertGreaterEqual(self.clf.supported_species_count, 400)
        self.assertEqual(self.clf.parent_map.get("golden eagle"), "eagle")

    def test_us10_rejects_dark_and_blurry_images(self):
        dark_res = self.clf.classify_image_bytes(_jpeg_bytes((2, 2, 2), draw_detail=False))
        self.assertFalse(dark_res["success"])
        self.assertEqual(dark_res["status"], "UNRECOGNIZED")

        flat_blur = self.clf.classify_image_bytes(_jpeg_bytes((120, 120, 120), draw_detail=False))
        self.assertFalse(flat_blur["success"])
        self.assertEqual(flat_blur["status"], "UNRECOGNIZED")

    def test_us11_ambiguity_margin_requests_retake_angle(self):
        res = self.clf.classify_image_bytes(_jpeg_bytes(), hint_animal="wolf angle")
        self.assertFalse(res["success"])
        self.assertEqual(res["status"], "RETAKE_ANGLE")
        self.assertLess(res["ambiguity_margin"], 0.12)
        self.assertGreaterEqual(len(res["candidates"]), 2)

    def test_us08_us09_us12_confirmed_capture_with_valid_csharp_biome(self):
        res = self.clf.classify_image_bytes(_jpeg_bytes(), latitude=43.2, longitude=5.4, hint_animal="dolphin")
        self.assertTrue(res["success"])
        self.assertEqual(res["status"], "CONFIRMED")
        self.assertEqual(res["common_name"], "Grand dauphin")
        self.assertEqual(res["detected_biome"], "MilieuMarin")  # Correspond exactement à l'enum C# BiomeType
        self.assertGreater(res["weight_kg"], 100.0)
        self.assertTrue(len(res["biology"]) > 20)

    def test_us41_us42_us43_clip_synergy_and_unique_hybrid_art(self):
        base = compute_clip_synergy_and_coherence(
            "Renard roux", "Vulpes vulpes", "ForetTemperee", 7.5, 25,
            "Loup gris", "Canis lupus", "Taiga", 45.0, 72,
            use_catalyst_boost=False,
        )
        boosted = compute_clip_synergy_and_coherence(
            "Renard roux", "Vulpes vulpes", "ForetTemperee", 7.5, 25,
            "Loup gris", "Canis lupus", "Taiga", 45.0, 72,
            use_catalyst_boost=True,
        )
        self.assertGreaterEqual(base["clip_synergy_score"], 0.50)
        self.assertAlmostEqual(boosted["total_stat_multiplier"], round(base["clip_stat_multiplier"] * 1.10, 4), places=3)

        svg1 = generate_unique_hybrid_svg_data_uri("Renard x Loup", "Hybridus vulpes-lupus", "Renard", "Loup", "ForetTemperee", "Taiga", base["clip_synergy_score"], False, "seed-1")
        svg2 = generate_unique_hybrid_svg_data_uri("Renard x Loup", "Hybridus vulpes-lupus", "Renard", "Loup", "ForetTemperee", "Taiga", base["clip_synergy_score"], True, "seed-2")
        self.assertTrue(svg1.startswith("data:image/svg+xml;utf8,"))
        self.assertNotEqual(svg1, svg2)

        # Fusion réelle de 2 images d'animaux -> JPEG fusionné (512x512 RGB distinct de chaque parent)
        parent_a_uri = "data:image/jpeg;base64," + base64.b64encode(_jpeg_bytes((200, 95, 35), draw_detail=True)).decode("ascii")
        parent_b_uri = "data:image/jpeg;base64," + base64.b64encode(_jpeg_bytes((40, 110, 195), draw_detail=True)).decode("ascii")
        fused_uri, _, _ = fuse_animal_images_with_clip(
            "Renard roux", "Vulpes vulpes", "ForetTemperee", parent_a_uri,
            "Loup gris", "Canis lupus", "Taiga", parent_b_uri,
            "Renard x Loup", "Hybridus vulpes-lupus", base["clip_synergy_score"], True, "seed-img-1",
        )
        self.assertTrue(fused_uri.startswith("data:image/jpeg;base64,"))
        fused_bytes = base64.b64decode(fused_uri.split(",", 1)[1])
        fused_img = Image.open(io.BytesIO(fused_bytes))
        self.assertEqual(fused_img.size, (512, 512))
        arr = np.asarray(fused_img, dtype=np.float32)
        self.assertGreater(float(arr.std()), 5.0)

    def test_us16_us17_us65_dbscan_hotspots_and_biome_visual(self):
        hotspots = compute_dbscan_hotspots()
        self.assertGreaterEqual(len(hotspots), 10)
        seasons = {h["active_season"] for h in hotspots}
        self.assertEqual(seasons, {"Printemps", "Ete", "Automne", "Hiver"})

        vis = generate_biome_expedition_visual("Manchot empereur", "Aptenodytes forsteri", "Toundra", "Fjords du Svalbard", "Hiver")
        self.assertTrue(vis.startswith("data:image/svg+xml;utf8,"))
        self.assertIn("Toundra", vis)


if __name__ == "__main__":
    unittest.main()
