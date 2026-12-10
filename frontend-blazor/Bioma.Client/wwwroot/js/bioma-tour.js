// Moteur Spotlight dynamique + verrouillage de navigation pour le tutoriel guidé Bioma
window.BiomaTour = (() => {
    let ringEl = null;
    let shields = [];
    let currentSelector = null;
    let lockOutside = false;
    let rafId = null;
    let trackInterval = null;
    let scrolledOnce = false;

    function ensureElements() {
        if (!ringEl || !document.body.contains(ringEl)) {
            ringEl = document.createElement('div');
            ringEl.id = 'bioma-tour-spotlight';
            ringEl.className = 'bioma-tour-spotlight';
            ringEl.setAttribute('aria-hidden', 'true');
            document.body.appendChild(ringEl);
        }
        if (shields.length !== 4 || !document.body.contains(shields[0])) {
            shields.forEach(s => s.remove());
            shields = [];
            for (let i = 0; i < 4; i++) {
                const s = document.createElement('div');
                s.className = 'bioma-tour-shield';
                s.setAttribute('aria-hidden', 'true');
                document.body.appendChild(s);
                shields.push(s);
            }
        }
    }

    function hideShields() {
        shields.forEach(s => { s.style.display = 'none'; });
    }

    function findTarget(selector) {
        if (!selector) return null;
        // Supporte plusieurs sélecteurs séparés par virgule dans l'ordre de priorité
        const parts = selector.split(',').map(s => s.trim()).filter(Boolean);
        for (const part of parts) {
            const el = document.querySelector(part);
            if (el) {
                const r = el.getBoundingClientRect();
                if (r.width > 12 && r.height > 12) return el;
            }
        }
        return null;
    }

    function positionAll() {
        if (!currentSelector) return;
        const target = findTarget(currentSelector);
        ensureElements();
        if (!target) {
            ringEl.style.opacity = '0';
            hideShields();
            return;
        }

        if (!scrolledOnce) {
            scrolledOnce = true;
            try {
                target.scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'nearest' });
            } catch { }
        }

        const rect = target.getBoundingClientRect();
        const pad = 6;
        const top = Math.max(4, rect.top - pad);
        const left = Math.max(4, rect.left - pad);
        const right = Math.min(window.innerWidth - 4, rect.right + pad);
        const bottom = Math.min(window.innerHeight - 4, rect.bottom + pad);
        const width = Math.max(0, right - left);
        const height = Math.max(0, bottom - top);

        ringEl.style.opacity = '1';
        ringEl.style.top = `${top}px`;
        ringEl.style.left = `${left}px`;
        ringEl.style.width = `${width}px`;
        ringEl.style.height = `${height}px`;

        if (lockOutside) {
            const [sTop, sBottom, sLeft, sRight] = shields;
            sTop.style.cssText    = `display:block;top:0;left:0;width:100vw;height:${top}px;`;
            sBottom.style.cssText = `display:block;top:${bottom}px;left:0;width:100vw;height:${Math.max(0, window.innerHeight - bottom)}px;`;
            sLeft.style.cssText   = `display:block;top:${top}px;left:0;width:${left}px;height:${height}px;`;
            sRight.style.cssText  = `display:block;top:${top}px;left:${right}px;width:${Math.max(0, window.innerWidth - right)}px;height:${height}px;`;
        } else {
            hideShields();
        }
    }

    function scheduleUpdate() {
        if (rafId) cancelAnimationFrame(rafId);
        rafId = requestAnimationFrame(positionAll);
    }

    function highlight(selector, shouldLockOutside) {
        currentSelector = selector;
        lockOutside = Boolean(shouldLockOutside);
        scrolledOnce = false;
        document.body.classList.add('bioma-tour-active');

        if (!selector) {
            if (ringEl) ringEl.style.opacity = '0';
            hideShields();
            return false;
        }

        ensureElements();
        positionAll();

        // Suivi continu léger (250ms) pour recaler instantanément le cadre après tout chargement async Blazor / 3D
        if (trackInterval) clearInterval(trackInterval);
        trackInterval = setInterval(positionAll, 250);
        return true;
    }

    function clear() {
        currentSelector = null;
        lockOutside = false;
        scrolledOnce = false;
        document.body.classList.remove('bioma-tour-active');
        if (trackInterval) {
            clearInterval(trackInterval);
            trackInterval = null;
        }
        if (ringEl) {
            ringEl.remove();
            ringEl = null;
        }
        shields.forEach(s => s.remove());
        shields = [];
    }

    window.addEventListener('scroll', scheduleUpdate, { passive: true });
    window.addEventListener('resize', scheduleUpdate, { passive: true });

    return { highlight, clear };
})();
