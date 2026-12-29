"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const { source, grant, pause, Signal, channel } = require("./fixtures");
const { player } = require("./player");

const extension = new vm.Script(["media.js", "soundcloud.js", "background.js"].map(source).join("\n"));

function fixture(count, granted = true, consent) {
    let clock = 0;
    let token = 0;
    const scheduled = new Map();
    function tick(ms) {
        clock += ms;
        for (const [id, { time, fn }] of scheduled) {
            if (time <= clock) {
                scheduled.delete(id);
                fn();
            }
        }
    }
    const docs = new Map();
    const hosts = [];
    const data = Array.from({ length: count }, (_, i) => ({
        id: i + 1, status: "complete", active: i === 0, audible: true,
        url: "https://music.example.com/private?q=secret"
    }));
    const origins = granted ? [grant] : [];
    const api = {
        alarms: {
            onAlarm: new Signal(), pending: new Map(),
            create(name, options) { this.pending.set(name, options); },
            clear(name) { this.pending.delete(name); }
        },
        permissions: { getAll: async () => ({ origins }), onAdded: new Signal(), onRemoved: new Signal() },
        runtime: {
            onConnect: new Signal(), onMessage: new Signal(),
            sendMessage: async () => {},
            getURL: path => "moz-extension://test/" + path,
            connectNative() {
                const host = channel();
                hosts.push(host);
                return host;
            }
        },
        tabs: {
            onRemoved: new Signal(), onUpdated: new Signal(),
            get: async id => data[id - 1],
            query: async () => data,
            update: async (id, { muted }) => {
                data[id - 1].mutedInfo = { muted };
                return data[id - 1];
            }
        },
        scripting: {
            async executeScript({ target: { tabId }, func, args: [, name] }) {
                const tab = data[tabId - 1];
                const sender = { tab, url: tab.url, frameId: 0 };
                const doc = Object.assign(channel(), { name, sender, func });
                docs.set(tabId, doc);
                api.runtime.onConnect.fire(doc);
                doc.onMessage.fire({ state: { title: "Hello", duration: 10, position: 3, playing: true, volume: 1, canSeek: true } });
                return [{ result: true }];
            }
        }
    };
    if (consent) {
        api.permissions.getAll = async () => ({ origins, data_collection: consent });
        api.runtime.getBrowserInfo = async () => ({ name: "Floorp" });
    }
    const context = vm.createContext({
        chrome: api, URL, navigator: { userAgent: "Edg/0" }, crypto,
        setTimeout(fn, ms) { scheduled.set(++token, { fn, time: clock + ms }); return token; },
        clearTimeout(id) { scheduled.delete(id); }
    });
    extension.runInContext(context);
    return {
        data, docs, hosts, api, tick, origins, context, snapshot: vm.runInContext("snapshot", context),
        popup: (action, tabId = 1) => vm.runInContext("popup", context)({ action, tabId, origin: "https://music.example.com" })
    };
}

test("losing the pinned document clears the popup without selecting a replacement", async () => {
    const f = fixture(2);
    await pause();
    const notices = [];
    f.api.runtime.sendMessage = async message => notices.push(message);
    const doc = f.docs.get(1);
    f.hosts[0].onMessage.fire({ type: "pin", id: doc.name });
    f.docs.get(2).onDisconnect.fire();
    assert.equal(notices.length, 1);
    doc.onDisconnect.fire();
    assert.deepEqual(notices.map(m => [m.type, m.tabId]), [["selection", 1], ["selection", undefined]]);
    assert.equal(await f.popup("check"), "ready");
});

test("only permitted, normal documents are attached and no URLs reach the host", async () => {
    const f = fixture(5);
    f.data[1].incognito = true;
    f.data[2].discarded = true;
    f.data[3].url = "https://music.example.com.other.test/";
    f.data[4].status = "loading";
    await pause();
    assert.equal(f.docs.size, 1);
    const snapshot = f.snapshot();
    assert.equal(snapshot.tabs[0].site, "music.example.com");
    assert.doesNotMatch(JSON.stringify(snapshot), /private|secret|https:/);
    f.origins.pop();
    f.api.permissions.onRemoved.fire({ origins: [grant] });
    await pause();
    assert.equal(f.snapshot().tabs.length, 0);
    assert.ok(f.docs.get(1).closed);
});

