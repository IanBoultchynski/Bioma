// Moteur de mise en surbrillance (Spotlight) pour le tutoriel guidé Bioma
window.BiomaTour = (() => {
    let ringEl = null;
    let currentSelector = null;
    let rafId = null;

    function ensureRing() {
        if (ringEl && document.body.contains(ringEl)) return ringEl;
        ringEl = document.createElement('div');
        ringEl.id = 'bioma-tour-spotlight';
        ringEl.className = 'bioma-tour-spotlight';
        ringEl.setAttribute('aria-hidden', 'true');
        document.body.appendChild(ringEl);
        return ringEl;
    }

    function positionRing() {
        if (!currentSelector) return;
        const target = document.querySelector(currentSelector);
        const ring = ensureRing();
        if (!target) {
            ring.style.opacity = '0';
            return;
        }
        const rect = target.getBoundingClientRect();
        if (rect.width === 0 && rect.height === 0) {
            ring.style.opacity = '0';
            return;
        }
        const pad = 8;
        ring.style.opacity = '1';
        ring.style.top = `${Math.max(4, rect.top - pad)}px`;
        ring.style.left = `${Math.max(4, rect.left - pad)}px`;
        ring.style.width = `${Math.min(window.innerWidth - 8, rect.width + pad * 2)}px`;
        ring.style.height = `${rect.height + pad * 2}px`;
    }

    function scheduleUpdate() {
        if (rafId) cancelAnimationFrame(rafId);
        rafId = requestAnimationFrame(positionRing);
    }

    function highlight(selector) {
        currentSelector = selector;
        if (!selector) {
            clear();
            return false;
        }
        const target = document.querySelector(selector);
        if (!target) {
            if (ringEl) ringEl.style.opacity = '0';
            return false;
        }
        try {
            target.scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'nearest' });
        } catch { }
        ensureRing();
        positionRing();
        setTimeout(positionRing, 280);
        setTimeout(positionRing, 650);
        return true;
    }

    function clear() {
        currentSelector = null;
        if (ringEl) {
            ringEl.remove();
            ringEl = null;
        }
    }

    window.addEventListener('scroll', scheduleUpdate, { passive: true });
    window.addEventListener('resize', scheduleUpdate, { passive: true });

    return { highlight, clear };
})();
