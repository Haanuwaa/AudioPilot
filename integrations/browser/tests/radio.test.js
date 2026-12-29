"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { player } = require("./player");

function worldwidePlayer(options = {}) {
    const button = {
        clicks: 0, visible: true, state: "paused", loading: "false",
        checkVisibility() { return this.visible; },
        getClientRects: () => [{}], closest: () => null,
        getAttribute(name) {
            return name === "data-loading" ? this.loading : name === "data-state" ? this.state : null;
        },
        click() {
            this.clicks++;
            this.state = this.state === "playing" ? "paused" : "playing";
        },
        ...options
    };
    const site = { buttons: [button], archive: false, observer: null };
    const fixture = player("Worldwide FM", "https://www.worldwidefm.net", context => {
        context.document.querySelectorAll = selector =>
            selector === 'button[data-testid="live-player-toggle"]' ? site.buttons : [];
        context.document.querySelector = () => site.archive;
        context.MutationObserver = class {
            constructor(callback) { this.callback = callback; }
            observe() { site.observer = this.callback; }
            disconnect() { site.observer = null; }
        };
    });
    return { ...fixture, site, button };
}

test("Worldwide FM only resumes a live stream paused by AudioPilot", async () => {
    const { send, button, port, site } = worldwidePlayer();
    for (const action of ["status", "play", "toggle"]) assert.equal((await send(action)).ok, false);
    button.state = "playing";
    site.observer();
    assert.equal(port.sent.at(-1).state.playing, true);
    assert.equal((await send("play")).ok, true);
    assert.equal(button.clicks, 0);
    const result = await send("pause");
    assert.ok(result.ok);
    assert.equal(result.state.playing, false);
    assert.equal(result.state.volume, -1);
    assert.equal(result.state.canSeek, false);
    for (const action of ["volume", "seek", "next", "previous"]) assert.equal((await send(action, 1)).ok, false);
    assert.ok((await send("pause")).ok);
    assert.equal(button.clicks, 1);
    assert.ok((await send("toggle")).ok);
    assert.equal(button.state, "playing");
    assert.equal(button.clicks, 2);
    button.state = "paused";
    site.observer();
    assert.equal((await send("play")).ok, false);
    port.onDisconnect.fire();
    assert.equal(site.observer, null);
});

test("Worldwide FM never retries a click or remembers an unconfirmed pause", async () => {
    for (const outcome of ["refused", "replacement", "archive"]) {
        const { send, button, site, context } = worldwidePlayer();
        let time = 0;
        context.performance = { now: () => (time += 1500) };
        button.state = "playing";
        button.click = () => {
            button.clicks++;
            if (outcome === "replacement") site.buttons = [{ ...button, state: "paused" }];
            if (outcome === "archive") {
                button.state = "paused";
                site.archive = true;
            }
        };
        assert.equal((await send("pause")).ok, null, outcome);
        // A later manual pause must not turn a failed command into permission to resume.
        site.archive = false;
        site.buttons = [button];
        button.state = "paused";
        assert.equal((await send("play")).ok, false, outcome);
        assert.equal(button.clicks, 1);
    }
});

test("Worldwide FM discovers a late control on sound without granting a new resume", async () => {
    const { site, button, port, send } = worldwidePlayer();
    const replacement = { ...button, state: "playing" };
    site.buttons = [replacement];
    port.onMessage.fire({ type: "radio-audible" });
    assert.equal(port.sent.at(-1).state.playing, true);
    assert.ok((await send("pause")).ok);
    assert.equal(replacement.clicks, 1);
    port.onMessage.fire({ type: "radio-audible" });
    assert.equal(port.sent.at(-1).available, false);
    assert.equal((await send("play")).ok, false);
    assert.equal(replacement.clicks, 1);
    assert.equal(button.clicks, 0);
});

test("Worldwide FM observes a disabled control becoming available", () => {
    const { site, button, port } = worldwidePlayer({ disabled: true });
    assert.equal(port.sent.at(-1).available, false);
    button.disabled = false;
    button.state = "playing";
    site.observer();
    assert.equal(port.sent.at(-1).state.playing, true);
});