test("Gecko requires native data consent separately from site grants and omits the optional browser label", async () => {
    const data = [];
    const f = fixture(1, true, data);
    await pause();
    assert.equal(f.docs.size, 0);
    assert.equal(await f.popup("pin"), "consent");
    data.push("browsingActivity", "websiteActivity", "websiteContent");
    f.api.permissions.onAdded.fire();
    await pause();
    assert.equal(f.snapshot().tabs.length, 1);
    assert.equal(f.snapshot().browser, "");
    data.push("technicalAndInteraction");
    f.api.permissions.onAdded.fire();
    await pause();
    assert.equal(f.snapshot().browser, "Floorp");
    f.api.permissions.onRemoved.fire({ data_collection: [data.pop()] });
    assert.equal(f.snapshot().browser, "");
    f.api.permissions.onRemoved.fire({ data_collection: [data.pop()] });
    assert.equal(f.snapshot().tabs.length, 0);
    await pause();
    assert.equal(f.snapshot().tabs.length, 0);
});

test("wildcard permissions never turn into automatic all-site monitoring", async () => {
    const f = fixture(3, false);
    f.origins.push("https://*/*");
    await pause();
    assert.equal(f.hosts.length, 0);
});

test("a slow Firefox label lookup keeps valid grants until a newer revocation", async () => {
    const f = fixture(1, true, ["browsingActivity", "websiteActivity", "websiteContent", "technicalAndInteraction"]);
    await pause();
    const doc = f.docs.get(1), host = f.hosts[0];
    host.onMessage.fire({ type: "pin", id: doc.name });
    let finish;
    f.api.runtime.getBrowserInfo = () => new Promise(resolve => { finish = resolve; });
    f.api.permissions.onAdded.fire();
    await pause();
    host.onMessage.fire({ type: "pin", id: "" });
    assert.equal(f.snapshot().tabs.length, 1);
    f.origins.pop();
    f.api.runtime.getBrowserInfo = async () => ({ name: "Firefox" });
    f.api.permissions.onRemoved.fire({ origins: [grant] });
    assert.ok(doc.closed);
    finish({ name: "Floorp" });
    await pause();
    assert.equal(f.snapshot().browser, "Firefox");
    assert.equal(f.snapshot().tabs.length, 0);
});

test("revoking a grant blocks immediate reattachment and broad grants cannot retain existing pages", async () => {
    const f = fixture(1);
    await pause();
    f.origins.pop();
    f.api.permissions.onRemoved.fire({ origins: [grant] });
    f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
    assert.equal(f.snapshot().tabs.length, 0);
    await pause();
    f.origins.push(grant);
    f.api.permissions.onAdded.fire();
    await pause();
    assert.equal(f.snapshot().tabs.length, 1);
    f.origins[0] = "https://*/*";
    f.api.permissions.onAdded.fire();
    await pause();
    assert.equal(f.snapshot().tabs.length, 0);
});

test("revoking a site while pin is reading the tab cannot recreate temporary access", async () => {
    const f = fixture(1);
    await pause();
    const prior = f.docs.get(1);
    let finish;
    f.api.tabs.get = () => new Promise(resolve => { finish = resolve; });
    const pin = f.popup("pin");
    f.origins.pop();
    f.api.permissions.onRemoved.fire({ origins: [grant] });
    finish(f.data[0]); // activeTab may still reveal the URL.
    await pause();
    assert.ok(prior.closed);
    assert.equal(f.docs.get(1), prior);
    assert.equal(f.snapshot().tabs.length, 0);
    assert.equal(await pin, "unavailable");
});

test("a delayed pin cannot switch to the replacement document after a same-site reload", async () => {
    const f = fixture(1);
    await pause();
    const old = f.docs.get(1);
    let finish;
    f.api.tabs.get = () => new Promise(resolve => { finish = resolve; });
    const pin = f.popup("pin");
    old.onDisconnect.fire();
    f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
    finish(f.data[0]);
    await pause();
    assert.notEqual(f.docs.get(1), old);
    assert.equal(f.snapshot().tabs.length, 1);
    assert.ok(!f.hosts[0].sent.some(message => message.pin));
    assert.equal(await pin, "unavailable");
});

test("a pending manual pin only survives unrelated changes before attachment", async () => {
    for (const change of ["unrelated", "loading", "revoke", "closed"]) {
        const f = fixture(1, false);
        await pause();
        let finish;
        f.api.tabs.get = () => new Promise(resolve => { finish = resolve; });
        const pin = f.popup("pin");
        if (change === "loading") f.api.tabs.onUpdated.fire(1, { status: "loading" }, f.data[0]);
        if (change === "closed") f.api.tabs.onRemoved.fire(1);
        if (change === "revoke") f.api.permissions.onRemoved.fire({ origins: [grant] });
        if (change === "unrelated") {
            f.api.permissions.onRemoved.fire({ origins: ["http://music.example.com/*"] });
            f.api.tabs.onUpdated.fire(2, { status: "loading" }, {});
        }
        finish(f.data[0]);
        await pause();
        if (change === "unrelated") {
            f.hosts[0].onMessage.fire({ type: "pin", id: f.docs.get(1).name });
            assert.equal(await pin, "pinned");
        } else {
            assert.equal(f.docs.size, 0, change);
            assert.equal(await pin, "unavailable");
        }
    }
});

