"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { player } = require("./player");

test("titles are bounded and URL-like titles are omitted", () => {
    const { port } = player();
    assert.ok(port.sent[0].state.title.length <= 256);
    assert.ok(port.sent[0].state.title.startsWith("Track"));
    assert.equal(player("Media https://example.org/path?id=private").port.sent[0].state.title, "");
    assert.equal(player("\udfff").port.sent[0].state.title, "");
});

test("relative seeking respects gaps, range limits and unknown durations", async () => {
    const { send, elements } = player();
    assert.equal((await send("seek", 8)).state.position, 9);
    assert.equal((await send("seek", 1)).ok, false);
    assert.equal((await send("seek", -12)).state.position, 0);
    elements[0].duration = Infinity;
    assert.equal((await send("seek", 1)).ok, false);
    elements[0].duration = 30;
    elements[0].seekable = { length: 1, start: () => 0, end: () => 0 };
    assert.equal((await send("status")).state.canSeek, false);
});

test("a seek timing out after assignment is unconfirmed and never retried", async () => {
    let timeout, writes = 0;
    const { elements: [media], send, port } = player(undefined, undefined, context => {
        context.setTimeout = (callback, ms) => { if (ms === 1200) timeout = callback; };
    });
    Object.defineProperty(media, "currentTime", {
        get() { return this.position; },
        set(value) { this.position = value; writes++; }
    });
    await send("seek", 2);
    timeout();
    await new Promise(resolve => setImmediate(resolve));
    media.dispatchEvent(new Event("seeked"));
    assert.equal(port.sent.at(-1).ok, null);
    assert.equal(writes, 1);
});

test("a pre-metadata seekable range cannot queue a delayed jump", async () => {
    const { elements: [media], send } = player();
    media.readyState = 0;
    assert.equal((await send("status")).state.canSeek, false);
    assert.equal((await send("seek", 2)).ok, false);
    assert.equal(media.position, 4);
    media.readyState = 1;
    assert.equal((await send("status")).state.canSeek, true);
    assert.equal((await send("seek", 2)).ok, true);
    assert.equal(media.position, 6);
});

test("YouTube Music never seeks the ad or queues a jump for the next track", async () => {
    const { elements: [media], send, context } = player();
    context.location.hostname = "music.youtube.com";
    let ad = true;
    context.document.querySelector = selector => selector === ".ad-showing" && ad;
    assert.equal((await send("status")).state.canSeek, false);
    assert.equal((await send("seek", 2)).ok, false);
    ad = false;
    media.seeking = true;
    assert.equal((await send("seek", 2)).ok, false);
    media.seeking = false;
    assert.equal((await send("status")).state.position, 4);
    assert.equal((await send("seek", 2)).ok, true);
    assert.equal(media.currentTime, 6);
});

test("seek confirmation belongs to the original source even when the player is reused", async () => {
    for (const change of ["src", "stream", "emptied", "refused"]) {
        const { elements: [media], send } = player();
        let attempts = 0;
        Object.defineProperty(media, "currentTime", {
            get() { return this.position; },
            set(target) {
                attempts++;
                if (change !== "refused") this.position = target;
                if (change === "src") this.currentSrc = "other";
                if (change === "stream") this.srcObject = {};
                if (change === "emptied") this.dispatchEvent(new Event("emptied"));
                this.dispatchEvent(new Event("seeked"));
            }
        });
        assert.equal((await send("seek", 2)).ok, false, change);
        assert.equal(attempts, 1);
    }
});

test("Spotify Connect buttons and a changing clock cannot stand in for local media", async () => {
    const { elements, send, context } = player("Spotify", "https://open.spotify.com");
    context.location.hostname = "open.spotify.com";
    elements.length = 0;
    let clicks = 0, seconds = 0;
    context.document.querySelector = () => ({
        get textContent() { return "0:" + ++seconds; },
        disabled: false, click() { clicks++; }
    });
    for (const action of ["play", "pause", "toggle", "seek", "next", "previous", "volume"]) {
        const reply = await send(action, .5);
        assert.equal(reply.ok, false);
        assert.equal(reply.controls, 0);
        assert.equal(reply.state.canSeek, false);
        assert.equal(reply.state.title, "");
    }
    assert.equal(clicks, 0);
});

