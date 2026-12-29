"use strict";

// Injected as one self-contained function in the authorized top-level document.
// Browser activity and an advancing player clock must agree before any click.
function monitorSoundCloudDocument(origin, id) {
    if (origin !== "https://soundcloud.com" || location.origin !== origin || window !== window.top) return false;
    const api = globalThis.browser ?? chrome;
    const port = api.runtime.connect({ name: id });
    monitorSoundCloud(document, port, soundCloudAdapter(document, Date.now));
    return true;

    function soundCloudAdapter(page, now) {
        let prior, paused, busy = false, closed = false;
        let generation = 0;
        const one = (root, selector) => {
            const nodes = root.querySelectorAll(selector);
            return nodes.length === 1 ? nodes[0] : null;
        };
        const usable = button => !!button && !button.form && !button.disabled &&
            button.getAttribute("aria-disabled") !== "true" &&
            !button.closest("[inert],[aria-hidden=true],:disabled") &&
            !!button.getClientRects().length &&
            !!button.checkVisibility?.({ visibilityProperty: true, opacityProperty: true });

        function read() {
            if (closed || page.location.origin !== "https://soundcloud.com" ||
                (page.visibilityState !== "visible" && page.visibilityState !== "hidden") ||
                page.prerendering || page.querySelector("audio,video,.auth-modal,.playControls__ad,.playControls.m-ad")) return null;
            // SoundCloud retains hidden dialog markup after sign-in.
            for (const dialog of page.querySelectorAll("[aria-modal=true]")) {
                if (dialog.checkVisibility?.({ visibilityProperty: true }) !== false) return null;
            }
            const bar = one(page, ".playControls__elements");
            if (!bar) return null;
            const toggle = one(bar, "button.playControls__play");
            const link = one(bar, ".playbackSoundBadge__titleLink")?.getAttribute("href");
            const clock = one(bar, ".playbackTimeline__timePassed")?.textContent.trim().match(/\d+(?::[0-5]\d){1,2}$/);
            if (!usable(toggle) || !link || !clock) return null;
            let url;
            try { url = new URL(link, page.location.origin); } catch { return null; }
            if (url.origin !== page.location.origin || !/^\/[\w-]+\/[\w-]+\/?$/.test(url.pathname)) return null;
            return { bar, toggle, track: url.pathname, playing: toggle.classList.contains("playing"),
                seconds: clock[0].split(":").reduce((sum, part) => sum * 60 + Number(part), 0) };
        }

        const same = (a, b) => !!a && !!b && a.bar === b.bar && a.toggle === b.toggle && a.track === b.track;
        const button = (bar, next) => one(bar, next ? "button.playControls__next" : "button.playControls__prev");

        // No timer or observer at rest. Require advancing local playback before
        // touching a queue. A site-initiated pause never authorizes a later Play.
        const unavailable = { pause: false, play: false, next: false, previous: false, expiresIn: 0 };
        function sample(audible) {
            if (audible !== true && !paused) {
                prior = undefined;
                return unavailable;
            }
            const current = read();
            const time = now();
            if (paused && (!same(paused, current) || current.playing || (paused.quiet && audible !== false) ||
                current.seconds !== paused.seconds || time < paused.time || time - paused.time > 30000)) paused = undefined;
            // A lingering audible flag is normal immediately after Pause. Once
            // quiet, fresh audio must not grant another chance to resume.
            if (paused && audible === false) paused.quiet = true;
            if (!current?.playing || audible !== true) prior = undefined;
            else if (!same(prior, current) || time < prior.time || time - prior.time > 2500 || current.seconds < prior.seconds ||
                current.seconds - prior.seconds > 3) prior = { ...current, time, ready: false };
            else if (current.seconds > prior.seconds) prior = { ...current, time, ready: true };
            return { pause: !!prior?.ready, play: !!paused && audible === false,
                expiresIn: paused ? 30001 - (time - paused.time) : 0,
                next: !!prior?.ready && usable(button(current.bar, true)),
                previous: !!prior?.ready && usable(button(current.bar, false)) };
        }

        async function command(action, audible, wait, expiresAt) {
            if (busy || closed || !Number.isFinite(expiresAt) || now() >= expiresAt ||
                !["play", "pause", "previous", "next"].includes(action)) return "refused";
            const allowed = sample(audible);
            if (!allowed[action]) return "refused";
            // sample() just checked these elements synchronously. Use the same
            // snapshot rather than scanning the document again for this click.
            const before = action === "play" ? paused : prior;
            const skip = action === "previous" || action === "next";
            const target = skip ? button(before.bar, action === "next") : before.toggle;
            if (!usable(target) || now() >= expiresAt) return "refused";
            const token = generation;
            busy = true;
            prior = paused = undefined;
            try {
                target.click();
                const end = now() + 1350;
                await Promise.resolve();
                while (!closed && token === generation && now() < end) {
                    const after = read();
                    if (!after || after.bar !== before.bar || after.toggle !== before.toggle) break;
                    if (skip) {
                        if (after.playing && after.track !== before.track) return "changed";
                        if (after.playing && action === "previous" && before.seconds >= 3 && after.seconds <= 1) return "restarted";
                    } else {
                        if (!same(before, after)) break;
                        if (action === "pause" && !after.playing) {
                            paused = { ...after, time: now() };
                            return "paused";
                        }
                        if (action === "play" && after.playing) return "started";
                    }
                    await wait(75);
                }
                return "unconfirmed";
            } catch {
                // A failing read after dispatch cannot prove that the click failed.
                return "unconfirmed";
            } finally { busy = false; }
        }

        function reset() { generation++; prior = paused = undefined; }
        function interrupt() {
            if (!busy && !paused) return false;
            reset();
            return true;
        }
        return { sample, command, reset, interrupt, stop() { closed = true; reset(); } };
    }

    function monitorSoundCloud(page, port, adapter) {
        const events = new AbortController();
        let audible, timer, previous, busy = false, stopped = false;

        function report(request, ok) {
            if (stopped || (busy && request === undefined)) return;
            clearTimeout(timer);
            const s = adapter.sample(audible);
            const controls = (s.pause || s.play ? 1 : 0) | (s.previous ? 4 : 0) | (s.next ? 8 : 0);
            const playing = s.pause;
            const key = controls | (playing ? 16 : 0);
            if (audible === true) timer = setTimeout(() => report(), 1000);
            else if (s.expiresIn > 0) timer = setTimeout(() => report(), s.expiresIn);
            if (request === undefined && key === previous) return;
            previous = key;
            // Keep the desktop label stable while the clock catches up. Never
            // export the private track link or invent a timeline.
            const state = { title: "SoundCloud", playing, position: 0,
                duration: 0, volume: -1, canSeek: false };
            port.postMessage({ state, available: !!controls, controls, request,
                ok: request === undefined ? undefined : ok === undefined ? !!controls : ok });
        }

        function activity(message) {
            audible = !message.conflict && message.muted === false && typeof message.audible === "boolean"
                ? message.audible : undefined;
            if (audible === undefined) adapter.reset();
        }

        function stop() {
            if (stopped) return;
            stopped = true;
            clearTimeout(timer);
            events.abort();
            adapter.stop();
            port.disconnect();
        }

        function manual(event) {
            // Never inspect key values. Only interrupt an in-flight command or
            // relinquish a pause. Unrelated input should not restart discovery.
            if (event.isTrusted && adapter.interrupt()) report();
        }
        for (const name of ["pointerdown", "keydown"])
            page.addEventListener(name, manual, { capture: true, signal: events.signal });
        page.defaultView.addEventListener("pagehide", stop, { once: true, signal: events.signal });
        port.onDisconnect.addListener(stop);
        port.onMessage.addListener(async message => {
            if (stopped) return;
            if (message.type === "activity") {
                if (message.reset) adapter.reset();
                activity(message);
                return report();
            }
            const { request, action, expiresAt } = message;
            if (typeof request !== "string") return;
            if (busy || !Number.isSafeInteger(expiresAt) || Date.now() >= expiresAt) return report(request, false);
            activity(message);
            if (action === "status") return report(request);
            const target = action === "toggle" ? (adapter.sample(audible).pause ? "pause" : "play") : action;
            busy = true;
            let ok = false;
            try {
                const outcome = await adapter.command(target, audible,
                    ms => new Promise(resolve => setTimeout(resolve, ms)), expiresAt);
                ok = outcome === "unconfirmed" ? null : ["paused", "started", "changed", "restarted"].includes(outcome);
            } catch { adapter.reset(); }
            finally { busy = false; }
            report(request, ok);
        });
        report();
    }
}
