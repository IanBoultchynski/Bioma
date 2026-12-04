// BiomaGlobe3D : Globe terrestre 3D interactif avec Hotspots lumineux & gestes tactiles pinch/drag/tap (US-16, US-17)
window.BiomaGlobe3D = (() => {
    const instances = new Map();

    // Silhouettes continentales simplifiées (polygones [lat, lon]) pour un repérage géographique clair sans dépendance externe
    const CONTINENTS = [
        // Europe & Eurasie
        [[36, -9], [43, -9], [48, -4], [54, 8], [60, 5], [70, 20], [71, 30], [68, 60], [72, 110], [65, 170], [52, 140], [35, 120], [22, 114], [10, 104], [20, 88], [8, 77], [24, 67], [29, 48], [32, 35], [37, 26], [41, 15], [36, -5]],
        // Afrique
        [[35, -6], [37, 10], [31, 32], [12, 51], [-2, 41], [-15, 40], [-34, 25], [-34, 18], [-17, 12], [4, 9], [5, -8], [15, -17], [28, -13]],
        // Amérique du Nord
        [[70, -160], [71, -130], [62, -95], [52, -56], [44, -64], [30, -81], [25, -80], [29, -95], [18, -96], [15, -88], [9, -79], [19, -105], [32, -117], [48, -124], [60, -148]],
        // Amérique du Sud
        [[11, -75], [8, -60], [-5, -35], [-23, -43], [-38, -58], [-54, -68], [-50, -75], [-18, -71], [-5, -81]],
        // Australie
        [[-12, 131], [-12, 142], [-26, 153], [-38, 146], [-34, 115], [-21, 114]]
    ];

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
        // Rotation Y (longitude)
        const cy = Math.cos(rotY), sy = Math.sin(rotY);
        const x1 = v[0] * cy + v[2] * sy;
        const y1 = v[1];
        const z1 = -v[0] * sy + v[2] * cy;
        // Rotation X (latitude tilt)
        const cx = Math.cos(rotX), sx = Math.sin(rotX);
        const y2 = y1 * cx - z1 * sx;
        const z2 = y1 * sx + z1 * cx;
        return [x1, y2, z2];
    }

    function init(canvasId, dotNetRef, hotspots, selectedId) {
        dispose(canvasId);
        const canvas = document.getElementById(canvasId);
        if (!canvas) return;
        canvas.style.touchAction = "none";

        const state = {
            canvas,
            ctx: canvas.getContext("2d"),
            dotNetRef,
            hotspots: hotspots || [],
            selectedId: selectedId || null,
            rotY: -0.35,
            rotX: 0.35,
            goalRotY: -0.35,
            goalRotX: 0.35,
            zoom: 1.0,
            goalZoom: 1.0,
            autoSpin: true,
            projectedHotspots: [],
            rafId: 0,
            disposed: false
        };

        const pointers = new Map();
        let startX = 0, startY = 0, moved = false;
        let lastPinchDist = 0;

        canvas.addEventListener("pointerdown", e => {
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
            state.autoSpin = false;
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

        canvas.addEventListener("pointermove", e => {
            if (!pointers.has(e.pointerId)) return;
            const prev = pointers.get(e.pointerId);
            pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });

            if (pointers.size === 1) {
                const dx = e.clientX - prev.x;
                const dy = e.clientY - prev.y;
                if (Math.hypot(e.clientX - startX, e.clientY - startY) > 6) moved = true;
                state.goalRotY -= dx * 0.0065 / state.zoom;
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

            if (allowTap && !moved && pointers.size === 0) {
                const rect = canvas.getBoundingClientRect();
                const cx = e.clientX - rect.left;
                const cy = e.clientY - rect.top;
                let best = null, bestDist = 34;
                for (const p of state.projectedHotspots) {
                    if (!p.visible) continue;
                    const d = Math.hypot(p.x - cx, p.y - cy);
                    if (d < bestDist) {
                        bestDist = d;
                        best = p;
                    }
                }
                if (best && state.dotNetRef) {
                    state.selectedId = best.id;
                    state.goalRotY = -best.lon * Math.PI / 180;
                    state.goalRotX = Math.max(-1.15, Math.min(1.15, best.lat * Math.PI / 180));
                    state.dotNetRef.invokeMethodAsync("OnHotspotSelectedFromGlobe", best.id);
                }
            }
        }

        canvas.addEventListener("pointerup", e => endPointer(e, true));
        canvas.addEventListener("pointercancel", e => endPointer(e, false));

        canvas.addEventListener("wheel", e => {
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
                state.goalRotY -= 0.0022;
            }
            state.rotY += (state.goalRotY - state.rotY) * 0.12;
            state.rotX += (state.goalRotX - state.rotX) * 0.12;
            state.zoom += (state.goalZoom - state.zoom) * 0.14;

            const cx = w * 0.5;
            const cy = h * 0.5;
            const radius = Math.min(w, h) * 0.39 * state.zoom;

            // Halo atmosphérique externe
            const halo = ctx.createRadialGradient(cx, cy, radius * 0.86, cx, cy, radius * 1.24);
            halo.addColorStop(0, "rgba(76, 185, 132, 0.25)");
            halo.addColorStop(1, "rgba(10, 24, 17, 0)");
            ctx.fillStyle = halo;
            ctx.beginPath();
            ctx.arc(cx, cy, radius * 1.24, 0, Math.PI * 2);
            ctx.fill();

            // Sphère océanique
            const ocean = ctx.createRadialGradient(cx - radius * 0.3, cy - radius * 0.3, radius * 0.1, cx, cy, radius);
            ocean.addColorStop(0, "#1C4B5E");
            ocean.addColorStop(0.65, "#0E2D3D");
            ocean.addColorStop(1, "#071822");
            ctx.fillStyle = ocean;
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.fill();

            ctx.save();
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.clip();

            // Grille de méridiens et parallèles
            ctx.strokeStyle = "rgba(174, 230, 215, 0.11)";
            ctx.lineWidth = 0.85;
            for (let lat = -60; lat <= 60; lat += 30) {
                ctx.beginPath();
                let started = false;
                for (let lon = -180; lon <= 180; lon += 8) {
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

            // Continents
            ctx.fillStyle = "rgba(46, 114, 78, 0.62)";
            ctx.strokeStyle = "rgba(138, 214, 168, 0.42)";
            ctx.lineWidth = 1.1;
            for (const poly of CONTINENTS) {
                ctx.beginPath();
                let visiblePts = 0;
                poly.forEach(([lat, lon], idx) => {
                    const p = rotateVec3(latLonToVec3(lat, lon), state.rotY, state.rotX);
                    const zClamp = Math.max(-0.15, p[2]);
                    if (p[2] > -0.05) visiblePts++;
                    const sx = cx + p[0] * radius;
                    const sy = cy - p[1] * radius;
                    if (idx === 0 || zClamp <= -0.14) ctx.moveTo(sx, sy);
                    else ctx.lineTo(sx, sy);
                });
                if (visiblePts >= 3) {
                    ctx.closePath();
                    ctx.fill();
                    ctx.stroke();
                }
            }

            ctx.restore();

            // Contour du globe
            ctx.strokeStyle = "rgba(222, 184, 97, 0.38)";
            ctx.lineWidth = 1.5;
            ctx.beginPath();
            ctx.arc(cx, cy, radius, 0, Math.PI * 2);
            ctx.stroke();

            // Hotspots lumineux (US-17)
            const pulse = 0.5 + 0.5 * Math.sin((ts || 0) * 0.0045);
            const projected = [];

            for (const h of state.hotspots) {
                const p = rotateVec3(latLonToVec3(h.latitude, h.longitude), state.rotY, state.rotX);
                const visible = p[2] > 0.04;
                const sx = cx + p[0] * radius;
                const sy = cy - p[1] * radius;
                projected.push({ id: h.id, x: sx, y: sy, lat: h.latitude, lon: h.longitude, visible });

                if (!visible) continue;

                const isSelected = h.id === state.selectedId;
                const isOpen = h.isOpen;
                const coreColor = isSelected ? "#FFE082" : (isOpen ? "#5CE69B" : "#D98A4E");
                const glowColor = isOpen ? "rgba(92, 230, 155, 0.36)" : "rgba(217, 138, 78, 0.25)";
                const dotRadius = (isSelected ? 7.5 : 5.5) + (h.density || 80) * 0.025;

                // Onde lumineuse pulsante
                ctx.beginPath();
                ctx.fillStyle = glowColor;
                ctx.arc(sx, sy, dotRadius + 5 + pulse * 6, 0, Math.PI * 2);
                ctx.fill();

                ctx.beginPath();
                ctx.fillStyle = coreColor;
                ctx.strokeStyle = "#0B1E15";
                ctx.lineWidth = 1.6;
                ctx.arc(sx, sy, dotRadius, 0, Math.PI * 2);
                ctx.fill();
                ctx.stroke();

                if (isSelected || state.zoom > 1.25) {
                    ctx.font = "600 11px system-ui, sans-serif";
                    ctx.fillStyle = "#F7F4EB";
                    ctx.textAlign = "center";
                    ctx.fillText(h.name, sx, sy - dotRadius - 8);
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
        state.goalRotY = -lon * Math.PI / 180;
        state.goalRotX = Math.max(-1.15, Math.min(1.15, lat * Math.PI / 180));
    }

    function dispose(canvasId) {
        const state = instances.get(canvasId);
        if (state) {
            state.disposed = true;
            cancelAnimationFrame(state.rafId);
            instances.delete(canvasId);
        }
    }

    return { init, updateHotspots, focusHotspot, dispose };
})();
