// Révélation du tirage : l'image de l'espèce est collée sur la photo qui sort de l'appareil Polaroïd.
// La vidéo Blender (polaroid-tirage.webm, 1080×1080, 24 i/s) montre une photo à fenêtre noire.
// Pour chaque image de la vidéo, QUADS donne les 4 coins de cette fenêtre (haut-gauche, haut-droit,
// bas-droit, bas-gauche, en pixels de la vidéo). Ils ont été mesurés image par image dans la vidéo
// (puis élargis d'un pixel pour recouvrir le bord noir).
// Le script déforme l'image de l'espèce (matrix3d) pour qu'elle épouse exactement la fenêtre.
window.BiomaPolaroidReveal = (() => {
    const FPS = 24;
    const VIDEO_SIZE = 1080;
    const ELEMENT_SIZE = 100; // taille CSS (px) de l'élément .polaroid-reveal-live avant déformation

    // Image n° (1 = début de la vidéo) -> [x0, y0, x1, y1, x2, y2, x3, y3]
    const QUADS = {
        44: [445, 716, 560, 716, 562, 734, 438, 734],
        45: [443, 719, 561, 719, 562, 738, 436, 738],
        46: [442, 722, 561, 722, 563, 742, 434, 742],
        47: [440, 725, 561, 725, 563, 745, 432, 745],
        48: [439, 727, 561, 727, 563, 748, 431, 748],
        49: [438, 729, 562, 729, 564, 750, 429, 748],
        50: [438, 730, 562, 730, 564, 751, 429, 751],
        51: [437, 731, 562, 731, 564, 752, 428, 750],
        52: [437, 728, 562, 728, 564, 751, 428, 749],
        53: [437, 721, 562, 721, 564, 747, 428, 745],
        54: [439, 709, 562, 710, 564, 742, 428, 739],
        55: [437, 695, 562, 695, 564, 734, 428, 734],
        56: [437, 677, 562, 677, 564, 725, 428, 725],
        57: [437, 657, 562, 656, 564, 715, 428, 715],
        58: [437, 635, 562, 634, 564, 703, 428, 703],
        59: [437, 611, 562, 611, 564, 690, 428, 690],
        60: [437, 587, 562, 587, 564, 676, 428, 676],
        61: [437, 563, 562, 563, 564, 661, 429, 661],
        62: [436, 540, 562, 540, 563, 645, 429, 645],
        63: [436, 517, 562, 517, 563, 630, 430, 630],
        64: [435, 496, 562, 496, 563, 614, 430, 614],
        65: [435, 476, 562, 476, 563, 599, 431, 599],
        66: [434, 459, 562, 459, 563, 585, 431, 585],
        67: [434, 444, 562, 444, 563, 572, 432, 572],
        68: [434, 432, 563, 433, 563, 561, 432, 561],
        69: [433, 424, 563, 424, 563, 553, 433, 553],
        70: [433, 418, 563, 418, 563, 548, 433, 548],
        71: [433, 416, 563, 416, 563, 546, 433, 546],
        72: [433, 416, 563, 416, 563, 546, 433, 546],
        73: [433, 416, 563, 416, 563, 546, 433, 546],
        74: [433, 416, 563, 416, 563, 546, 433, 546],
        75: [433, 416, 563, 416, 563, 546, 433, 546],
        76: [433, 416, 563, 416, 563, 546, 433, 546],
        77: [433, 416, 563, 416, 563, 546, 433, 546],
        78: [433, 416, 563, 416, 563, 546, 433, 546],
        79: [433, 416, 563, 416, 563, 546, 433, 546],
        80: [433, 416, 563, 416, 563, 546, 433, 546],
        81: [433, 416, 563, 416, 563, 546, 433, 546]
    };
    const FIRST_FRAME = 44;
    const LAST_FRAME = 81;

    const running = new Map();

    // Homographie qui envoie le carré unité (0,0) (1,0) (1,1) (0,1) sur le quadrilatère p.
    function squareToQuad(p) {
        const [x0, y0, x1, y1, x2, y2, x3, y3] = p;
        const dx1 = x1 - x2, dx2 = x3 - x2, dx3 = x0 - x1 + x2 - x3;
        const dy1 = y1 - y2, dy2 = y3 - y2, dy3 = y0 - y1 + y2 - y3;
        if (Math.abs(dx3) < 1e-9 && Math.abs(dy3) < 1e-9) {
            return [x1 - x0, x3 - x0, x0, y1 - y0, y3 - y0, y0, 0, 0];
        }
        const den = dx1 * dy2 - dx2 * dy1;
        const g = (dx3 * dy2 - dx2 * dy3) / den;
        const h = (dx1 * dy3 - dx3 * dy1) / den;
        return [x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h];
    }

    function toMatrix3d(quad, scale) {
        const p = quad.map(v => v * scale);
        const [a, b, c, d, e, f, g, h] = squareToQuad(p);
        const s = ELEMENT_SIZE;
        return `matrix3d(${a / s},${d / s},0,${g / s},${b / s},${e / s},0,${h / s},0,0,1,0,${c},${f},0,1)`;
    }

    function frameAt(mediaTime) {
        return Math.round(mediaTime * FPS) + 1;
    }

    function place(state, frame) {
        const { stage, live } = state;
        if (frame < FIRST_FRAME) {
            live.style.opacity = "0";
            return;
        }
        const quad = QUADS[Math.min(frame, LAST_FRAME)];
        if (!quad) return;
        const scale = stage.clientWidth / VIDEO_SIZE;
        if (!scale) return;
        live.style.transform = toMatrix3d(quad, scale);
        // Apparition très rapide pendant que la photo sort de la fente
        live.style.opacity = frame >= FIRST_FRAME + 2 ? "1" : "0.6";
    }

    function start(root) {
        if (!root || running.has(root)) return;
        const video = root.querySelector("video");
        const stage = root.querySelector(".polaroid-reveal-stage");
        const live = root.querySelector(".polaroid-reveal-live");
        if (!video || !stage || !live) return;

        const state = { video, stage, live, stopped: false, handle: 0 };
        running.set(root, state);

        const useVideoFrames = typeof video.requestVideoFrameCallback === "function";
        const tick = (now, metadata) => {
            if (state.stopped) return;
            const time = metadata && typeof metadata.mediaTime === "number" ? metadata.mediaTime : video.currentTime;
            place(state, video.ended ? LAST_FRAME : frameAt(time));
            state.handle = useVideoFrames ? video.requestVideoFrameCallback(tick) : requestAnimationFrame(tick);
        };
        state.handle = useVideoFrames ? video.requestVideoFrameCallback(tick) : requestAnimationFrame(tick);

        // Garde la photo calée si la fenêtre change de taille pendant l'animation
        state.onResize = () => place(state, video.ended ? LAST_FRAME : frameAt(video.currentTime));
        window.addEventListener("resize", state.onResize);
    }

    function stop(root) {
        const state = running.get(root);
        if (!state) return;
        state.stopped = true;
        if (typeof state.video.cancelVideoFrameCallback === "function") {
            try { state.video.cancelVideoFrameCallback(state.handle); } catch { }
        }
        cancelAnimationFrame(state.handle);
        window.removeEventListener("resize", state.onResize);
        running.delete(root);
    }

    return { start, stop, quads: QUADS };
})();
