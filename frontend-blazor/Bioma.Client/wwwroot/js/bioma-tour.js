// Moteur de mise en surbrillance (Spotlight) + verrouillage hors-cible pour le tutoriel guidé Bioma
window.BiomaTour = (() => {
    let ringEl = null;
    let shields = [];
    let currentSelector = null;
    let lockOutside = false;
    let rafId = null;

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
        shields.forEach(s => {
            s.style.display = 'none';
        });
    }

    function positionAll() {
        if (!currentSelector) return;
        const target = document.querySelector(currentSelector);
        ensureElements();
        if (!target) {
            ringEl.style.opacity = '0';
            hideShields();
            return;
        }
        const rect = target.getBoundingClientRect();
        if (rect.width === 0 && rect.height === 0) {
            ringEl.style.opacity = '0';
            hideShields();
            return;
        }

        const pad = 8;
        const top = Math.max(0, rect.top - pad);
        const left = Math.max(0, rect.left - pad);
        const right = Math.min(window.innerWidth, rect.right + pad);
        const bottom = Math.min(window.innerHeight, rect.bottom + pad);
        const width = Math.max(0, right - left);
        const height = Math.max(0, bottom - top);

        ringEl.style.opacity = '1';
        ringEl.style.top = `${top}px`;
        ringEl.style.left = `${left}px`;
        ringEl.style.width = `${width}px`;
        ringEl.style.height = `${height}px`;

        if (lockOutside) {
            // 4 bandes autour de la cible qui bloquent tout clic hors-cible tout en laissant la cible 100 % interactive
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
        if (!selector) {
            clear();
            return false;
        }
        const target = document.querySelector(selector);
        if (!target) {
            if (ringEl) ringEl.style.opacity = '0';
            hideShields();
            return false;
        }
        try {
            target.scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'nearest' });
        } catch { }
        ensureElements();
        positionAll();
        setTimeout(positionAll, 260);
        setTimeout(positionAll, 620);
        return true;
    }

    function clear() {
        currentSelector = null;
        lockOutside = false;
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