test("Spotify cannot resume a remembered player that became a decorative loop", async () => {
    const { elements, send } = player("Spotify", "https://open.spotify.com");
    const video = elements[0];
    video.localName = "video";
    const other = new video.constructor();
    other.paused = true;
    elements.push(other);
    assert.ok((await send("pause")).ok);
    Object.assign(video, { muted: true, loop: true });
    assert.equal((await send("status")).controls, 0);
    assert.equal((await send("play")).ok, false);
    assert.ok(video.paused && other.paused);
});

test("a decorative Spotify loop never stands in for the actual player", async () => {
    const { elements: [media], send } = player("Spotify", "https://open.spotify.com");
    Object.assign(media, { muted: true, loop: true, localName: "video" });
    for (const action of ["status", "toggle", "pause", "play", "volume", "seek", "next", "previous"]) {
        const result = await send(action, .5);
        assert.equal(result.ok, false);
        assert.equal(result.state.volume, -1);
        assert.equal(result.state.title, "");
    }
    assert.equal(media.paused, false);
    assert.equal(media.currentTime, 4);
    assert.equal(media.volume, 1);
    media.muted = false;
    assert.ok((await send("pause")).ok);
    assert.ok(media.paused);
});

test("YouTube and Music navigation cannot target unrelated players or ad breaks", async () => {
    for (const site of ["www.youtube.com", "music.youtube.com"]) {
        const music = site === "music.youtube.com";
        const root = music ? "ytmusic-player" : "#movie_player";
        const { context, elements, send } = player("Demo", "https://" + site);
        const media = elements[0], owner = {};
        let selection = null, control = owner, ad = false, inert = false, clicks = 0;
        class Button {
            getClientRects() { return [{}]; }
            getAttribute() { return null; }
            closest(s) { return s === root ? control : inert ? {} : null; }
            click() { clicks++; }
        }
        context.HTMLElement = Button;
        context.location.hostname = site;
        context.document.querySelector = s => s === ".ad-showing" && ad;
        context.document.querySelectorAll = s => s === "audio,video" ? elements : s === root ? [owner] : [new Button()];
        media.closest = s => s === root && selection;
        assert.equal((await send("next")).ok, false);
        selection = owner;
        if (!music) {
            control = {};
            assert.equal((await send("previous")).ok, false);
            control = owner;
        }
        ad = true;
        assert.equal((await send("next")).ok, false);
        ad = false;
        inert = true;
        assert.equal((await send("previous")).ok, false);
        inert = false;
        assert.equal(clicks, 0);
        assert.equal((await send("next")).ok, true);
        assert.equal((await send("previous")).ok, true);
        assert.equal(clicks, 2);
    }
});

test("YouTube Music handles either layout and refuses overlapping playback controls", async () => {
    const { context, elements, send } = player("Queue", "https://music.youtube.com");
    context.location.hostname = "music.youtube.com";
    const clicks = [];
    let layout = "classic";
    let ad = false;
    class Button {
        constructor(action) { this.action = action; }
        getClientRects() { return [{}]; }
        getAttribute() { return null; }
        closest() { return null; }
        click() { clicks.push(this.action); }
    }
    context.HTMLElement = Button;
    context.document.querySelector = s => s === ".ad-showing" && ad;
    elements[0].closest = s => s === "ytmusic-player" && {};
    context.document.querySelectorAll = selector => {
        if (selector === "audio,video") return elements;
        if (selector === "ytmusic-player") return [{}];
        const controls = [];
        for (const s of selector.split(/,\s*/)) {
            for (const action of ["Next", "Previous"]) {
                if (layout !== "mini" && s === "ytmusic-player-bar ." + action.toLowerCase() + "-button")
                    controls.push(new Button(action));
                if (layout !== "classic" && s === "ytmusic-miniplayer ytmusic-wiz-player-controls " +
                    ".ytmusicPlayerControls" + action + "Button > button")
                    controls.push(new Button(action));
            }
        }
        return controls;
    };
    assert.ok((await send("next")).ok);
    layout = "both";
    assert.equal((await send("next")).ok, false);
    assert.equal((await send("previous")).ok, false);
    layout = "mini";
    ad = true;
    assert.equal((await send("previous")).ok, false);
    ad = false;
    assert.ok((await send("previous")).ok);
    assert.ok((await send("next")).ok);
    assert.deepEqual(clicks, ["Next", "Previous", "Next"]);
});

