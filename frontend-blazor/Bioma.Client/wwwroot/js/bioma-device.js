// BiomaDevice : Caméra IRL (US-07), Géolocalisation GPS (US-08), File hors-ligne (US-15) & Notifications Push (US-66)
window.BiomaDevice = (() => {
    const STORAGE_KEY = "bioma_offline_captures_v1";
    const activeStreams = new Map();
    let networkDotNetRef = null;

    async function startCamera(videoId) {
        const video = document.getElementById(videoId);
        if (!video || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
            return { ok: false, error: "Caméra non supportée sur ce navigateur. Utilisez l'import photo." };
        }
        stopCamera(videoId);
        try {
            const stream = await navigator.mediaDevices.getUserMedia({
                video: { facingMode: { ideal: "environment" }, width: { ideal: 960 }, height: { ideal: 720 } },
                audio: false
            });
            video.srcObject = stream;
            await video.play();
            activeStreams.set(videoId, stream);
            return { ok: true, error: null };
        } catch (err) {
            return { ok: false, error: "Accès caméra refusé ou indisponible (" + (err?.message || "permission") + ")." };
        }
    }

    function captureFrame(videoId) {
        const video = document.getElementById(videoId);
        if (!video || !video.videoWidth) return null;
        const canvas = document.createElement("canvas");
        const maxW = 720;
        const scale = Math.min(1, maxW / video.videoWidth);
        canvas.width = Math.round(video.videoWidth * scale);
        canvas.height = Math.round(video.videoHeight * scale);
        const ctx = canvas.getContext("2d");
        ctx.drawImage(video, 0, 0, canvas.width, canvas.height);
        return canvas.toDataURL("image/jpeg", 0.84);
    }

    function stopCamera(videoId) {
        const stream = activeStreams.get(videoId);
        if (stream) {
            stream.getTracks().forEach(t => t.stop());
            activeStreams.delete(videoId);
        }
        const video = document.getElementById(videoId);
        if (video) video.srcObject = null;
    }

    function getCurrentCoordinates() {
        return new Promise(resolve => {
            if (!navigator.geolocation) {
                resolve({ available: false, latitude: null, longitude: null, error: "Géolocalisation non supportée." });
                return;
            }
            navigator.geolocation.getCurrentPosition(
                pos => resolve({
                    available: true,
                    latitude: Math.round(pos.coords.latitude * 10000) / 10000,
                    longitude: Math.round(pos.coords.longitude * 10000) / 10000,
                    error: null
                }),
                err => resolve({ available: false, latitude: null, longitude: null, error: err?.message || "Position refusée" }),
                { enableHighAccuracy: true, timeout: 6000, maximumAge: 60000 }
            );
        });
    }

    function isOnline() {
        return typeof navigator !== "undefined" ? navigator.onLine !== false : true;
    }

    function getOfflineQueue() {
        try {
            const raw = localStorage.getItem(STORAGE_KEY);
            return raw ? JSON.parse(raw) : [];
        } catch {
            return [];
        }
    }

    function enqueueOfflineCapture(item) {
        try {
            const queue = getOfflineQueue();
            if (!queue.some(q => q.clientRequestId === item.clientRequestId)) {
                queue.push(item);
                // Limite sécurisée à 25 photos en cache local
                while (queue.length > 25) queue.shift();
                localStorage.setItem(STORAGE_KEY, JSON.stringify(queue));
            }
            return queue.length;
        } catch {
            return 0;
        }
    }

    function removeOfflineCaptures(clientRequestIds) {
        try {
            const removeSet = new Set(clientRequestIds || []);
            const remaining = getOfflineQueue().filter(q => !removeSet.has(q.clientRequestId));
            localStorage.setItem(STORAGE_KEY, JSON.stringify(remaining));
            return remaining.length;
        } catch {
            return 0;
        }
    }

    function registerNetworkWatcher(dotNetRef) {
        networkDotNetRef = dotNetRef;
        window.addEventListener("online", notifyConnectivity);
        window.addEventListener("offline", notifyConnectivity);
    }

    function unregisterNetworkWatcher() {
        window.removeEventListener("online", notifyConnectivity);
        window.removeEventListener("offline", notifyConnectivity);
        networkDotNetRef = null;
    }

    function notifyConnectivity() {
        if (networkDotNetRef) {
            try { networkDotNetRef.invokeMethodAsync("OnConnectivityChanged", isOnline()); } catch { }
        }
    }

    async function requestPushPermission() {
        if (typeof Notification === "undefined") return "unsupported";
        if (Notification.permission === "granted") return "granted";
        try {
            return await Notification.requestPermission();
        } catch {
            return "default";
        }
    }

    function notifyLocal(title, body) {
        if (typeof Notification !== "undefined" && Notification.permission === "granted") {
            try { new Notification(title, { body }); } catch { }
        }
    }

    function scrollIntoViewSmooth(elementId) {
        const el = document.getElementById(elementId);
        if (el) el.scrollIntoView({ behavior: "smooth", block: "nearest" });
    }

    return {
        startCamera,
        captureFrame,
        stopCamera,
        getCurrentCoordinates,
        isOnline,
        getOfflineQueue,
        enqueueOfflineCapture,
        removeOfflineCaptures,
        registerNetworkWatcher,
        unregisterNetworkWatcher,
        requestPushPermission,
        notifyLocal,
        scrollIntoViewSmooth
    };
})();
