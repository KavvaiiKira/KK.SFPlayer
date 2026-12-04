(() => {
    "use strict";

    let player;
    let sdkReady = false;
    let configuration;
    let tokenRequest = 0;
    let volume = 0.1;
    let volumeQueue = Promise.resolve();
    let volumeRevision = 0;
    let progressTimer;
    let stateGeneration = 0;
    let transportQueue = Promise.resolve();
    let pendingTransports = 0;
    let preparing = false;
    let expectedStart;
    let startRequestedAt = 0;
    const startPositionTolerance = 3000;
    const transportTimeout = 8000;
    const transportPollInterval = 100;
    const seekTolerance = 1500;
    const stateWaiters = new Set();
    let closed = false;
    let disconnected = false;
    let transportEpoch = 0;
    let audioContext;
    let silentSource;
    const callbacks = new Map();
    const send = message => window.chrome.webview.postMessage(message);
    const clampVolume = value => Math.max(0, Math.min(1, Number.isFinite(value) ? value : 0.1));

    function initializeAudio() {
        try {
            audioContext = new window.AudioContext();
            silentSource = audioContext.createConstantSource();
            silentSource.offset.value = 0;
            silentSource.connect(audioContext.destination);
            silentSource.start();
            audioContext.resume().catch(() => {});
        } catch {
        }
        send({ type: "loaded", protocolVersion: "4" });
    }

    function publishState(state) {
        if (closed || disconnected || preparing) return;
        if (expectedStart && (!matchesTrack(state, expectedStart) || state.paused || state.loading || state.position > startPositionTolerance + Date.now() - startRequestedAt)) return;
        expectedStart = null;
        const current = state || {};
        const duration = Math.max(0, Math.floor(current.duration || 0));
        send({
            type: "state", playing: !!state && !current.paused && !current.loading,
            shuffle: !!current.shuffle,
            repeatMode: Number.isInteger(current.repeat_mode) ? current.repeat_mode : 0,
            position: Math.max(0, Math.min(duration, Math.floor(current.position || 0))),
            duration,
            canSeek: duration > 0 && !current.disallows?.seeking,
            trackUri: current.track_window?.current_track?.uri || null,
            originalTrackUri: current.track_window?.current_track?.linked_from?.uri || null,
            artworkUrl: current.track_window?.current_track?.album?.images?.find(image => image.url)?.url || null,
            contextUri: current.context?.uri || null,
            trackName: current.track_window?.current_track?.name || null,
            albumName: current.track_window?.current_track?.album?.name || null,
            artists: current.track_window?.current_track?.artists?.map(artist => artist.name).join(", ") || null
        });
    }

    function refreshState() {
        if (closed || disconnected || pendingTransports > 0) return Promise.resolve();
        const generation = stateGeneration;
        return player.getCurrentState().then(state => {
            if (!closed && pendingTransports === 0 && generation === stateGeneration) publishState(state);
        }).catch(() => {});
    }

    function matchesTrack(state, uri) {
        const track = state?.track_window?.current_track;
        return !!track && (track.uri === uri || track.linked_from?.uri === uri);
    }

    function observeState(state) {
        stateGeneration++;
        if (stateWaiters.size > 0) {
            for (const accept of stateWaiters) accept(state);
        } else {
            publishState(state);
        }
    }

    function confirmTransport(matches, action) {
        return new Promise((resolve, reject) => {
            let finished = false;
            let actionCompleted = false;
            let acceptedState;
            let pollTimer;
            const finish = error => {
                if (finished) return;
                finished = true;
                clearTimeout(timeout);
                clearTimeout(pollTimer);
                stateWaiters.delete(accept);
                if (error) reject(error); else resolve();
            };
            const accept = state => {
                if (finished) return;
                if (closed) return finish(new Error("closed"));
                if (!state || !matches(state)) return;
                acceptedState = state;
                if (actionCompleted) {
                    publishState(state);
                    finish();
                }
            };
            accept.cancel = () => finish(new Error("disconnected"));
            const poll = async () => {
                try { accept(await player.getCurrentState()); } catch { }
                if (!finished) pollTimer = setTimeout(poll, transportPollInterval);
            };
            const timeout = setTimeout(() => finish(new Error("transport_timeout")), transportTimeout);
            stateWaiters.add(accept);
            Promise.resolve().then(action).then(() => {
                actionCompleted = true;
                if (acceptedState) accept(acceptedState);
                if (!finished) poll();
            }).catch(finish);
        });
    }

    function enqueueTransport(type, data) {
        if (preparing || expectedStart) return;
        const epoch = transportEpoch;
        pendingTransports++;
        stateGeneration++;
        transportQueue = transportQueue.then(async () => {
            if (closed || epoch !== transportEpoch) return;
            const before = await player.getCurrentState();
            if (closed || epoch !== transportEpoch) return;
            if (!before) throw new Error("no_local_state");
            const uri = before.track_window?.current_track?.uri;
            if (type === "pause" || type === "resume") {
                const paused = type === "pause";
                if (before.paused === paused) return;
                await confirmTransport(state => state.paused === paused,
                    () => paused ? player.pause() : player.resume());
            } else if (type === "seek") {
                if (data.trackUri && !matchesTrack(before, data.trackUri)) return;
                const position = Math.max(0, Math.min(before.duration, Math.floor(Number(data.position) || 0)));
                await confirmTransport(state => matchesTrack(state, uri) && Math.abs(state.position - position) < seekTolerance,
                    () => player.seek(position));
            } else {
                if (before.disallows?.[type === "next" ? "skipping_next" : "skipping_prev"]) return;
                const window = JSON.stringify(before.track_window);
                await confirmTransport(state => !state.loading &&
                    (!matchesTrack(state, uri) || state.position + seekTolerance < before.position || JSON.stringify(state.track_window) !== window),
                    () => type === "next" ? player.nextTrack() : player.previousTrack());
            }
        }).catch(error => {
            if (closed) return;
            if (error.message === "transport_timeout") {
                transportEpoch++;
                send({ type: "error", code: "transport_timeout" });
            } else if (!preparing && epoch === transportEpoch) {
                send({ type: "error", code: "transport_error" });
            }
        }).finally(() => {
            pendingTransports--;
            stateGeneration++;
        });
        transportQueue.then(() => {
            if (!closed && pendingTransports === 0) refreshState();
        });
    }

    function updateVolume(value) {
        volume = clampVolume(value);
        const revision = ++volumeRevision;
        if (!player) return;
        volumeQueue = volumeQueue.then(() => {
            if (!closed && revision === volumeRevision) return player.setVolume(volume);
        }).catch(() => {
            if (!closed) send({ type: "error", code: "volume_error" });
        });
    }

    function connect() {
        if (!sdkReady || !configuration || player) return;
        player = new Spotify.Player({
            name: configuration.name,
            volume,
            enableMediaSession: true,
            getOAuthToken: callback => {
                const id = ++tokenRequest;
                callbacks.set(id, callback);
                send({ type: "token", id });
            }
        });
        for (const type of ["initialization_error", "authentication_error", "account_error", "playback_error"]) {
            player.addListener(type, () => {
                if (!preparing || type !== "playback_error") send({ type: "error", code: type });
            });
        }
        player.addListener("ready", ({ device_id }) => {
            disconnected = false;
            clearInterval(progressTimer);
            progressTimer = setInterval(refreshState, 1000);
            send({ type: "ready", deviceId: device_id });
        });
        player.addListener("not_ready", () => {
            disconnected = true;
            transportEpoch++;
            for (const accept of stateWaiters) accept.cancel();
            clearInterval(progressTimer);
            stateGeneration++;
            send({ type: "error", code: "not_ready" });
        });
        player.addListener("player_state_changed", state => {
            observeState(state);
        });
        player.addListener("autoplay_failed", () => send({ type: "error", code: "autoplay_failed" }));
        player.connect().then(connected => {
            if (!connected) send({ type: "error", code: "initialization_error" });
        }).catch(() => send({ type: "error", code: "initialization_error" }));
    }

    window.onSpotifyWebPlaybackSDKReady = () => {
        sdkReady = true;
        connect();
    };
    window.chrome.webview.addEventListener("message", ({ data }) => {
        if (data.type === "connect") {
            configuration = data;
            volume = clampVolume(data.volume);
            connect();
        } else if (data.type === "token") {
            const callback = callbacks.get(data.id);
            callbacks.delete(data.id);
            if (callback) callback(data.token);
        } else if (["pause", "resume", "next", "previous", "seek"].includes(data.type) && player) {
            enqueueTransport(data.type, data);
        } else if (data.type === "prepare" && player) {
            preparing = true;
            stateGeneration++;
            transportQueue.then(() => {
                if (!closed) {
                    stateGeneration++;
                    startRequestedAt = Date.now();
                    send({ type: "prepared", id: data.id });
                }
            });
        } else if (data.type === "refresh" && player) {
            if (!preparing) startRequestedAt = Date.now();
            preparing = false;
            expectedStart = data.trackUri || null;
            stateGeneration++;
            refreshState();
        } else if (data.type === "volume") {
            updateVolume(data.volume);
        }
    });
    window.addEventListener("pagehide", () => {
        closed = true;
        transportEpoch++;
        for (const accept of stateWaiters) accept.cancel();
        stateGeneration++;
        callbacks.clear();
        clearInterval(progressTimer);
        if (player) player.disconnect();
        if (silentSource) silentSource.stop();
        if (audioContext) audioContext.close().catch(() => {});
    });
    initializeAudio();
})();