test("a blocked injection frees a slot for the next approved tab without retrying the blocked one", async () => {
    const f = fixture(33);
    const execute = f.api.scripting.executeScript;
    let failures = 0;
    f.api.scripting.executeScript = async options => {
        if (options.target.tabId !== 1) return execute(options);
        failures++;
        throw new Error("injection blocked");
    };
    await pause();
    f.tick(550);
    await pause();
    assert.equal(failures, 1);
    assert.ok(f.docs.has(33));
    assert.equal(f.docs.size, 32);
});

test("revoking a site while a slot is pending cancels the waiting scan", async () => {
    const f = fixture(33);
    const execute = f.api.scripting.executeScript;
    f.api.scripting.executeScript = async options =>
        options.target.tabId === 1 ? [{ result: true }] : execute(options);
    await pause();
    assert.equal(f.docs.size, 31);
    f.origins.pop();
    f.api.permissions.onRemoved.fire({ origins: [grant] });
    await pause();
    f.tick(3500);
    await pause();
    assert.ok(!f.docs.has(33));
    assert.equal(f.snapshot().tabs.length, 0);
    assert.ok([...f.docs.values()].every(doc => doc.closed));
});

test("closing a shared tab admits a waiting document at the cap", async () => {
    const f = fixture(33);
    await pause();
    assert.equal(f.docs.size, 32);
    f.data[32].active = true;
    assert.equal(await f.popup("check", 33), "limit");
    assert.equal(await f.popup("pin", 33), "limit");
    assert.equal(await f.popup("check", 1), "ready");
    f.data[0].discarded = true;
    f.api.tabs.onRemoved.fire(1);
    f.tick(525);
    await pause();
    assert.ok(f.docs.has(33));
    assert.equal(await f.popup("check", 33), "ready");
    assert.equal(f.snapshot().tabs.length, 32);
});

test("player controls require an opt-in on each native connection and never replay a pin", async () => {
    const f = fixture(1);
    await pause();
    const doc = f.docs.get(1), old = f.hosts[0];
    doc.onMessage.fire({ state: player().port.sent[0].state, available: true, controls: 3 });
    const hello = { type: "capabilities", version: 1 };
    old.onMessage.fire({ ...hello, version: 2 });
    assert.ok(!("controls" in f.snapshot().tabs[0]));
    old.onMessage.fire(hello);
    f.tick(100);
    assert.equal(old.sent.at(-1).tabs[0].controls, 3);
    assert.ok(!("pin" in old.sent.at(-1)));
    old.onDisconnect.fire();
    f.tick(5000);
    old.onMessage.fire(hello);
    assert.ok(!("controls" in f.snapshot().tabs[0]));
    f.hosts[1].onMessage.fire(hello);
    assert.equal(f.snapshot().tabs[0].controls, 3);
    doc.onMessage.fire({ state: player().port.sent[0].state, available: true });
    assert.ok(!("controls" in f.snapshot().tabs[0]));
});

async function soundCloudTabs(count, audible = true) {
    const f = fixture(count);
    f.origins[0] = "https://soundcloud.com/*";
    for (const tab of f.data) {
        tab.url = "https://soundcloud.com/artist/private";
        tab.audible = audible;
        tab.mutedInfo = { muted: false };
    }
    await pause();
    return f;
}

test("a newly audible Worldwide FM page gets a single local recheck without a command", async () => {
    const f = fixture(2);
    f.origins.push("https://www.worldwidefm.net/*");
    const radio = f.data[0];
    radio.url = "https://www.worldwidefm.net/show";
    for (const tab of f.data) tab.audible = false;
    await pause();
    const doc = f.docs.get(1);
    for (const tab of f.data) {
        tab.audible = true;
        f.api.tabs.onUpdated.fire(tab.id, { audible: true }, tab);
        f.api.tabs.onUpdated.fire(tab.id, { audible: true }, tab);
    }
    assert.deepEqual(doc.sent, [{ type: "radio-audible" }]);
    assert.deepEqual(f.docs.get(2).sent, []);
    radio.audible = false;
    f.api.tabs.onUpdated.fire(1, { audible: false }, radio);
    radio.incognito = radio.audible = true;
    f.api.tabs.onUpdated.fire(1, { audible: true }, radio);
    assert.equal(doc.sent.length, 1);
    assert.ok(doc.closed);
});