test("fresh sound during a radio click can confirm playing but cannot grant resume", async () => {
    for (const action of ["pause", "play"]) {
        const { button, context, send, port } = worldwidePlayer();
        button.state = "playing";
        if (action === "play") assert.equal((await send("pause")).ok, true);
        button.click = () => { button.clicks++; };
        let time = 0;
        context.performance = { now: () => time };
        context.setTimeout = (callback, ms) => {
            if (ms !== 50) return;
            time += ms;
            if (time === 50) {
                button.state = action === "play" ? "playing" : "paused";
                port.onMessage.fire({ type: "radio-audible" });
            }
            queueMicrotask(callback);
        };
        assert.equal((await send(action)).ok, action === "play" ? true : null);
        if (action === "pause") assert.equal((await send("play")).ok, false);
        assert.equal(button.clicks, action === "play" ? 2 : 1);
    }
});

test("Worldwide FM rejects archive, loading, replaced or ambiguous controls", async () => {
    for (const change of ["archive", "origin", "duplicate", "replacement", "busy", "hidden", "disabled", "form", "unknown"]) {
        const { send, button, site, context } = worldwidePlayer();
        button.state = "playing";
        assert.ok((await send("toggle")).ok);
        if (change === "archive") site.archive = true;
        if (change === "origin") context.location.origin = "https://www.worldwidefm.net.example";
        if (change === "duplicate") site.buttons.push({ ...button });
        if (change === "replacement") site.buttons[0] = { ...button };
        if (change === "busy") button.loading = "true";
        if (change === "hidden") button.visible = false;
        if (change === "disabled") button.disabled = true;
        if (change === "form") button.form = {};
        if (change === "unknown") button.state = "buffering";
        assert.equal((await send("play")).ok, false, change);
        assert.equal(button.clicks, 1);
        assert.ok(site.buttons.every(b => b.clicks === 1));
    }
});

function radioPlayer(channel = "1", expanded = false) {
    const nts = player("Live radio", "https://www.nts.live");
    const media = nts.elements[0];
    media.id = "nts-player-audio";
    media.querySelector = () => null;
    media.duration = Infinity;
    media.readyState = 4;
    const idle = new media.constructor();
    idle.paused = true;
    nts.elements.push(idle);
    const rows = ["1", "2"].map(number => {
        const button = {
            clicks: 0, visible: true,
            classList: { contains: () => false },
            checkVisibility() { return this.visible; },
            closest: () => null, getClientRects: () => [{}], getAttribute: () => null,
            click() {
                this.clicks++;
                row.active = true;
                media.currentSrc = "new-stream";
                media.networkState = 2;
                media.readyState = 4;
                media.paused = false;
            }
        };
        const row = {
            number, active: channel === number, button,
            classList: { contains: name => name === "live-channel--playing" ? row.active :
                name === "channel-2" && number === "2" },
            matches: selector => selector === "button.live-channel--collapsed" && !expanded,
            querySelectorAll: selector => selector === "button.live-channel-picture" ? [row.button] : [],
            querySelector: selector => selector === ".channel-icon" ? { textContent: row.number } : null
        };
        if (!expanded) Object.assign(row, button, { classList: row.classList });
        return row;
    });
    const selected = rows[Number(channel) - 1];
    media.pause = () => {
        media.paused = true;
        media.readyState = 0;
        media.currentSrc = "";
        selected.active = false;
        nts.events.emptied({ isTrusted: true, target: media });
    };
    nts.context.document.querySelectorAll = selector => selector === "audio,video" ? nts.elements :
        selector === "#nts-player-audio" ? [media] : selector === "#nts-live-header .live-channel" ? rows : [];
    return { ...nts, media, rows, button: expanded ? selected.button : selected };
}

test("NTS resumes exactly the live channel paused by AudioPilot, in both header layouts", async () => {
    for (const channel of ["1", "2"]) for (const expanded of [false, true]) {
        const { send, button, media, rows } = radioPlayer(channel, expanded);
        assert.ok((await send("pause")).ok);
        assert.ok((await send("status")).ok);
        assert.equal((await send("seek", 1)).ok, false);
        assert.equal((await send("volume", .1)).ok, false);
        assert.ok((await send("play")).ok);
        assert.equal(button.clicks, 1);
        assert.equal(media.paused, false);
        assert.equal(rows.filter(row => row.active).map(row => row.number).join(), channel);
    }
});

