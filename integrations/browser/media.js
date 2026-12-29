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
    let lastControls;
    let stopped = false;
    const pendingPlays = new WeakSet();
    // undefined: normal discovery. null: a lost pause target must not fall
    // through to a different idle player. Fresh playback resets discovery.
    let pausedTarget;
    const worldwide = origin === "https://www.worldwidefm.net";
    const bandcamp = /^https:\/\/[a-z0-9-]+\.bandcamp\.com$/.test(origin);
    let liveButton;
    let liveObserver;
    let livePaused = false;

    function stop() {
        if (stopped) return;
        stopped = true;
        pausedTarget = undefined;
        liveObserver?.disconnect();
        liveButton = undefined;
        clearTimeout(removalCheck);
        listeners.abort();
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
            document.querySelector('audio,video,iframe[allow*="autoplay"],button[aria-label="Close player"]')) {
            liveObserver?.disconnect();
            liveButton = undefined;
            livePaused = false;
            return null;
        }
        const button = buttons[0];
        if (button !== liveButton?.deref()) {
            livePaused = false;
            liveButton = new WeakRef(button);
            liveObserver ??= new MutationObserver(() => report());
            liveObserver.disconnect();
            liveObserver.observe(button, { attributeFilter: ["data-state", "data-loading", "disabled", "aria-disabled"] });
        }
        if (!visibleButton(button) || !enabledButton(button)) {
            livePaused = false;
            return null;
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
        const observed = liveButton;
        return clickRadio(current.button, () => {
            const updated = worldwideControl();
            if (updated?.button !== current.button || updated.playing !== play || (!play && observed !== liveButton)) return false;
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

    function rememberPause(media, multiple) {
        const control = ntsControl(media, true);
        // Don't retain a large inline URL in an idle document. For one
        // player, track the element and invalidate it on the native emptied
        // event. Never extend this concession to a multi-player or radio page.
        const restricted = multiple || origin === "https://www.nts.live";
        const src = media.currentSrc.length <= 4096 ? media.currentSrc : null;
        if (src === null && restricted) return null;
        return {
            restricted, element: new WeakRef(media), src,
            stream: media.srcObject ? new WeakRef(media.srcObject) : null,
            radio: control && { channel: control.channel, button: new WeakRef(control.button) }
        };
    }

    function stillPaused(media, target) {
        if (!media?.isConnected || !media.paused || media.ended || media.error) return false;
        if (target.radio && !media.currentSrc && !media.srcObject && !media.readyState)
            return !target.stream && !!ntsControl(media, false, target.radio);
        if (target.src === null) return !target.stream && !media.srcObject && media.currentSrc.length > 4096 && !!media.readyState;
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
        // A muted looping video can be decorative. Don't command it or
        // substitute another player just because the loop is the only active one.
        // A remembered multi-player target can turn into a decorative loop
        // while paused, even though its element and source are unchanged.
        const candidate = active ?? (present ? prior : count === 1 ? only : null);
        if (candidate?.localName === "video" && candidate.loop && candidate.muted) {
            pausedTarget = null;
            return null;
        }
        if (active) {
            pausedTarget = remember ? rememberPause(active, count > 1) : undefined;
            return active;
        }
        if (pausedTarget === undefined) return count === 1 ? only : null;
        if (present && (count <= 1 || pausedTarget.restricted) && stillPaused(prior, pausedTarget)) return prior;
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
        const available = !!media || !!(live && (live.playing || livePaused));
        const summary = available ? document.title.slice(0, 256).replace(/[\p{Cc}\p{Cf}\p{Cs}]/gu, " ").trim() : "";
        const title = /:\/\/|www\./i.test(summary) ? "" : summary;
        const canSeek = !!media && !pausedTarget?.restricted && !!seekWindow(media);
        const volume = pausedTarget?.restricted ? -1 : media?.volume ?? -1;
        // BrowserControls v1. This is a snapshot for display only. A command
        // always rechecks the current player and its buttons before acting.
        let controls = available ? 1 : 0;
        if (canSeek) controls |= 2;
        if (media && !pausedTarget?.restricted) {
            if (trackButton(media, false)) controls |= 4;
            if (trackButton(media, true)) controls |= 8;
        }
        // Commands always report the live position. Timeline ticks alone should not
        // repeatedly serialize every authorized tab or wake the desktop UI.
        if (request === undefined && lastState && controls === lastControls && title === lastState.title &&
            playing === lastState.playing && duration === lastState.duration &&
            canSeek === lastState.canSeek && volume === lastState.volume) return;
        lastState = { title, playing, position: seconds(media?.currentTime), duration, canSeek, volume };
        lastControls = controls;
        port.postMessage({ state: lastState, available, controls, request, ok });
    }

    function inAdBreak() {
        return (location.hostname === "music.youtube.com" || location.hostname === "www.youtube.com" ||
            location.hostname === "youtube.com") && !!document.querySelector(".ad-showing");
    }

    function seekWindow(media) {
        // The same video element can temporarily expose an ad's seekable range.
        // Some players expose a range before metadata. Assigning currentTime
        // then would queue a future start position even if this command times out.
        if (media.readyState === 0 || !seconds(media.duration) || media.seeking || inAdBreak()) return null;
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
            const timer = setTimeout(() => finish(null), 1200);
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

    function trackButton(media, next) {
        // Only use the player's own transport controls on known sites.
        if (inAdBreak()) return null;
        let selector;
        let owner;
        const direction = next ? "next" : "previous";
        switch (location.hostname) {
            case "www.youtube.com":
            case "youtube.com":
                owner = media.closest("#movie_player");
                if (!owner) return null;
                selector = "#movie_player .ytp-" + (next ? "next" : "prev") + "-button";
                break;
            case "music.youtube.com":
                // The transport is outside the media element's player.
                if (!media.closest("ytmusic-player") || document.querySelectorAll("ytmusic-player").length !== 1) return null;
                // Both layouts can appear during a transition. Require a single
                // matching control across them, including hidden duplicates.
                selector = "ytmusic-player-bar ." + direction + "-button, " +
                    "ytmusic-miniplayer ytmusic-wiz-player-controls .ytmusicPlayerControls" +
                    (next ? "Next" : "Previous") + "Button > button";
                break;
            case "music.apple.com":
                // The album list has its own controls. Only use the unique
                // playback bar paired with Apple's main audio element.
                if (origin !== "https://music.apple.com" || !media.matches("audio#apple-music-player") ||
                    document.querySelectorAll("#apple-music-player").length !== 1 ||
                    document.querySelectorAll('[data-testid="playback-controls-main"]').length !== 1) return null;
                selector = '[data-testid="playback-controls-main"] [data-testid="playback-control-item-skip"].' +
                    direction + ' > button.skip__button';
                break;
            default:
                // Bandcamp's album controls wrap a clickable child. Ignore
                // embeds, track pages, idle players and ambiguous albums.
                if (!bandcamp || !location.pathname.startsWith("/album/") ||
                    media.localName !== "audio" || media.paused ||
                    document.querySelectorAll(".inline_player").length !== 1 ||
                    !document.querySelector(".inline_player .playbutton.playing") ||
                    document.querySelectorAll("#track_table tr.current_track").length !== 1) return null;
                for (const other of document.querySelectorAll("audio,video"))
                    if (other !== media && (other.currentSrc || other.srcObject || other.readyState)) return null;
                selector = '.inline_player a[role="button"]:not([href]) > .' +
                    (next ? "next" : "prev") + "button:not(.hiddenelem)";
        }
        const buttons = document.querySelectorAll(selector);
        if (buttons.length !== 1) return null;
        const button = buttons[0];
        if (!(button instanceof HTMLElement) || !enabledButton(button) ||
            (owner && button.closest("#movie_player") !== owner)) return null;
        if (bandcamp) {
            const wrapper = button.parentElement;
            return wrapper && enabledButton(wrapper) && visibleButton(wrapper) && visibleButton(button) ? button : null;
        }
        // YouTube fades its controls while the pointer is idle.
        const visible = location.hostname === "music.apple.com" ? visibleButton(button) : button.getClientRects().length;
        return visible ? button : null;
    }

    function navigate(media, next) {
        const button = trackButton(media, next);
        if (!button) return false;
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
        // Consume the original pause even if the site never acknowledges the
        // restart. A second click could stop a stream that is still connecting.
        pausedTarget = null;
        // The HLS source can still be buffering when both the player and
        // the channel report Playing. Confirm the command, not audio output.
        return clickRadio(control.button, () => media.isConnected && !media.error && !media.paused && !media.ended &&
            (media.srcObject || (media.currentSrc && media.networkState !== 0)) && select() === media && !!ntsControl(media, true, radio));
    }

    async function clickRadio(button, confirmed) {
        // Once clicked, a delayed or missing response is unconfirmed. Never
        // click twice or fall back to a different channel while buffering.
        try {
            let previous = performance.now();
            const deadline = previous + 1250;
            button.click();
            while (!stopped) {
                if (confirmed()) return true;
                // Hidden tabs can deliver a 50 ms timer a second later. Avoid
                // waiting for another such tick beyond the bridge deadline.
                const now = performance.now();
                if (now + Math.max(50, now - previous) > deadline) break;
                previous = now;
                await new Promise(resolve => setTimeout(resolve, 50));
            }
        } catch { /* The site may already have acted on the click. */ }
        return null;
    }

    async function playOnce(media) {
        // Buffering can outlive the command. Keep the pin but never replay or
        // invert an unresolved request. Explicit Pause can still cancel playback.
        const source = media.currentSrc;
        const stream = media.srcObject;
        pendingPlays.add(media);
        let timer;
        try {
            const result = await Promise.race([
                confirmPlay(media).finally(() => pendingPlays.delete(media)),
                new Promise(resolve => { timer = setTimeout(() => resolve(null), 1200); })
            ]);
            // The site can replace the track on the same element mid-request.
            return media.currentSrc === source && media.srcObject === stream ? result : null;
        } finally { clearTimeout(timer); }
    }

    async function confirmPlay(media) {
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
        return !stopped && !media.paused && media === select() ? true : null;
    }

    async function run({ action, value }) {
        if (stopped) return false;
        if (worldwide) return controlWorldwide(action);
        if (action === "status") return !!select();
        const media = select(action === "pause" || action === "toggle");
        if (!media) return false;
        // Allow only playback and status on ambiguous idle media. Keep
        // ordinary seek controls for a single paused player.
        if (pausedTarget?.restricted && media.paused) {
            if (action === "pause") return true;
            if (action !== "play" && action !== "toggle") return false;
            if (pausedTarget.radio && !media.readyState && !media.srcObject)
                return restartRadio(media, pausedTarget.radio);
        }
        switch (action) {
            case "toggle":
            case "play":
            case "pause": {
                if (action !== "pause" && pendingPlays.has(media)) return null;
                const play = action === "play" || (action === "toggle" && media.paused);
                if (play) return playOnce(media);
                media.pause();
                return !stopped && media === select() && media.paused;
            }
            case "seek": return move(media, value);
            case "next":
            case "previous": return navigate(media, action === "next");
            default: return false;
        }
    }

    port.onDisconnect.addListener(stop);
    port.onMessage.addListener(async command => {
        if (worldwide && command.type === "radio-audible") {
            // Fresh audio may come from a different stream. Recheck the current
            // control without carrying forward any prior permission to resume.
            liveButton = undefined;
            livePaused = false;
            report();
            return;
        }
        let ok = false;
        // Recheck the deadline after delivery to this renderer.
        if (Number.isSafeInteger(command.expiresAt) && Date.now() < command.expiresAt) {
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
            if (event !== "timeupdate" || performance.now() - lastTick >= 2000) report();
        }, { capture: true, signal: listeners.signal });
    }
    report();
    return true;
}