test("SoundCloud skip flags require an explicit indirect-track handshake on each connection", async () => {
    const f = await soundCloudTabs(1);
    const doc = f.docs.get(1);
    assert.equal(doc.func.name, "monitorSoundCloudDocument");
    doc.onMessage.fire({ state: { title: "SoundCloud", playing: true, volume: -1 }, controls: 13, available: true });
    const hello = { type: "capabilities", version: 1 };
    f.hosts[0].onMessage.fire({ ...hello, indirectTracks: true });
    assert.equal(f.snapshot().tabs[0].controls, 13);
    f.hosts[0].onDisconnect.fire();
    assert.equal(doc.sent.at(-1).reset, true);
    f.tick(5000);
    assert.ok(!("controls" in f.snapshot().tabs[0]));
    f.hosts[1].onMessage.fire(hello);
    assert.equal(f.snapshot().tabs[0].controls, 1);
    assert.ok(!JSON.stringify(f.snapshot()).includes("/artist/"));
});

test("a silent SoundCloud tab only receives changed activity and explicit resets", async () => {
    const f = await soundCloudTabs(32, false);
    const counts = () => [...f.docs.values()].reduce((count, d) => count + d.sent.length, 0);
    assert.equal(counts(), 32);
    const tab = f.data[0];
    tab.mutedInfo.muted = true;
    f.api.tabs.onUpdated.fire(1, { mutedInfo: tab.mutedInfo }, tab);
    assert.equal(counts(), 33);
    f.hosts[0].onDisconnect.fire();
    assert.equal(counts(), 65);
});

test("only a negotiated desktop receives explicit unconfirmed player results", async () => {
    for (const soundCloud of [false, true]) {
        for (const unconfirmed of [true, false]) {
            const f = soundCloud ? await soundCloudTabs(1) : fixture(1);
            await pause();
            const host = f.hosts[0], doc = f.docs.get(1);
            host.onMessage.fire({ type: "capabilities", version: 1, unconfirmed });
            host.onMessage.fire({ type: "command", id: doc.name, request: "one", action: soundCloud ? "next" : "play",
                expiresAt: Date.now() + 1000 });
            await pause();
            doc.onMessage.fire({ request: "one", state: { title: "SoundCloud" }, ok: null });
            f.tick(2000);
            assert.deepEqual(host.sent.filter(m => m.request), unconfirmed ? [{ type: "unconfirmed", request: "one" }] : []);
            assert.equal(doc.sent.filter(m => m.action).length, 1);
            assert.ok(!doc.closed);
        }
    }
});

test("audible shared SoundCloud peers block each other until one leaves", async () => {
    const f = await soundCloudTabs(2);
    for (const doc of f.docs.values()) assert.equal(doc.sent.at(-1).conflict, true);
    f.api.tabs.onRemoved.fire(2);
    const doc = f.docs.get(1);
    assert.equal(doc.sent.at(-1).conflict, false);
    f.data[0].mutedInfo.muted = true;
    f.hosts[0].onMessage.fire({ type: "command", request: "test", action: "play",
        id: doc.name, expiresAt: Date.now() + 1000 });
    await pause();
    assert.equal(doc.sent.at(-1).muted, true);
    assert.equal(doc.sent.at(-1).request, "test");
});

test("SoundCloud action cannot outlive permission loss or document replacement", async () => {
    for (const mode of ["revoked", "loading", "discarded", "origin"]) {
        const f = await soundCloudTabs(1);
        const doc = f.docs.get(1);
        f.hosts[0].onMessage.fire({ type: "command", request: "stale", action: "next",
            id: doc.name, expiresAt: Date.now() + 1000 });
        if (mode === "revoked") f.api.permissions.onRemoved.fire({ origins: f.origins.splice(0) });
        if (mode === "loading") f.data[0].status = "loading";
        if (mode === "discarded") f.data[0].discarded = true;
        if (mode === "origin") f.data[0].url = "https://soundcloud.com.example.org/";
        await pause();
        assert.ok(!doc.sent.some(m => m.action));
    }
});

test("a late SoundCloud tab read cannot dispatch over a newer command", async () => {
    const f = await soundCloudTabs(1);
    const doc = f.docs.get(1);
    const command = { type: "command", id: doc.name, expiresAt: Date.now() + 5000 };
    const get = f.api.tabs.get;
    let resolve;
    f.api.tabs.get = () => new Promise(done => { resolve = done; });
    f.hosts[0].onMessage.fire({ ...command, action: "status", request: "expired" });
    f.tick(1800);
    f.api.tabs.get = get;
    f.hosts[0].onMessage.fire({ ...command, action: "pause", request: "fresh" });
    resolve(f.data[0]);
    await pause();
    assert.deepEqual(doc.sent.filter(m => m.action).map(m => m.request), ["fresh"]);
    doc.onMessage.fire({ request: "fresh", state: { title: "SoundCloud" }, ok: true });
    assert.equal(f.hosts[0].sent.at(-1).ok, true);
});

