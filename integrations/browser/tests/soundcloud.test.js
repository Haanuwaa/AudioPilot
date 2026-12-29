"use strict";
const { test } = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const { channel, pause, source } = require("./fixtures");

// The browser serializes just the injected function. Exercise its local helpers
// with a controlled clock without exporting anything into the page.
const script = source("soundcloud.js");
const helpers = script.slice(script.indexOf("    function soundCloudAdapter"), script.lastIndexOf("}"));
const { soundCloudAdapter, monitorSoundCloud } = vm.runInNewContext(
    helpers + "\n({ soundCloudAdapter, monitorSoundCloud })",
    { URL, AbortController, setTimeout, clearTimeout });

function fixture() {
    let time = 0;
    const state = { track: "/artist/first", seconds: 9, playing: true, clicks: [], conflict: false };
    const make = action => ({
        classList: { contains: name => name === "playing" && state.playing },
        getAttribute: () => null, getClientRects: () => [1], checkVisibility: () => true, closest: () => null,
        click() { state.clicks.push(action); state.change?.(action); }
    });
    const play = make("toggle"), next = make("next"), prev = make("previous");
    const bar = {
        querySelectorAll(s) {
            if (s === ".playbackTimeline__timePassed") return [{ textContent: "Elapsed 0:" + String(state.seconds).padStart(2, "0") }];
            if (s === ".playbackSoundBadge__titleLink") return [{ getAttribute: () => state.track }];
            if (s === "button.playControls__play") return [play];
            if (s === "button.playControls__next") return state.duplicate ? [next, next] : [next];
            if (s === "button.playControls__prev") return [prev];
            return [];
        }
    };
    const page = { location: { origin: "https://soundcloud.com" }, visibilityState: "visible",
        querySelector: () => state.conflict,
        querySelectorAll: s => s === ".playControls__elements" ? [bar] : state.dialogs ?? [] };
    const adapter = soundCloudAdapter(page, () => time);
    const wait = async ms => { time += ms; };
    const send = (action, audible = true) => adapter.command(action, audible, wait, time + 1000);
    const ready = () => { adapter.sample(true); time += 1000; state.seconds++; return adapter.sample(true); };
    return { state, next, prev, page, adapter, wait, send, ready };
}

test("the serialized function binds only the exact SoundCloud top frame and stops on pagehide", () => {
    const f = fixture();
    const port = channel();
    const events = {};
    const window = f.page.defaultView = f.page;
    window.addEventListener = (name, fn) => { events[name] = fn; };
    const monitor = vm.runInNewContext(script + "\nmonitorSoundCloudDocument", {
        URL, AbortController, setTimeout, clearTimeout, window, document: f.page, location: f.page.location,
        browser: { runtime: { connect({ name }) {
            assert.equal(name, "shared");
            return port;
        } } }
    });
    const origin = f.page.location.origin;
    assert.equal(monitor(origin, "frame"), false);
    window.top = window;
    assert.equal(monitor("https://soundcloud.com.example.org", "lookalike"), false);
    assert.equal(monitor(origin, "shared"), true);
    assert.equal(port.sent[0].controls, 0);
    const signal = { type: "activity", audible: true, muted: false };
    port.onMessage.fire(signal);
    f.state.seconds++;
    port.onMessage.fire(signal);
    assert.equal(port.sent.at(-1).controls, 13);
    events.pagehide();
    assert.ok(port.closed);
    port.onMessage.fire(signal);
});

test("a clock by itself or a stale observation cannot authorize a command", async () => {
    const f = fixture();
    assert.equal(await f.send("pause"), "refused");
    assert.ok(f.ready().pause);
    assert.equal(await f.send("next", false), "refused");
    f.ready();
    await f.wait(2600);
    assert.equal(await f.send("next"), "refused");
    assert.deepEqual(f.state.clicks, []);
});