test("Apple Music requires its own audio element and a single enabled playback bar", async () => {
    const { context, elements, send } = player("Album", "https://music.apple.com");
    context.location.hostname = "music.apple.com";
    const clicks = [];
    let wrongPlayer = false, bars = 1, players = 1, buttons = 1, visible = true, disabled = false;
    class Button {
        constructor(direction) { this.direction = direction; }
        getClientRects() { return [{}]; }
        checkVisibility() { return visible; }
        getAttribute(key) { return key === "aria-disabled" && disabled ? "true" : null; }
        closest() { return null; }
        click() { clicks.push(this.direction); }
    }
    context.HTMLElement = Button;
    elements[0].matches = selector => !wrongPlayer && selector === "audio#apple-music-player";
    context.document.querySelectorAll = selector => {
        if (selector === "audio,video") return elements;
        if (selector === "#apple-music-player") return Array(players).fill(elements[0]);
        const bar = '[data-testid="playback-controls-main"]';
        if (selector === bar) return Array(bars).fill({});
        for (const direction of ["previous", "next"]) {
            if (selector === bar + ' [data-testid="playback-control-item-skip"].' + direction + ' > button.skip__button')
                return Array(buttons).fill(new Button(direction));
        }
        return [];
    };
    assert.ok((await send("next")).ok);
    assert.ok((await send("previous")).ok);
    disabled = true;
    assert.equal((await send("previous")).ok, false);
    disabled = false;
    visible = false;
    assert.equal((await send("next")).ok, false);
    visible = true;
    for (const count of [0, 2]) {
        buttons = count;
        assert.equal((await send("next")).ok, false);
        buttons = 1;
        bars = count;
        assert.equal((await send("previous")).ok, false);
        bars = 1;
        players = count;
        assert.equal((await send("next")).ok, false);
        players = 1;
    }
    wrongPlayer = true;
    assert.equal((await send("next")).ok, false);
    assert.deepEqual(clicks, ["next", "previous"]);
});

test("Bandcamp controls require the active album and revalidate on every click", async () => {
    const site = "artist.bandcamp.com";
    const { elements, context, send, port, events } = player("Album", "https://" + site);
    const media = elements[0];
    media.localName = "audio";
    Object.assign(context.location, { hostname: site, pathname: "/album/test" });
    let players = 1, rows = 1, visible = true, active = true, double = false, clicks = 0;
    class Button {
        getClientRects() { return [{}]; }
        checkVisibility() { return visible; }
        getAttribute() { return null; }
        closest() { return null; }
        click() { clicks++; }
    }
    const button = new Button();
    button.parentElement = new Button();
    context.HTMLElement = Button;
    context.document.querySelector = s => s === ".inline_player .playbutton.playing" && active;
    context.document.querySelectorAll = s => {
        if (s === "audio,video") return elements;
        if (s === ".inline_player") return Array(players);
        if (s === "#track_table tr.current_track") return Array(rows);
        if (s.includes(".nextbutton")) return double ? [button, button] : [button];
        return [];
    };
    assert.equal((await send("status")).controls, 11);
    assert.equal((await send("next")).ok, true);
    button.parentElement.disabled = true;
    events.playing({ target: media, isTrusted: true });
    assert.equal(port.sent.at(-1).controls, 3);
    assert.equal((await send("next")).ok, false);
    button.parentElement.disabled = false;
    for (const change of [
        () => { players = 2; }, () => { rows = 0; }, () => { active = false; },
        () => { visible = false; }, () => { double = true; }, () => { media.paused = true; },
        () => { context.location.pathname = "/track/test"; }, () => { elements.push({ currentSrc: "other" }); }
    ]) {
        players = rows = 1;
        active = visible = true;
        double = media.paused = false;
        context.location.pathname = "/album/test";
        change();
        assert.equal((await send("next")).ok, false);
    }
    assert.equal(clicks, 1);
});