test("offline backoff uses a wakeable alarm and stops when the last tab disappears", async () => {
    const f = fixture(1);
    await pause();
    for (const delay of [5000, 10000, 20000]) {
        f.hosts.at(-1).onDisconnect.fire();
        f.tick(delay);
    }
    f.hosts.at(-1).onDisconnect.fire();
    assert.equal(f.hosts.length, 4);
    const alarm = f.api.alarms;
    assert.equal(alarm.pending.size, 1);
    const [name] = alarm.pending.keys();
    alarm.onAlarm.fire({ name });
    assert.equal(f.hosts.length, 5);
    f.hosts.at(-1).onDisconnect.fire();
    f.api.tabs.onRemoved.fire(1);
    assert.equal(alarm.pending.size, 0);
    alarm.onAlarm.fire({ name });
    assert.equal(f.hosts.length, 5);
});

test("a slow host launch only resets retry backoff after a stable desktop handshake", async () => {
    const f = fixture(1);
    f.data[0].audible = false;
    await pause();
    const hello = { type: "capabilities", version: 1 };
    const first = f.hosts[0];
    first.onDisconnect.fire();
    f.tick(5000);
    assert.equal(f.hosts.length, 2);
    // The process can exist for seconds before it discovers that the desktop is offline.
    first.onMessage.fire(hello);
    f.hosts[1].onMessage.fire(null);
    f.hosts[1].onMessage.fire({ ...hello, version: 2 });
    f.tick(3000);
    f.hosts[1].onDisconnect.fire();
    f.tick(5000);
    assert.equal(f.hosts.length, 2);
    f.tick(5000);
    assert.equal(f.hosts.length, 3);
    // A short-lived connection can also fail just after negotiation.
    f.hosts[2].onMessage.fire(hello);
    f.hosts[2].onDisconnect.fire();
    f.tick(10000);
    assert.equal(f.hosts.length, 3);
    f.tick(10000);
    assert.equal(f.hosts.length, 4);
    f.hosts[3].onMessage.fire(hello);
    f.tick(1000);
    f.hosts[3].onDisconnect.fire();
    f.tick(5000);
    assert.equal(f.hosts.length, 5);
});

test("startup reconciles missed completion once without reattaching live documents", async () => {
    const f = fixture(2);
    f.data[0].status = "loading";
    await pause();
    const other = f.docs.get(2);
    assert.equal(f.docs.size, 1);
    f.data[0].status = "complete";
    f.tick(1500);
    await pause();
    assert.equal(f.docs.size, 2);
    assert.equal(f.docs.get(2), other);
    assert.equal(f.hosts.length, 1);
});

test("an opaque tab can still be muted without sending new data to the desktop", async () => {
    const f = fixture(1, false);
    const reply = f.popup("pin");
    await pause();
    const host = f.hosts[0], doc = f.docs.get(1);
    const state = { title: "", duration: 0, position: 0, playing: false, volume: -1, canSeek: false };
    doc.onMessage.fire({ state, available: false });
    host.onMessage.fire({ type: "pin", id: doc.name });
    assert.equal(await reply, "limited");
    assert.equal(await f.popup("check"), "limited");
    host.onMessage.fire({ type: "command", action: "mute", id: doc.name, request: "m", expiresAt: Date.now() + 2000 });
    await pause();
    assert.equal(f.data[0].mutedInfo.muted, true);
    assert.equal("available" in f.snapshot().tabs[0], false);
    doc.onMessage.fire({ state: { ...state, volume: 1 }, available: true });
    assert.equal(await f.popup("check"), "pinned");
});

test("manual pin is explicit, temporary, and removed on unpin", async () => {
    const f = fixture(1, false);
    const reply = f.popup("pin");
    await pause();
    const host = f.hosts[0];
    assert.equal(host.sent.at(-1).pin, f.docs.get(1).name);
    host.onMessage.fire({ type: "pin", id: f.docs.get(1).name });
    assert.equal(await reply, "pinned");
    const unpin = f.popup("unpin");
    await pause();
    assert.equal(host.sent.at(-1).expected, f.docs.get(1).name);
    host.onMessage.fire({ type: "pin", id: "" });
    assert.equal(await unpin, "ready");
    f.tick(100);
    assert.equal(host.sent.at(-1).tabs.length, 0);
    assert.ok(host.closed);
});