test("wrong site, conflicts, stale document, disabled and duplicate controls fail closed", async () => {
    for (const change of [
        f => f.page.location.origin = "https://soundcloud.com.example.org",
        f => f.page.prerendering = true,
        f => f.state.conflict = true,
        f => f.state.dialogs = [{ checkVisibility: () => false }, { checkVisibility: () => true }],
        f => f.state.dialogs = [{}],
        f => f.state.duplicate = true,
        f => f.next.disabled = true,
        f => f.next.checkVisibility = () => false,
        f => f.state.track = "/other/track",
        f => f.adapter.stop()
    ]) {
        const f = fixture();
        f.ready();
        change(f);
        assert.equal(await f.send("next"), "refused");
        assert.deepEqual(f.state.clicks, []);
    }
});

test("a hidden dialog permits playback but lingering audio prevents resume", async () => {
    const f = fixture();
    f.state.dialogs = [{ checkVisibility: () => false }];
    assert.ok(f.ready().pause);
    f.state.change = () => { f.state.playing = !f.state.playing; };
    assert.equal(await f.send("pause"), "paused");
    assert.equal(await f.send("play", true), "refused");
    assert.equal(await f.send("play", false), "started");
    assert.deepEqual(f.state.clicks, ["toggle", "toggle"]);
});

test("only the same paused track can resume within the short ownership window", async () => {
    for (const change of ["none", "clock", "track", "expired", "user", "disconnect"]) {
        const f = fixture();
        f.ready();
        f.state.change = () => { f.state.playing = !f.state.playing; };
        if (change === "user") f.state.playing = false;
        else assert.equal(await f.send("pause"), "paused");
        if (change === "clock") f.state.seconds++;
        if (change === "track") f.state.track = "/artist/second";
        if (change === "expired") await f.wait(31000);
        if (change === "disconnect") f.adapter.stop();
        assert.equal(await f.send("play", false), change === "none" ? "started" : "refused");
        assert.equal(f.state.playing, change === "none");
    }
});

test("same-title track changes, previous restarts and unconfirmed clicks remain distinct", async () => {
    for (const result of ["changed", "restarted", "unconfirmed"]) {
        const f = fixture();
        f.ready();
        f.state.change = () => {
            if (result === "changed") f.state.track = "/label/first";
            if (result === "restarted") f.state.seconds = 0;
            if (result === "unconfirmed") f.state.track += "?context=other";
        };
        const pending = f.send("previous");
        assert.equal(await f.send("previous"), "refused");
        assert.equal(await pending, result);
        assert.deepEqual(f.state.clicks, ["previous"]);
    }
});

test("an expired request or unsupported action never dispatches a click", async () => {
    const f = fixture();
    f.ready();
    for (const expiry of [1000, NaN, Infinity]) {
        assert.equal(await f.adapter.command("next", true, f.wait, expiry), "refused");
    }
    assert.equal(await f.send("seek"), "refused");
    assert.deepEqual(f.state.clicks, []);
});

test("a disconnect during confirmation cannot establish resume ownership", async () => {
    const f = fixture();
    f.ready();
    f.state.change = () => { f.state.playing = false; };
    const pending = f.send("pause");
    f.adapter.stop();
    assert.equal(await pending, "unconfirmed");
    assert.equal(await f.send("play", false), "refused");
    assert.deepEqual(f.state.clicks, ["toggle"]);
});

function connect(f) {
    const events = {};
    f.page.defaultView = f.page;
    f.page.addEventListener = (n, fn) => { events[n] = fn; };
    const port = channel();
    monitorSoundCloud(f.page, port, f.adapter);
    const signal = { audible: true, muted: false };
    const send = async (action, extra) => {
        port.onMessage.fire({ request: "test", expiresAt: Date.now() + 1200, action, ...signal, ...extra });
        await pause();
        return port.sent.at(-1);
    };
    return { events, port, send };
}