test("other music sites never receive generic track clicks, even with a direct player", async () => {
    for (const site of ["open.spotify.com", "soundcloud.com", "music.apple.com.example.org"]) {
        const { context, send } = player("Sample", "https://" + site);
        context.location.hostname = site;
        assert.equal((await send("status")).ok, true);
        assert.equal((await send("next")).ok, false);
        assert.equal((await send("previous")).ok, false);
    }
});

test("a single player preserves paused seeking, but not a replacement's resume", async () => {
    for (const change of ["replace", "src", "stream", "none"]) {
        const { elements, send } = player();
        const first = elements[0];
        assert.ok((await send("pause")).ok);
        assert.ok((await send("seek", 2)).ok);
        assert.equal(first.currentTime, 6);
        if (change === "replace") {
            first.isConnected = false;
            elements[0] = new first.constructor();
            elements[0].paused = true;
        }
        if (change === "src") first.currentSrc = "other";
        if (change === "stream") first.srcObject = {};
        assert.equal((await send("play")).ok, change === "none");
        assert.equal(elements[0].paused, change !== "none");
        elements[0].paused = false;
        assert.ok((await send("pause")).ok);
    }
});

test("a large inline source keeps single-player controls only until unloaded", async () => {
    const { elements: [media], send, events } = player();
    media.currentSrc = "data:audio/wav;base64," + "A".repeat(5000);
    media.readyState = 4;
    assert.ok((await send("pause")).ok);
    assert.ok((await send("seek", 2)).ok);
    assert.ok((await send("play")).ok);
    assert.ok((await send("pause")).ok);
    events.emptied({ target: media, isTrusted: true });
    assert.equal((await send("play")).ok, false);
    assert.equal(media.paused, true);
});

test("ambiguous elements and autoplay rejection fail closed", async () => {
    const { send, elements } = player();
    assert.equal((await send("pause")).state.playing, false);
    elements[0].play = async () => { throw new Error(); };
    assert.equal((await send("play")).ok, false);
    elements.push(elements[0]);
    assert.equal((await send("toggle")).ok, false);
    const unavailable = await send("status");
    assert.equal(unavailable.state.volume, -1);
    assert.equal(unavailable.ok, false);
});

function multiPlayer() {
    const fixture = player();
    const first = fixture.elements[0];
    const second = new first.constructor();
    second.paused = true;
    second.currentSrc = "idle";
    fixture.elements.push(second);
    return { ...fixture, first, second };
}

test("a pause can resume the same player among idle elements without relying on DOM order", async () => {
    for (const action of ["toggle", "play"]) {
        const { send, first, second, elements } = multiPlayer();
        first.duration = Infinity;
        assert.ok((await send("pause")).ok);
        assert.ok(first.paused);
        elements.reverse();
        const paused = await send("status");
        assert.ok(paused.ok);
        assert.equal(paused.state.playing, false);
        assert.equal(paused.state.canSeek, false);
        assert.ok((await send(action)).ok);
        assert.equal(first.paused, false);
        assert.equal(second.paused, true);
    }
});

test("a remembered pause permits playback only and is lost when another player takes over", async () => {
    const { send, first, second } = multiPlayer();
    assert.ok((await send("pause")).ok);
    for (const action of ["volume", "seek", "next", "previous"])
        assert.equal((await send(action, .5)).ok, false);
    assert.equal(first.volume, 1);
    assert.equal(first.currentTime, 4);
    second.paused = false;
    assert.ok((await send("status")).state.playing);
    second.paused = true;
    assert.equal((await send("play")).ok, false);
    assert.ok(first.paused && second.paused);
});

test("multiple players with no explicit pause target stay unavailable", async () => {
    for (const playing of [true, false]) {
        const { send, first, second } = multiPlayer();
        first.paused = second.paused = !playing;
        for (const op of ["status", "toggle", "play", "pause"]) assert.equal((await send(op)).ok, false);
        assert.equal(first.paused, !playing);
        assert.equal(second.paused, !playing);
    }
});