test("granting site access and changing focus preserve the exact pinned player", async () => {
    const f = fixture(2, false);
    const pending = f.popup("pin");
    await pause();
    const host = f.hosts[0], first = f.docs.get(1);
    host.onMessage.fire({ type: "pin", id: first.name });
    assert.equal(await pending, "pinned");
    f.origins.push(grant);
    f.api.permissions.onAdded.fire({ origins: [grant] });
    await pause();
    assert.equal(f.docs.get(1), first);
    assert.equal(await f.popup("check", 1), "pinned");
    f.data[0].active = false;
    f.data[1].active = true;
    assert.equal(await f.popup("check", 2), "ready");
    host.onMessage.fire({ type: "command", id: first.name, action: "pause", request: "selected", expiresAt: Date.now() + 2000 });
    await pause();
    assert.equal(first.sent.at(-1).request, "selected");
    assert.ok(!f.docs.get(2).sent.some(message => message.request === "selected"));
    first.onMessage.fire({ request: "selected", ok: true, state: { title: "Hello", playing: false } });
    host.onMessage.fire({ type: "pin", id: "" });
    f.data[0].active = true;
    f.data[1].active = false;
    assert.equal(await f.popup("check", 1), "ready");
    assert.equal(f.snapshot().tabs.length, 2);
});

test("desktop pin changes release temporary grants and preserve permanent grants", async () => {
    const f = fixture(2, false);
    const first = f.popup("pin");
    await pause();
    const host = f.hosts[0];
    host.onMessage.fire({ type: "pin", id: f.docs.get(1).name });
    assert.equal(await first, "pinned");
    host.onMessage.fire({ type: "pin", id: "" });
    assert.equal(f.snapshot().tabs.length, 0);
    assert.equal(await f.popup("check"), "ready");
    f.origins.push(grant);
    f.api.permissions.onAdded.fire();
    await pause();
    host.onMessage.fire({ type: "pin", id: f.docs.get(1).name });
    assert.equal(await f.popup("check"), "pinned");
    host.onMessage.fire({ type: "pin", id: f.docs.get(2).name });
    assert.equal(f.snapshot().tabs.length, 2);
    assert.equal(await f.popup("check"), "ready");
});

test("rapid switches ignore stale replies and cannot leave superseded pages attached", async () => {
    const f = fixture(2, false);
    const first = f.popup("pin");
    await pause();
    f.data[0].active = false;
    f.data[1].active = true;
    const second = f.popup("pin", 2);
    await pause();
    const host = f.hosts[0];
    host.onMessage.fire({ type: "pin", id: f.docs.get(2).name });
    host.onMessage.fire({ type: "pin", id: f.docs.get(1).name });
    assert.equal(await first, "unavailable");
    assert.equal(await second, "pinned");
    assert.equal(await f.popup("check", 2), "pinned");
    assert.equal(f.snapshot().tabs.length, 1);
    assert.ok(f.docs.get(1).closed);
});

test("no host acknowledgment means no pin or temporary monitoring", async () => {
    const f = fixture(1, false);
    const result = f.popup("pin");
    await pause();
    f.tick(3500);
    assert.equal(await result, "timeout");
    assert.equal(f.snapshot().tabs.length, 0);
});

test("unanswered Unpin ends temporary sharing but preserves an independent site grant", async () => {
    for (const automatic of [false, true]) {
        const f = fixture(1, automatic);
        await pause();
        const pin = f.popup("pin");
        await pause();
        const doc = f.docs.get(1);
        f.hosts[0].onMessage.fire({ type: "pin", id: doc.name });
        assert.equal(await pin, "pinned");
        const unpin = f.popup("unpin");
        await pause();
        f.tick(3500);
        assert.equal(await unpin, "timeout");
        assert.equal(!!doc.closed, !automatic);
        assert.equal(f.snapshot().tabs.length, automatic ? 1 : 0);
    }
});

test("missing native host reports a fixed reason and releases temporary access", async () => {
    const f = fixture(1, false);
    const request = f.popup("pin");
    await pause();
    f.api.runtime.lastError = { message: "Specified native messaging host not found. Private path" };
    f.hosts[0].onDisconnect.fire();
    assert.equal(await request, "missing");
    assert.ok(f.docs.get(1).closed);
    assert.equal(f.snapshot().tabs.length, 0);
});

test("a synchronous native connection error leaves no temporary document behind", async () => {
    const f = fixture(1, false);
    f.api.runtime.connectNative = () => { throw new Error("blocked"); };
    assert.equal(await f.popup("pin"), "offline");
    assert.equal(f.snapshot().tabs.length, 0);
    assert.ok(f.docs.get(1).closed);
});

test("temporary access does not survive a missing or disconnected host", async () => {
    const f = fixture(1, false);
    const reply = f.popup("pin");
    await pause();
    f.hosts[0].onDisconnect.fire();
    f.tick(750);
    assert.equal(await reply, "offline");
    f.tick(120000);
    assert.equal(f.hosts.length, 1);
    assert.equal(f.snapshot().tabs.length, 0);
});