test("NTS on Edge can retain an empty blob after pause without a playable source", async () => {
    for (const change of ["none", "replaced", "src", "source", "loading", "other-channel", "non-blob"]) {
        const { media, send, button, rows } = radioPlayer();
        const old = change === "non-blob" ? "other" : "blob:previous";
        media.currentSrc = old;
        let nativePlays = 0;
        media.play = async () => { nativePlays++; };
        assert.ok((await send("pause")).ok);
        media.currentSrc = change === "replaced" ? "blob:replacement" : old;
        // The element empties before the site clears its active-channel flag.
        media.networkState = 0;
        button.active = true;
        await send("status");
        button.active = false;
        media.networkState = change === "loading" ? 2 : 0;
        if (change === "src") media.src = "new";
        if (change === "source") media.querySelector = () => ({});
        if (change === "other-channel") rows[1].active = true;
        assert.equal((await send("toggle")).ok, change === "none", change);
        assert.equal(button.clicks, change === "none" ? 1 : 0, change);
        assert.equal(nativePlays, 0, change);
    }
});

test("NTS confirms a buffering live source only after the original channel resumes", async () => {
    const { send, button, media, context } = radioPlayer();
    assert.ok((await send("pause")).ok);
    let time = 0;
    context.performance = { now: () => time };
    context.setTimeout = (callback, ms) => {
        if (ms !== 50) return;
        time += ms;
        // The station accepts the click on the last check before timeout.
        if (time === 1250) {
            button.active = true;
            media.paused = false;
            media.currentSrc = "new-stream";
        }
        queueMicrotask(callback);
    };
    button.click = () => { button.clicks++; };
    assert.ok((await send("play")).ok);
    assert.equal(media.readyState, 0);
    assert.equal(button.clicks, 1);
});

test("a throttled radio check returns unconfirmed before another long timer loses the pin", async () => {
    const { send, button, context } = radioPlayer();
    assert.equal((await send("pause")).ok, true);
    button.click = () => { button.clicks++; };
    let time = 0;
    context.performance = { now: () => time };
    context.setTimeout = (callback, ms) => {
        if (ms !== 50) return;
        time += 1000;
        queueMicrotask(callback);
    };
    assert.equal((await send("play")).ok, null);
    assert.equal(time, 1000);
    assert.equal(button.clicks, 1);
});

test("NTS rejects stale or ambiguous live controls and never clicks an alternative", async () => {
    for (const change of ["origin", "id", "hidden", "disabled", "form", "duplicate", "pictures", "other", "number", "button", "player"]) {
        const { send, button, media, rows, context, elements } = radioPlayer("1", true);
        assert.ok((await send("pause")).ok);
        if (change === "origin") context.location.origin = "https://www.nts.live.example";
        if (change === "id") media.id = "other";
        if (change === "hidden") button.visible = false;
        if (change === "disabled") button.disabled = true;
        if (change === "form") button.form = {};
        if (change === "duplicate") rows.push(rows[0]);
        if (change === "pictures") rows[0].querySelectorAll = () => [button, { ...button }];
        if (change === "other") rows[1].active = true;
        if (change === "number") rows[0].number = "2";
        if (change === "button") rows[0].button = { ...button };
        if (change === "player") elements.shift();
        assert.equal((await send("toggle")).ok, false, change);
        assert.equal(button.clicks, 0);
        assert.ok(rows.every(row => row.button.clicks === 0));
    }
});

test("NTS never retries an unconfirmed restart or confirms an unexpected channel", async () => {
    for (const outcome of ["refused", "different", "empty", "stale", "disconnected"]) {
        const { send, rows, button, media, context, port } = radioPlayer();
        assert.ok((await send("pause")).ok);
        // Advance the confirmation deadline without real timers.
        let time = 0;
        context.performance = { now: () => (time += 1500) };
        context.setTimeout = (callback, ms) => { if (ms === 50) queueMicrotask(callback); };
        button.click = () => {
            button.clicks++;
            if (outcome === "different") {
                rows[1].active = true;
                media.currentSrc = "unrelated";
                media.readyState = 4;
                media.paused = false;
            }
            if (outcome === "stale") {
                media.currentSrc = "blob:previous";
                media.networkState = 0;
            }
            if (outcome === "empty" || outcome === "stale") {
                media.paused = false;
                button.active = true;
            }
            if (outcome === "disconnected") port.onDisconnect.fire();
        };
        const before = port.sent.length;
        const result = await send("play");
        if (outcome === "disconnected") assert.equal(port.sent.length, before);
        else assert.equal(result.ok, null);
        if (outcome === "refused") {
            assert.equal((await send("play")).ok, false);
            assert.equal((await send("toggle")).ok, false);
        }
        assert.equal(button.clicks, 1);
        assert.equal(rows[1].clicks, 0);
    }
});
