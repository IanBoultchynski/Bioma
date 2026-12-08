// BiomaGlobe3D : Globe terrestre 3D interactif avec Hotspots lumineux & gestes tactiles pinch/drag/tap (US-16, US-17)
window.BiomaGlobe3D = (() => {
    const instances = new Map();

    // Silhouettes continentales géographiques (polygones [lat, lon])
    const CONTINENTS = [
        // Europe
        [[36, -9], [43, -9], [48, -4], [51, 2], [54, 8], [58, 6], [64, 10], [70, 20], [71, 30], [66, 40], [56, 42], [47, 38], [42, 28], [38, 24], [41, 15], [44, 9], [42, 3], [36, -5]],
        // Asie
        [[66, 40], [70, 65], [73, 105], [70, 145], [66, 175], [58, 162], [52, 141], [40, 129], [35, 120], [22, 114], [10, 106], [14, 100], [22, 90], [8, 77], [23, 68], [26, 56], [29, 48], [32, 35], [37, 27], [42, 28], [47, 38], [56, 42]],
        // Afrique
        [[35, -6], [37, 10], [31, 32], [20, 38], [12, 51], [2, 45], [-5, 40], [-16, 40], [-26, 33], [-34, 25], [-34, 18], [-22, 14], [-10, 13], [4, 9], [5, -4], [10, -15], [16, -17], [27, -13]],
        // Madagascar
        [[-13, 49], [-16, 50], [-25, 47], [-25, 44], [-18, 44]],
        // Amérique du Nord
        [[70, -162], [71, -135], [64, -95], [58, -78], [52, -56], [44, -64], [38, -75], [25, -80], [29, -95], [21, -97], [15, -88], [9, -79], [16, -95], [24, -108], [32, -117], [42, -124], [52, -129], [60, -148]],
        // Groenland
        [[81, -40], [76, -18], [66, -34], [60, -45], [68, -53], [77, -68]],
        // Amérique du Sud
        [[11, -75], [10, -62], [2, -50], [-6, -35], [-16, -39], [-24, -44], [-35, -54], [-46, -66], [-55, -68], [-50, -75], [-35, -72], [-18, -71], [-5, -81], [4, -77]],
        // Australie
        [[-12, 131], [-12, 142], [-20, 149], [-28, 153], [-38, 146], [-36, 136], [-34, 115], [-21, 114]],
        // Nouvelle-Zélande
        [[-35, 173], [-38, 178], [-46, 168], [-44, 166]],
        // Japon
        [[44, 145], [40, 142], [34, 136], [31, 130], [36, 136], [42, 140]]
    ];

    // Pré-subdivise les arêtes longues des continents pour une courbure sphérique fluide sans artefacts
    const SUBDIVIDED_CONTINENTS = CONTINENTS.map(poly => {
        const out = [];
        for (let i = 0; i < poly.length; i++) {
            const [lat1, lon1] = poly[i];
            const [lat2, lon2] = poly[(i + 1) % poly.length];
            const steps = Math.max(1, Math.ceil(Math.hypot(lat2 - lat1, lon2 - lon1) / 5));
            for (let s = 0; s < steps; s++) {
                const t = s / steps;
                out.push([lat1 + (lat2 - lat1) * t, lon1 + (lon2 - lon1) * t]);
            }
        }
        return out;
    });

    function latLonToVec3(latDeg, lonDeg) {
        const lat = latDeg * Math.PI / 180;
        const lon = lonDeg * Math.PI / 180;
        return [
            Math.cos(lat) * Math.sin(lon),
            Math.sin(lat),
            Math.cos(lat) * Math.cos(lon)
        ];
    }

    function rotateVec3(v, rotY, rotX) {
        const cy = Math.cos(rotY), sy = Math.sin(rotY);
        const x1 = v[0] * cy + v[2] * sy;
        const y1 = v[1];
        const z1 = -v[0] * sy + v[2] * cy;

        const cx = Math.cos(rotX), sx = Math.sin(rotX);
        const y2 = y1 * cx - z1 * sx;
        const z2 = y1 * sx + z1 * cx;
        return [x1, y2, z2];
    }

    function shortestAngleTarget(current, desired) {
        const twoPi = Math.PI * 2;
        let diff = (desired - current) % twoPi;
        if (diff > Math.PI) diff -= twoPi;
        if (diff < -Math.PI) diff += twoPi;
        return current + diff;
    }

    function init(canvasId, dotNetRef, hotspots, selectedId) {
        dispose(canvasId);
        const canvas = document.getElementById(canvasId);
        if (!canvas) return;
        canvas.style.touchAction = "none";
        canvas.style.cursor = "grab";

        const state = {
            canvas,
            ctx: canvas.getContext("2d"),
            dotNetRef,
            hotspots: hotspots || [],
            selectedId: selectedId || null,
            hoveredId: null,
            rotY: -0.22,
            rotX: 0.42,
            goalRotY: -0.22,
            goalRotX: 0.42,
            zoom: 1.0,
            goalZoom: 1.0,
            autoSpin: true,
            projectedHotspots: [],
            rafId: 0,
            disposed: false,
            listeners: []
        };

        const pointers = new Map();
        let startX = 0, startY = 0, moved = false;
        let lastPinchDist = 0;

        function addListener(type, fn, opts) {
            canvas.addEventListener(type, fn, opts);
            state.listeners.push([type, fn, opts]);
        }

        function findHotspotAt(clientX, clientY, maxDist = 30) {
            const rect = canvas.getBoundingClientRect();
            const cx = clientX - rect.left;
            const cy = clientY - rect.top;
            let best = null, bestDist = maxDist;
            for (const p of state.projectedHotspots) {
                if (!p.visible) continue;
                const d = Math.hypot(p.x - cx, p.y - cy);
                if (d < bestDist) {
                    bestDist = d;
                    best = p;
                }
            }
            return best;
        }

        addListener("pointerdown", e => {
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
            state.autoSpin = false;
            canvas.style.cursor = "grabbing";
            if (pointers.size === 1) {
                startX = e.clientX;
                startY = e.clientY;
                moved = false;
            } else if (pointers.size === 2) {
                const pts = Array.from(pointers.values());
                lastPinchDist = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
                moved = true;
            }
            try { canvas.setPointerCapture(e.pointerId); } catch { }
        });

        addListener("pointermove", e => {
            if (!pointers.has(e.pointerId)) {
                const hit = findHotspotAt(e.clientX, e.clientY, 22);
                state.hoveredId = hit ? hit.id : null;
                canvas.style.cursor = hit ? "pointer" : "grab";
                return;
            }
            const prev = pointers.get(e.pointerId);
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

            if (pointers.size === 1) {
                const dx = e.clientX - prev.x;
                const dy = e.clientY - prev.y;
                if (Math.hypot(e.clientX - startX, e.clientY - startY) > 6) moved = true;
                // Glisser à droite tourne la Terre vers la droite (sens naturel)
                state.goalRotY += dx * 0.0065 / state.zoom;
                state.goalRotX = Math.max(-1.25, Math.min(1.25, state.goalRotX + dy * 0.0065 / state.zoom));
            } else if (pointers.size === 2) {
                const pts = Array.from(pointers.values());
                const dist = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
                if (lastPinchDist > 10) {
                    const ratio = dist / lastPinchDist;
                    state.goalZoom = Math.max(0.75, Math.min(2.25, state.goalZoom * ratio));
                }
                lastPinchDist = dist;
            }
        });

        function endPointer(e, allowTap) {
            pointers.delete(e.pointerId);
            try { canvas.releasePointerCapture(e.pointerId); } catch { }
            if (pointers.size < 2) lastPinchDist = 0;
            canvas.style.cursor = "grab";

            if (allowTap && !moved && pointers.size === 0) {
                const best = findHotspotAt(e.clientX, e.clientY, 34);
                if (best && state.dotNetRef) {
                    state.selectedId = best.id;
                    state.goalRotY = shortestAngleTarget(state.rotY, -best.lon * Math.PI / 180);
                    state.goalRotX = Math.max(-1.15, Math.min(1.15, best.lat * Math.PI / 180));
                    state.dotNetRef.invokeMethodAsync("OnHotspotSelectedFromGlobe", best.id).catch(() => { });
                }
            }
        }

        addListener("pointerup", e => endPointer(e, true));
        addListener("pointercancel", e => endPointer(e, false));
        addListener("pointerleave", () => { state.hoveredId = null; });

        addListener("wheel", e => {
            e.preventDefault();
            state.autoSpin = false;
            state.goalZoom = Math.max(0.75, Math.min(2.25, state.goalZoom - e.deltaY * 0.0012));
        }, { passive: false });

        function render(ts) {
            if (state.disposed) return;
            const dpr = Math.min(window.devicePixelRatio || 1, 2);
            const w = canvas.clientWidth || 320;
            const h = canvas.clientHeight || 320;
            if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
                canvas.width = Math.round(w * dpr);
                canvas.height = Math.round(h * dpr);
            }

            const ctx = state.ctx;
            ctx.save();
            ctx.scale(dpr, dpr);
            ctx.clearRect(0, 0, w, h);

            if (state.autoSpin) {
                state.goalRotY += 0.0020;
            }
            state.rotY += (state.goalRotY - state.rotY) * 0.12;
            state.rotX += (state.goalRotX - state.rotX) * 0.12;
            state.zoom += (state.goalZoom - state.zoom) * 0.14;

            const cx = w * 0.5;
            const cy = h * 0.5;
            const radius = Math.min(w, h) * 0.40 * state.zoom;

            // Halo atmosphérique externe
            const halo = ctx.createRadialGradient(cx, cy, radius * 0.88, cx, cy, radius * 1.24);
            halo.addColorStop(0, "rgba(76, 185, 132, 0.28)");
            halo.addColorStop(1, "rgba(10, 24, 17, 0)");
            ctx.fillStyle = halo;
            ctx.beginPath();
            ctx.arc(cx, cy, radius * 1.24, 0, Math.PI * 2);
            ctx.fill();

            // Sphère océanique avec éclairage 3D
            const ocean = ctx.createRadialGradient(cx - radius * 0.32, cy - radius * 0.32, radius * 0.08, cx, cy, radius);
            ocean.addColorStop(0, "#245E75");
            ocean.addColorStop(0.55, "#11374A");
            ocean.addColorStop(1, "#06151E");
            ctx.fillStyle = ocean;
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.fill();

            ctx.save();
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.clip();

            // Grille de méridiens et parallèles
            ctx.strokeStyle = "rgba(174, 230, 215, 0.10)";
            ctx.lineWidth = 0.85;
            for (let lat = -60; lat <= 60; lat += 30) {
                ctx.beginPath();
                let started = false;
                for (let lon = -180; lon <= 180; lon += 6) {
                    const p = rotateVec3(latLonToVec3(lat, lon), state.rotY, state.rotX);
                    if (p[2] > 0) {
                        const sx = cx + p[0] * radius;
                        const sy = cy - p[1] * radius;
                        if (!started) { ctx.moveTo(sx, sy); started = true; }
                        else ctx.lineTo(sx, sy);
                    } else {
                        started = false;
                    }
                }
                ctx.stroke();
            }
            for (let lon = -150; lon <= 180; lon += 30) {
                ctx.beginPath();
                let started = false;
                for (let lat = -80; lat <= 80; lat += 6) {
                    const p = rotateVec3(latLonToVec3(lat, lon), state.rotY, state.rotX);
                    if (p[2] > 0) {
                        const sx = cx + p[0] * radius;
                        const sy = cy - p[1] * radius;
                        if (!started) { ctx.moveTo(sx, sy); started = true; }
                        else ctx.lineTo(sx, sy);
                    } else {
                        started = false;
                    }
                }
                ctx.stroke();
            }

            // Continents projetés proprement sur l'hémisphère visible (projection limb-clamped sans déchirures)
            ctx.fillStyle = "rgba(52, 130, 88, 0.72)";
            ctx.strokeStyle = "rgba(154, 226, 182, 0.50)";
            ctx.lineWidth = 1.0;
            for (const poly of SUBDIVIDED_CONTINENTS) {
                let anyVisible = false;
                const pts2d = new Array(poly.length);
                for (let i = 0; i < poly.length; i++) {
                    const p = rotateVec3(latLonToVec3(poly[i][0], poly[i][1]), state.rotY, state.rotX);
                    let px = p[0], py = p[1];
                    if (p[2] > 0) {
                        anyVisible = true;
                    } else {
                        // Projette proprement les sommets arrière sur le bord du globe (horizon)
                        const len = Math.hypot(px, py) || 1;
                        px = (px / len) * 1.002;
                        py = (py / len) * 1.002;
                    }
                    pts2d[i] = [cx + px * radius, cy - py * radius];
                }
                if (!anyVisible) continue;

                ctx.beginPath();
                ctx.moveTo(pts2d[0][0], pts2d[0][1]);
                for (let i = 1; i < pts2d.length; i++) {
                    ctx.lineTo(pts2d[i][0], pts2d[i][1]);
                }
                ctx.closePath();
                ctx.fill();
                ctx.stroke();
            }

            // Ombre douce sur le bord droit/bas pour un vrai relief sphérique
            const rimShade = ctx.createRadialGradient(cx - radius * 0.28, cy - radius * 0.28, radius * 0.55, cx, cy, radius);
            rimShade.addColorStop(0, "rgba(255, 255, 255, 0.04)");
            rimShade.addColorStop(0.75, "rgba(0, 0, 0, 0.02)");
            rimShade.addColorStop(1, "rgba(3, 12, 18, 0.52)");
            ctx.fillStyle = rimShade;
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.fill();

            ctx.restore();

            // Contour doré du globe
            ctx.strokeStyle = "rgba(222, 184, 97, 0.42)";
            ctx.lineWidth = 1.5;
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.stroke();

            // Hotspots lumineux (US-17)
            const pulse = 0.5 + 0.5 * Math.sin((ts || 0) * 0.0045);
            const projected = [];

            for (const h of state.hotspots) {
                const p = rotateVec3(latLonToVec3(h.latitude, h.longitude), state.rotY, state.rotX);
                const visible = p[2] > 0.05;
                const sx = cx + p[0] * radius;
                const sy = cy - p[1] * radius;
                projected.push({ id: h.id, name: h.name, x: sx, y: sy, lat: h.latitude, lon: h.longitude, visible });

                if (!visible) continue;

                const isSelected = h.id === state.selectedId;
                const isHovered = h.id === state.hoveredId;
                const isOpen = h.isOpen;
                const coreColor = isSelected ? "#FFE082" : (isOpen ? "#5CE69B" : "#D98A4E");
                const glowColor = isSelected
                    ? "rgba(255, 224, 130, 0.42)"
                    : (isOpen ? "rgba(92, 230, 155, 0.34)" : "rgba(217, 138, 78, 0.24)");
                const dotRadius = (isSelected ? 7.5 : (isHovered ? 6.5 : 5.2)) + (h.density || 80) * 0.02;

                ctx.beginPath();
                ctx.fillStyle = glowColor;
                ctx.arc(sx, sy, dotRadius + 4 + pulse * 5.5, 0, Math.PI * 2);
                ctx.fill();

                ctx.beginPath();
                ctx.fillStyle = coreColor;
                ctx.strokeStyle = "#0B1E15";
                ctx.lineWidth = 1.6;
                ctx.arc(sx, sy, dotRadius, 0, Math.PI * 2);
                ctx.fill();
                ctx.stroke();

                if (isSelected || isHovered || state.zoom > 1.35) {
                    ctx.font = "600 11px system-ui, sans-serif";
                    const label = h.name || "";
                    const tw = ctx.measureText(label).width;
                    const px = sx - tw / 2 - 6;
                    const py = sy - dotRadius - 24;
                    ctx.fillStyle = "rgba(8, 20, 14, 0.84)";
                    ctx.strokeStyle = isSelected ? "rgba(255, 224, 130, 0.75)" : "rgba(154, 226, 182, 0.4)";
                    ctx.lineWidth = 1;
                    ctx.beginPath();
                    ctx.roundRect(px, py, tw + 12, 18, 5);
                    ctx.fill();
                    ctx.stroke();

                    ctx.fillStyle = "#F7F4EB";
                    ctx.textAlign = "center";
                    ctx.fillText(label, sx, py + 12.5);
                }
            }

            state.projectedHotspots = projected;
            ctx.restore();
            state.rafId = requestAnimationFrame(render);
        }

        state.rafId = requestAnimationFrame(render);
        instances.set(canvasId, state);
    }

    function updateHotspots(canvasId, hotspots, selectedId) {
        const state = instances.get(canvasId);
        if (!state) return;
        state.hotspots = hotspots || [];
        state.selectedId = selectedId || state.selectedId;
    }

    function focusHotspot(canvasId, lat, lon, id) {
        const state = instances.get(canvasId);
        if (!state) return;
        state.autoSpin = false;
        state.selectedId = id;
        state.goalRotY = shortestAngleTarget(state.rotY, -lon * Math.PI / 180);
        state.goalRotX = Math.max(-1.15, Math.min(1.15, lat * Math.PI / 180));
    }

    function dispose(canvasId) {
        const state = instances.get(canvasId);
        if (state) {
            state.disposed = true;
            cancelAnimationFrame(state.rafId);
            for (const [type, fn, opts] of state.listeners) {
                state.canvas.removeEventListener(type, fn, opts);
            }
            instances.delete(canvasId);
        }
    }

    return { init, updateHotspots, focusHotspot, dispose };
})();