test("same tab navigation cannot inherit queued commands from the previous document", async () => {
    const f = fixture(1);
    await pause();
    const doc = f.docs.get(1);
    const host = f.hosts[0];
    doc.onDisconnect.fire();
    f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
    await pause();
    assert.notEqual(f.docs.get(1).name, doc.name);
    host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000, id: doc.name, action: "toggle", request: "test" });
    assert.equal(host.sent.at(-1).ok, false);
    assert.equal(f.docs.get(1).sent.length, 0);
});

test("completion before the old content port closes reattaches the grant, never the pin", async () => {
    const f = fixture(1);
    await pause();
    f.tick(2000);
    await pause();
    const old = f.docs.get(1), host = f.hosts[0];
    host.onMessage.fire({ type: "pin", id: old.name });
    f.api.tabs.onUpdated.fire(1, { status: "loading" }, f.data[0]);
    f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
    assert.equal(f.docs.get(1), old);
    old.onDisconnect.fire();
    await pause();
    assert.equal(f.snapshot().tabs.length, 1);
    assert.notEqual(f.docs.get(1), old);
    assert.notEqual(f.docs.get(1).name, old.name);
    assert.equal(await f.popup("check"), "ready");
    host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000,
        id: old.name, action: "toggle", request: "stale" });
    assert.equal(host.sent.at(-1).ok, false);
    assert.equal(f.docs.get(1).sent.length, 0);
});

test("a deferred automatic reattach respects changed grants, tab state and origin", async () => {
    for (const reason of ["revoked", "closed", "moved", "incognito", "discarded", "loading"]) {
        const f = fixture(1);
        await pause();
        f.tick(2000);
        await pause();
        const old = f.docs.get(1);
        let finish;
        f.api.tabs.get = () => new Promise(resolve => { finish = resolve; });
        f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
        old.onDisconnect.fire();
        if (reason === "revoked") {
            f.origins.pop();
            f.api.permissions.onRemoved.fire({ origins: [grant] });
        }
        if (reason === "moved") f.data[0].url = "https://example.org/";
        if (reason === "incognito") f.data[0].incognito = true;
        if (reason === "discarded") f.data[0].discarded = true;
        if (reason === "loading") f.data[0].status = "loading";
        finish(reason === "closed" ? undefined : f.data[0]);
        await pause();
        assert.equal(f.snapshot().tabs.length, 0, reason);
        assert.equal(f.docs.get(1), old);
    }
});

test("temporary pins and expired documents cannot trigger reattachment", async () => {
    for (const manual of [true, false]) {
        const f = fixture(1, !manual);
        const result = manual && f.popup("pin");
        await pause();
        const old = f.docs.get(1), host = f.hosts[0];
        host.onMessage.fire({ type: "pin", id: old.name });
        if (manual) assert.equal(await result, "pinned");
        f.tick(2000);
        await pause();
        f.api.tabs.onUpdated.fire(1, { status: "complete" }, f.data[0]);
        if (!manual) {
            host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000,
                id: old.name, action: "toggle", request: "stalled" });
            f.tick(2000);
        }
        old.onDisconnect.fire();
        await pause();
        assert.equal(f.snapshot().tabs.length, 0);
        assert.equal(f.docs.get(1), old);
    }
});

test("a late command after the last tab closes cannot cancel companion shutdown", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    f.api.tabs.onRemoved.fire(1);
    host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000,
        id: f.docs.get(1).name, action: "status", request: "late" });
    assert.equal(host.sent.at(-1).ok, false);
    f.tick(100);
    assert.equal(host.closed, true);
    assert.equal(f.hosts.length, 1);
});

test("a muted tab stops activity heartbeats until it is audible again", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    const update = muted => {
        f.data[0].mutedInfo = { muted };
        f.api.tabs.onUpdated.fire(1, { mutedInfo: { muted } }, f.data[0]);
        f.tick(100);
    };
    update(true);
    const baseline = host.sent.length;
    f.tick(15000);
    assert.equal(host.sent.length, baseline);
    update(false);
    f.tick(15000);
    assert.equal(host.sent.length, baseline + 2);
});

test("tab mute does not affect other tabs, and rapid updates are coalesced", async () => {
    const f = fixture(2);
    await pause();
    const host = f.hosts[0];
    host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000, id: f.docs.get(1).name, action: "mute", request: "mute" });
    await pause();
    assert.equal(host.sent.at(-2).tabs[0].muted, true);
    assert.equal(host.sent.at(-2).tabs[1].muted, false);
    assert.equal(host.sent.at(-1).ok, true);
    const baseline = host.sent.length;
    for (let i = 0; i < 200; i++) f.api.tabs.onUpdated.fire(2, { audible: true }, f.data[1]);
    f.tick(100);
    assert.equal(host.sent.length, baseline + 1);
    f.tick(15000);
    assert.equal(host.sent.length, baseline + 2);
});