test("background player reports only usable capabilities and keeps track identity local", async t => {
    const f = fixture();
    const { port, send } = connect(f);
    t.after(() => port.onDisconnect.fire());
    f.page.visibilityState = "hidden";
    f.ready();
    assert.equal((await send("status")).controls, 13);
    f.next.disabled = true;
    assert.equal((await send("status")).controls, 5);
    assert.equal((await send("next")).ok, false);
    f.prev.disabled = true;
    assert.equal((await send("status")).controls, 1);
    assert.equal((await send("previous")).ok, false);
    assert.equal((await send("seek")).ok, false);
    assert.equal((await send("status", { conflict: true })).controls, 0);
    assert.equal((await send("pause")).ok, false);
    assert.equal(JSON.stringify(port.sent).includes("/artist/first"), false);
    assert.deepEqual(f.state.clicks, []);
});

test("unrelated typing neither scans the page nor disables active shortcuts", async t => {
    for (const audible of [false, true]) {
        const f = fixture();
        const { events, port } = connect(f);
        t.after(() => port.onDisconnect.fire());
        const activity = { type: "activity", audible, muted: false };
        port.onMessage.fire(activity);
        f.state.seconds++;
        port.onMessage.fire(activity);
        let scans = 0;
        f.page.querySelector = () => { scans++; return false; };
        for (let i = 0; i < 100; i++) events.keydown({ isTrusted: true });
        assert.equal(scans, 0);
        assert.equal(port.sent.at(-1).controls, audible ? 13 : 0);
        assert.ok(port.sent.every(m => m.state.title === "SoundCloud"));
    }
});

test("manual input during a dispatched click leaves the outcome unknown without retrying", async t => {
    const f = fixture();
    const { events, port, send } = connect(f);
    t.after(() => port.onDisconnect.fire());
    f.ready();
    f.state.change = () => events.pointerdown({ isTrusted: true });
    assert.equal((await send("next")).ok, null);
    assert.deepEqual(f.state.clicks, ["next"]);
});

test("a failed confirmation read cannot turn a dispatched click into a refusal", async t => {
    const f = fixture();
    const { port, send } = connect(f);
    t.after(() => port.onDisconnect.fire());
    f.ready();
    const read = f.page.querySelector;
    f.state.change = () => {
        f.page.querySelector = () => {
            f.page.querySelector = read;
            throw new Error("document changed");
        };
    };
    assert.equal((await send("next")).ok, null);
    assert.deepEqual(f.state.clicks, ["next"]);
});

test("fresh audio after silence invalidates a remembered pause", async () => {
    const f = fixture();
    f.ready();
    f.state.change = () => { f.state.playing = false; };
    assert.equal(await f.send("pause"), "paused");
    assert.ok(f.adapter.sample(false).play);
    f.adapter.sample(true);
    assert.equal(await f.send("play", false), "refused");
});

test("a manual change, muted tab or competing player cancels pause ownership", async t => {
    for (const mode of ["pointerdown", "keydown", "muted", "conflict", "absent", "reset"]) {
        const f = fixture();
        const { events, port, send } = connect(f);
        t.after(() => port.onDisconnect.fire());
        f.ready();
        f.state.change = () => { f.state.playing = false; };
        assert.equal((await send("toggle")).ok, true);
        assert.equal((await send("status", { audible: false })).controls, 1);
        if (events[mode]) events[mode]({ isTrusted: true });
        else port.onMessage.fire({ type: "activity", audible: false, muted: mode === "muted",
            conflict: mode === "conflict", reset: mode === "reset", ...mode === "absent" ? { audible: undefined } : {} });
        assert.equal((await send("play", { audible: false })).ok, false);
        assert.deepEqual(f.state.clicks, ["toggle"]);
    }
});

test("an ad starting before dispatch or during confirmation never triggers a retry", async () => {
    for (const before of [true, false]) {
        const f = fixture();
        f.ready();
        let ad = before;
        f.page.querySelector = selector => ad && selector.includes(".playControls__ad");
        f.state.change = () => { ad = true; f.state.track = "/artist/other"; };
        assert.equal(await f.send("next"), before ? "refused" : "unconfirmed");
        assert.equal(await f.send("next"), "refused");
        assert.equal(f.state.clicks.length, before ? 0 : 1);
    }
});
