"use strict";

// Serialized into the isolated world of the approved top-level document only.
// Keep this function self-contained. No page messages, page code or media URLs.
function monitorDocument(origin, id) {
    if (location.origin !== origin || window !== window.top) return false;
    const api = globalThis.browser ?? chrome;
    const port = api.runtime.connect({ name: id });
    const listeners = new AbortController();
    let lastTick = -Infinity;
    let removalCheck;
    let lastState;
    let stopped = false;
    let owned;
    // undefined: normal discovery. null: a lost pause target must not fall
    // through to a different idle player. Fresh playback resets discovery.
    let pausedTarget;
    const worldwide = origin === "https://www.worldwidefm.net";
    let liveButton;
    let liveObserver;
    let livePaused = false;

    // One reversible adjustment per document. Never keep a detached player or stream alive.
    function owns(media) {
        return !!owned && !!media && media === owned.element.deref() && media.currentSrc === owned.src &&
            (media.srcObject ?? null) === (owned.stream ? owned.stream.deref() : null) &&
            media.volume === owned.applied;
    }

    function restoreVolume() {
        if (!owned) return false;
        const prior = owned;
        const media = prior.element.deref();
        const unchanged = owns(media);
        owned = undefined;
        if (!unchanged || !media.isConnected) return false;
        try {
            media.volume = prior.original;
            return media.volume === prior.original;
        } catch { return false; }
    }

    function setVolume(media, value) {
        if (!Number.isFinite(value) || value < 0 || value > 1) return false;
        if (owned && !owns(media)) {
            restoreVolume();
            return false;
        }
        if (value === media.volume) return true;
        const prior = owned ?? {
            element: new WeakRef(media), src: media.currentSrc,
            stream: media.srcObject ? new WeakRef(media.srcObject) : null, original: media.volume
        };
        media.volume = value;
        if (media.volume !== value) return false;
        prior.applied = value;
        owned = value === prior.original ? undefined : prior;
        return true;
    }

    function stop() {
        if (stopped) return;
        stopped = true;
        pausedTarget = undefined;
        liveObserver?.disconnect();
        liveButton = undefined;
        clearTimeout(removalCheck);
        listeners.abort();
        restoreVolume();
        port.disconnect();
    }

    function visibleButton(button) {
        return button.getClientRects().length &&
            button.checkVisibility?.({ visibilityProperty: true, opacityProperty: true });
    }

    function enabledButton(button) {
        return !button.form && !button.disabled && !button.matches?.(":disabled") && button.getAttribute("aria-disabled") !== "true" &&
            !button.closest("[inert], [aria-hidden=true]");
    }

    // Worldwide FM uses an off-document Audio object. Only the live toggle
    // exposes its state. Never switch an archive listener to the live stream.
    function worldwideControl() {
        const buttons = document.querySelectorAll('button[data-testid="live-player-toggle"]');
        if (location.origin !== origin || buttons.length !== 1 ||
            document.querySelector('audio,video,iframe[allow*="autoplay"],button[aria-label="Close player"]') ||
            !visibleButton(buttons[0]) || !enabledButton(buttons[0])) {
            livePaused = false;
            return null;
        }
        const button = buttons[0];
        if (button !== liveButton?.deref()) {
            livePaused = false;
            liveButton = new WeakRef(button);
            liveObserver ??= new MutationObserver(() => report());
            liveObserver.disconnect();
            liveObserver.observe(button, { attributeFilter: ["data-state", "data-loading", "disabled"] });
        }
        const state = button.getAttribute("data-state");
        if (state !== "paused") livePaused = false;
        if (button.getAttribute("data-loading") !== "false" ||
            (state !== "playing" && state !== "paused")) return null;
        return { button, playing: state === "playing" };
    }

    async function controlWorldwide(action) {
        const current = worldwideControl();
        if (!current || (!current.playing && !livePaused)) return false;
        if (action === "status") return true;
        if (action !== "play" && action !== "pause" && action !== "toggle") return false;
        const play = action === "toggle" ? !current.playing : action === "play";
        if (play === current.playing) return true;
        livePaused = false;
        current.button.click();
        return waitForPlayback(() => {
            const updated = worldwideControl();
            if (updated?.button !== current.button || updated.playing !== play) return false;
            livePaused = !play;
            return true;
        });
    }

    // NTS clears the live audio source on pause. Never reconstruct a stream
    // URL. Only the site's original, visible channel button can restart it.
    function ntsControl(media, playing, prior) {
        if (origin !== "https://www.nts.live" || location.origin !== origin ||
            media.id !== "nts-player-audio") return null;
        const players = document.querySelectorAll("#nts-player-audio");
        if (players.length !== 1 || players[0] !== media) return null;
        let match;
        for (const row of document.querySelectorAll("#nts-live-header .live-channel")) {
            const active = row.classList.contains("live-channel--playing");
            if (!playing && active) return null;
            if (active !== playing) continue;
            let button = row;
            if (!row.matches("button.live-channel--collapsed")) {
                const pictures = row.querySelectorAll("button.live-channel-picture");
                if (pictures.length !== 1) return null;
                button = pictures[0];
            }
            if (!visibleButton(button)) continue;
            const channel = row.querySelector(".channel-icon")?.textContent.trim();
            if (prior && channel !== prior.channel) {
                if (active) return null;
                continue;
            }
            if (match || !enabledButton(button) || !["1", "2"].includes(channel) || row.classList.contains("channel-2") !== (channel === "2") ||
                button.classList.contains("broadcast-empty") ||
                row.querySelector(".live-channel--collapsed__icon.nts-icon--disabled")) return null;
            match = { channel, button };
        }
        return match && (!prior || match.button === prior.button.deref()) ? match : null;
    }

    function rememberPause(media) {
        const control = ntsControl(media, true);
        // Avoid retaining a large inline data URL for an idle document.
        if (media.currentSrc.length > 4096) return null;
        return {
            element: new WeakRef(media), src: media.currentSrc,
            stream: media.srcObject ? new WeakRef(media.srcObject) : null,
            radio: control && { channel: control.channel, button: new WeakRef(control.button) }
        };
    }

    function stillPaused(media, target) {
        if (!media?.isConnected || !media.paused || media.ended || media.error) return false;
        if (target.radio && !media.currentSrc && !media.srcObject && !media.readyState)
            return !target.stream && !!ntsControl(media, false, target.radio);
        return media.currentSrc === target.src &&
            (target.stream ? !!media.srcObject && media.srcObject === target.stream.deref() :
                !media.srcObject && !!target.src);
    }

    function select(remember = false) {
        let only = null;
        let active = null;
        let count = 0;
        const prior = pausedTarget?.element.deref();
        let present = false;
        for (const media of document.querySelectorAll("audio,video")) {
            if (media === prior) present = true;
            if (!(media instanceof HTMLMediaElement) || media.error ||
                (!media.currentSrc && !media.srcObject && !media.readyState)) continue;
            only = media;
            count++;
            if (media.paused || media.ended) continue;
            if (active) {
                pausedTarget = null;
                return null;
            }
            active = media;
        }
        if (active) {
            pausedTarget = remember && (count > 1 || origin === "https://www.nts.live") ? rememberPause(active) : undefined;
            return active;
        }
        if (pausedTarget === undefined) return count === 1 ? only : null;
        if (present && stillPaused(prior, pausedTarget)) return prior;
        pausedTarget = null;
        return null;
    }

    function seconds(value) {
        return Number.isFinite(value) && value >= 0 && value <= 31536000 ? value : 0;
    }

    function report(request, ok) {
        if (stopped) return;
        const media = worldwide ? null : select();
        const live = worldwide ? worldwideControl() : null;
        const duration = seconds(media?.duration);
        const playing = live?.playing ?? (!!media && !media.paused && !media.ended);
        clearTimeout(removalCheck);
        if (playing) {
            // Removal from the DOM may not generate a pause event.
            removalCheck = setTimeout(() => report(), 3500);
        }
        lastTick = performance.now();
        // Standalone media files may use the full URL (including query data) as their title.
        const summary = media || (live && (live.playing || livePaused)) ? document.title.slice(0, 256).replace(/[\p{Cc}\p{Cf}\p{Cs}]/gu, " ").trim() : "";
        const title = /:\/\/|www\./i.test(summary) ? "" : summary;
        const canSeek = !!media && !pausedTarget && !!seekWindow(media);
        const volume = pausedTarget ? -1 : media?.volume ?? -1;
        // Commands always report the live position. Timeline ticks alone should not
        // repeatedly serialize every authorized tab or wake the desktop UI.
        if (request === undefined && lastState && title === lastState.title &&
            playing === lastState.playing && duration === lastState.duration &&
            canSeek === lastState.canSeek && volume === lastState.volume) return;
        lastState = { title, playing, position: seconds(media?.currentTime), duration, canSeek, volume };
        port.postMessage({ state: lastState, request, ok });
    }

    function inAdBreak() {
        return (location.hostname === "music.youtube.com" || location.hostname === "www.youtube.com" ||
            location.hostname === "youtube.com") && !!document.querySelector(".ad-showing");
    }

    function seekWindow(media) {
        // The same video element can temporarily expose an ad's seekable range.
        if (!seconds(media.duration) || media.seeking || inAdBreak()) return null;
        const ranges = media.seekable;
        const current = media.currentTime;
        for (let i = 0; i < ranges.length; i++) {
            const start = ranges.start(i);
            const end = ranges.end(i);
            if (end > start && current >= start && current <= end) return { start, end };
        }
        return null;
    }

    function move(media, step) {
        if (!Number.isFinite(step) || !step) return false;
        const range = seekWindow(media);
        if (!range) return false;
        const current = media.currentTime;
        const target = Math.max(range.start, Math.min(range.end, current + step));
        if (current === target) return false;
        // A seeked event can belong to a replacement track on the same element.
        // Never retry a relative seek after a transition or a refused assignment.
        const source = media.currentSrc;
        const stream = media.srcObject;
        return new Promise(resolve => {
            const cancelled = () => finish(false);
            const timer = setTimeout(cancelled, 1200);
            const applied = () => finish(!stopped && media === select() && !media.seeking &&
                media.currentSrc === source && media.srcObject === stream && !inAdBreak() &&
                Math.abs(media.currentTime - target) <= .35);
            function finish(ok) {
                clearTimeout(timer);
                media.removeEventListener("seeked", applied);
                media.removeEventListener("emptied", cancelled);
                listeners.signal.removeEventListener("abort", cancelled);
                resolve(ok);
            }
            media.addEventListener("seeked", applied);
            media.addEventListener("emptied", cancelled);
            listeners.signal.addEventListener("abort", cancelled);
            try { media.currentTime = target; } catch { finish(false); }
        });
    }

    function navigate(next) {
        // Only use the player's own transport controls on known sites.
        let selector;
        const direction = next ? "next" : "previous";
        switch (location.hostname) {
            case "www.youtube.com":
            case "youtube.com":
                selector = "#movie_player .ytp-" + (next ? "next" : "prev") + "-button";
                break;
            case "music.youtube.com":
                selector = "ytmusic-player-bar ." + direction + "-button";
                break;
            default: return false;
        }
        const buttons = document.querySelectorAll(selector);
        if (buttons.length !== 1) return false;
        const button = buttons[0];
        if (!(button instanceof HTMLElement) || button.disabled || button.getAttribute("aria-disabled") === "true" ||
            !button.getClientRects().length) return false;
        button.click();
        return true;
    }

    async function restartRadio(media, radio) {
        // Edge retains the previous blob in currentSrc while NTS removes
        // src and updates its header. Recheck the settled state at Play,
        // after select() has verified the original element and source.
        if (media.src || media.querySelector("source[src]") ||
            (media.currentSrc && (media.networkState !== 0 || !media.currentSrc.startsWith("blob:")))) return false;
        const control = ntsControl(media, false, radio);
        if (!control) return false;
        control.button.click();
        // The HLS source can still be buffering when both the player and
        // the channel report Playing. Confirm the command, not audio output.
        return waitForPlayback(() => media.isConnected && !media.error && !media.paused && !media.ended &&
            (media.srcObject || (media.currentSrc && media.networkState !== 0)) && select() === media && !!ntsControl(media, true, radio));
    }

    async function waitForPlayback(confirmed) {
        // A live stream can take time to attach. Never click twice or fall
        // back to an unrelated element if the page changes during startup.
        const deadline = performance.now() + 1250;
        while (!stopped) {
            if (confirmed()) return true;
            if (performance.now() >= deadline) break;
            await new Promise(resolve => setTimeout(resolve, 50));
        }
        return false;
    }

    async function playOnce(media) {
        try { await media.play(); }
        catch (error) {
            // A site can abort the native play promise while restarting its own
            // pipeline. Observe the same element once, without sending a second play.
            if (error?.name !== "AbortError") return false;
        }
        if (!stopped && media.paused && media === select()) {
            await new Promise(resolve => {
                const timer = setTimeout(finish, 600);
                function finish() {
                    clearTimeout(timer);
                    media.removeEventListener("playing", finish);
                    resolve();
                }
                media.addEventListener("playing", finish, { once: true, signal: listeners.signal });
            });
        }
        return !stopped && !media.paused && media === select();
    }

    async function run({ action, value }) {
        if (stopped) return false;
        if (worldwide) return controlWorldwide(action);
        if (action === "status") return !!select();
        if (action === "restoreVolume") return restoreVolume();
        const media = select(action === "pause" || action === "toggle");
        if (!media) return false;
        // Only playback and status can use the remembered target. Do not
        // extend a pin to edits, navigation or seeks on ambiguous idle media.
        if (pausedTarget && media.paused) {
            if (action === "pause") return true;
            if (action !== "play" && action !== "toggle") return false;
            if (pausedTarget.radio && !media.readyState && !media.srcObject)
                return restartRadio(media, pausedTarget.radio);
        }
        switch (action) {
            case "toggle":
            case "play":
            case "pause": {
                const play = action === "play" || (action === "toggle" && media.paused);
                if (play) return playOnce(media);
                media.pause();
                return !stopped && media === select() && media.paused;
            }
            case "seek": return move(media, value);
            case "volume": return setVolume(media, value);
            case "next":
            case "previous": return navigate(action === "next");
            default: return false;
        }
    }

    port.onDisconnect.addListener(stop);
    port.onMessage.addListener(async command => {
        let ok = false;
        // Recheck after delivery to this renderer. Unpin cleanup originates in
        // the extension and has no desktop request or deadline.
        const cleanup = command.request === undefined && command.action === "restoreVolume";
        if (cleanup || (Number.isSafeInteger(command.expiresAt) && Date.now() < command.expiresAt)) {
            try { ok = await run(command); } catch { /* Autoplay and site policies can reject commands. */ }
        }
        report(command.request, ok);
    });
    window.addEventListener("pagehide", stop, { once: true, signal: listeners.signal });
    for (const event of ["playing", "pause", "ended", "emptied", "seeked", "loadedmetadata",
        "durationchange", "volumechange", "timeupdate"]) {
        document.addEventListener(event, e => {
            if (!e.isTrusted || !(e.target instanceof HTMLMediaElement)) return;
            if (pausedTarget && e.target === pausedTarget.element.deref() &&
                (event === "ended" || (event === "emptied" && !pausedTarget.radio))) pausedTarget = null;
            if (owned && e.target === owned.element.deref() && (event === "emptied" || !owns(e.target)))
                owned = undefined;
            if (event !== "timeupdate" || performance.now() - lastTick >= 2000) report();
        }, { capture: true, signal: listeners.signal });
    }
    report();
    return true;
}