test("a delayed unpin cannot clear the new tab or leave the popup waiting", async () => {
    const f = fixture(2);
    await pause();
    const host = f.hosts[0];
    host.onMessage.fire({ type: "pin", id: f.docs.get(1).name });
    const clear = f.popup("unpin");
    await pause();
    assert.equal(host.sent.at(-1).expected, f.docs.get(1).name);
    host.onMessage.fire({ type: "pin", id: f.docs.get(2).name });
    assert.equal(await clear, "ready");
    f.data[1].active = true;
    assert.equal(await f.popup("check", 2), "pinned");
});

test("retired volume commands and unknown actions never reach the document", async () => {
    const f = fixture(1);
    await pause();
    const doc = f.docs.get(1);
    const host = f.hosts[0];
    for (const action of ["volume", "restoreVolume", "unknown"]) {
        host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000, id: doc.name,
            request: action, action, value: action === "volume" ? .4 : 0 });
        assert.equal(host.sent.at(-1).request, action);
        assert.equal(host.sent.at(-1).ok, false);
    }
    assert.equal(doc.sent.length, 0);
});

test("late actions expire in transit without evicting the tab or toggling a player", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    const doc = f.docs.get(1);
    for (const expiresAt of [undefined, 0, Date.now() - 1]) {
        host.onMessage.fire({ type: "command", id: doc.name, action: "toggle", request: "old", expiresAt });
        assert.equal(host.sent.at(-1).ok, false);
    }
    assert.equal(doc.sent.length, 0);
    const expiresAt = Date.now() + 2000;
    host.onMessage.fire({ type: "command", id: doc.name, action: "pause", request: "new", expiresAt });
    assert.equal(doc.sent[0].expiresAt, expiresAt);
    const { port, elements } = player();
    port.onMessage.fire({ ...doc.sent[0], expiresAt: Date.now() - 1 });
    await pause();
    assert.equal(port.sent.at(-1).ok, false);
    assert.equal(elements[0].paused, false);
});

test("muting checks the deadline again after looking up the tab", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    let now = 100;
    f.context.Date = { now: () => now };
    f.api.tabs.get = async () => {
        now = 200;
        return f.data[0];
    };
    host.onMessage.fire({ type: "command", id: f.docs.get(1).name, action: "mute", request: "late", expiresAt: 200 });
    await pause();
    assert.equal(host.sent.at(-1).ok, false);
    assert.equal(f.data[0].mutedInfo, undefined);
    assert.equal(f.snapshot().tabs.length, 1);
});

test("a stalled status query keeps the same document and ignores its late response", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    const doc = f.docs.get(1);
    const message = { type: "command", expiresAt: Date.now() + 2000, action: "status", id: doc.name };
    host.onMessage.fire({ ...message, request: "slow" });
    f.tick(2000);
    assert.equal(host.sent.at(-1).ok, false);
    assert.equal(f.snapshot().tabs[0].id, doc.name);
    host.onMessage.fire({ ...message, request: "fresh" });
    doc.onMessage.fire({ request: "slow", state: { title: "stale" }, ok: true });
    assert.equal(f.snapshot().tabs[0].title, "Hello");
    doc.onMessage.fire({ request: "fresh", state: { title: "current" }, ok: true });
    assert.equal(host.sent.at(-1).ok, true);
    assert.equal(host.sent.at(-1).request, "fresh");
    assert.equal(f.snapshot().tabs[0].title, "current");
});

test("timed out media command expires the document rather than replaying", async () => {
    const f = fixture(1);
    await pause();
    const host = f.hosts[0];
    host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000, id: f.docs.get(1).name, action: "play", request: "play" });
    f.tick(3000);
    assert.ok(!host.sent.some(message => message.type === "result"));
    assert.equal(f.snapshot().tabs.length, 0);
    assert.equal(f.docs.get(1).sent.length, 1);
});

test("bounded snapshots under high tab counts", async t => {
    for (const size of [1, 10, 50, 200]) {
        const f = fixture(size);
        await pause();
        const start = performance.now();
        let payload;
        for (let i = 0; i < 1000; i++) payload = JSON.stringify(f.snapshot());
        t.diagnostic(size + " tabs, 1000 state serializations " + (performance.now() - start).toFixed(1)
            + " ms, " + Buffer.byteLength(payload) + " bytes per snapshot");
        assert.equal(f.docs.size, Math.min(size, 32));
        assert.equal(JSON.parse(payload).tabs.length, Math.min(size, 32));
    }
});