test("a paused multi-player tab never hands resume to a different player or source", async () => {
    for (const change of ["replace", "remove", "source", "stream", "empty", "ended", "error"]) {
        const { send, first, second, elements, events } = multiPlayer();
        assert.ok((await send("toggle")).ok);
        if (change === "replace") {
            elements[0] = new first.constructor();
            elements[0].paused = true;
        } else if (change === "remove") elements.shift();
        else if (change === "source") first.currentSrc = "replacement";
        else if (change === "stream") first.srcObject = {};
        else if (change === "empty") events.emptied({ isTrusted: true, target: first });
        else if (change === "ended") first.ended = true;
        else first.error = {};
        assert.equal((await send("play")).ok, false, change);
        assert.ok(first.paused && second.paused && elements.every(e => e.paused), change);
    }
});

test("a muted background loop is never commanded instead of a paused player", async () => {
    const { elements, send } = player();
    elements[0].paused = true;
    const loop = Object.assign(new elements[0].constructor(), { muted: true, loop: true, localName: "video" });
    elements.push(loop);
    assert.equal((await send("toggle")).ok, false);
    assert.equal(loop.paused, false);
    assert.equal(elements[0].paused, true);
});

test("slow play stays unconfirmed and cannot be toggled twice while buffering", async () => {
    let timeout, finish;
    const { elements: [media], send, port } = player(undefined, undefined, context => {
        context.setTimeout = (callback, ms) => { if (ms === 1200) timeout = callback; };
    });
    media.paused = true;
    let plays = 0;
    media.play = () => new Promise(resolve => { plays++; finish = resolve; });
    await send("play");
    timeout();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(port.sent.at(-1).ok, null);
    assert.equal((await send("toggle")).ok, null);
    assert.equal(plays, 1);
    media.paused = false;
    finish();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal((await send("toggle")).ok, true);
    assert.equal(media.paused, true);
});

test("play confirms a site restart after AbortError without a duplicate command", async () => {
    const { elements, send } = player();
    const media = elements[0];
    media.paused = true;
    let plays = 0;
    media.play = async () => {
        plays++;
        queueMicrotask(() => {
            media.paused = false;
            media.dispatchEvent(new Event("playing"));
        });
        throw new DOMException("Interrupted", "AbortError");
    };
    assert.equal((await send("play")).ok, true);
    assert.equal(plays, 1);
});

test("Play never confirms a replacement source or an unobserved site restart", async () => {
    for (const change of ["source", "stream", "player", "abort"]) {
        const { elements, send, context } = player();
        const media = elements[0];
        media.paused = true;
        context.setTimeout = (callback, ms) => { if (ms === 600) queueMicrotask(callback); };
        let plays = 0;
        media.play = async () => {
            plays++;
            if (change === "abort") throw new DOMException("Interrupted", "AbortError");
            media.paused = false;
            if (change === "source") media.currentSrc = "replacement";
            if (change === "stream") media.srcObject = {};
            if (change === "player") elements[0] = new media.constructor();
        };
        assert.equal((await send("play")).ok, null, change);
        assert.equal(plays, 1);
    }
});

test("steady playback skips redundant reports but commands return the live position", async () => {
    const { elements, send, port, events } = player();
    elements[0].currentTime = 6;
    events.playing({ target: elements[0], isTrusted: true });
    assert.equal(port.sent.length, 1);
    assert.equal((await send("status")).state.position, 6);
    assert.equal(port.sent.length, 2);
});

test("volume remains read-only, including on disconnect", async () => {
    const { send, elements: [media], port } = player();
    media.volume = .79;
    media.muted = true;
    for (const action of ["volume", "restoreVolume"]) {
        const result = await send(action, action === "volume" ? .25 : 0);
        assert.equal(result.ok, false);
        assert.equal(result.state.volume, .79);
    }
    port.onDisconnect.fire();
    assert.equal(media.volume, .79);
    assert.equal(media.muted, true);
});
