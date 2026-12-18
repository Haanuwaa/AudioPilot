"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const vm = require("node:vm");
const { createHash } = require("node:crypto");

const source = file => readFileSync(join(__dirname, file), "utf8");
const extension = new vm.Script(source("media.js") + "\n" + source("background.js"));
const grant = "https://music.example.com/*";
const pause = () => new Promise(resolve => setImmediate(resolve));

class Signal {
    listeners = [];
    addListener(callback) { this.listeners.push(callback); }
    fire(...args) { for (const callback of this.listeners) callback(...args); }
}

async function openPopup(url = "https://music.example.com/player") {
    const elements = {};
    const onMessage = new Signal();
    const runtime = { onMessage, sendMessage: async () => "ready" };
    const permissions = { getAll: async () => ({ origins: [] }), onAdded: new Signal(), onRemoved: new Signal() };
    function element() {
        return {
            children: [], disabled: false,
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) { this.children = items; },
            focus() { this.focused = true; },
            setAttribute(key, value) { this[key] = value; }
        };
    }
    const document = {
        documentElement: {},
        createElement: element,
        getElementById: id => elements[id] ??= element()
    };
    const browser = {
        i18n: { getMessage: key => key, getUILanguage: () => "en" },
        tabs: { query: async () => [{ id: 1, url }] },
        runtime, permissions
    };
    vm.runInNewContext(source("popup.js"), { document, browser, URL });
    await pause();
    return { ...elements, siteNotice: document.getElementById("siteNotice"), permissions, runtime, onMessage };
}

test("the popup keeps focusable controls stable and serializes pin changes", async () => {
    const { pin, allow, controls, status, runtime, onMessage } = await openPopup();
    const calls = [];
    let finish;
    runtime.sendMessage = ({ action }) => new Promise(resolve => {
        calls.push(action);
        finish = resolve;
    });
    const pending = pin.onclick();
    onMessage.fire({ type: "selection", tabId: 1 });
    await pin.onclick();
    let blocked = false;
    allow.onclick({ preventDefault() { blocked = true; } });
    assert.ok(blocked);
    assert.equal(controls.ariaBusy, "true");
    assert.equal(status.textContent, "ready");
    assert.equal(pin.disabled, false);
    assert.equal(allow.disabled, false);
    finish("pinned");
    await pending;
    assert.equal(controls.ariaBusy, "false");
    assert.equal(pin.textContent, "unpin");
    const clearing = pin.onclick();
    finish("ready");
    await clearing;
    assert.deepEqual(calls, ["pin", "unpin"]);
    assert.equal(pin.textContent, "pin");
});

test("site permission changes use actual grants and preserve the latest desktop selection", async () => {
    const { pin, allow, permissions, runtime, onMessage } = await openPopup();
    allow.checked = true;
    permissions.request = async () => { throw new Error("denied"); };
    await allow.onchange();
    assert.equal(allow.checked, false);
    permissions.request = async () => true;
    permissions.getAll = async () => ({ origins: [grant] });
    runtime.sendMessage = async () => {
        onMessage.fire({ type: "selection", tabId: 1 });
        return "ready";
    };
    allow.checked = true;
    await allow.onchange();
    assert.equal(pin.textContent, "unpin");
    assert.equal(allow.checked, true);
    permissions.remove = async () => true;
    permissions.getAll = async () => { throw new Error("unknown"); };
    allow.checked = false;
    await allow.onchange();
    assert.ok(allow.indeterminate && allow.disabled && pin.disabled);
});

test("manage sites works from a restricted page and revokes only the chosen exact grant", async () => {
    const { sites, siteList, siteNotice, permissions, manage } = await openPopup("about:blank");
    let origins = [grant, "https://*/*", "http://music.example.com/*", "<all_urls>", "https://*.example.org/*"];
    permissions.getAll = async () => ({ origins });
    permissions.remove = async request => {
        assert.deepEqual([...request.origins], [grant]);
        origins = origins.filter(value => value !== grant);
        return true;
    };
    sites.open = true;
    await sites.ontoggle();
    assert.equal(siteList.children.length, 2);
    const button = siteList.children[1].children[1];
    assert.equal(button["aria-label"], "revoke https://music.example.com");
    await button.onclick();
    assert.equal(siteNotice.textContent, "");
    assert.equal(siteList.children.length, 1);
    assert.equal(siteList.children[0].children[0].textContent, "http://music.example.com");
    assert.ok(manage.focused);
    sites.open = false;
    sites.ontoggle();
    assert.equal(siteList.children.length, 0);
});

test("the popup shows the scope of a site grant without a port, query or credentials", async () => {
    const popup = await openPopup("https://user:password@music.example.com:8443/player?token=secret");
    assert.equal(popup.site.textContent, "https://music.example.com");
    assert.equal(popup.siteList.children.length, 0);
});

test("revoking from the list reconciles current site access and reports rejected changes", async () => {
    const { sites, siteList, siteNotice, permissions, allow } = await openPopup();
    let origins = [grant];
    permissions.getAll = async () => ({ origins });
    permissions.remove = async () => { throw new Error("denied"); };
    sites.open = true;
    await sites.ontoggle();
    await siteList.children[0].children[1].onclick();
    assert.equal(siteNotice.textContent, "siteError");
    assert.ok(allow.checked);
    permissions.remove = async () => { origins = []; };
    await siteList.children[0].children[1].onclick();
    assert.equal(siteNotice.textContent, "empty");
    assert.equal(allow.checked, false);
});

test("the popup follows external permission changes and explains automatic sharing", async () => {
    const { permissions, status, allow, pin, runtime } = await openPopup();
    let origins = [grant];
    permissions.getAll = async () => ({ origins });
    permissions.onAdded.fire();
    await pause();
    assert.ok(allow.checked);
    assert.equal(status.textContent, "automatic");
    origins = [];
    runtime.sendMessage = async () => "consent";
    permissions.onRemoved.fire();
    await pause();
    assert.equal(status.textContent, "consent");
    assert.ok(!allow.checked && allow.disabled && pin.disabled);
});

test("timeout does not silently switch an unpin attempt to a new pin", async () => {
    const { pin, runtime, onMessage, status } = await openPopup();
    onMessage.fire({ type: "selection", tabId: 1 });
    const requests = [];
    runtime.sendMessage = async ({ action }) => { requests.push(action); return "timeout"; };
    await pin.onclick();
    assert.equal(status.textContent, "timeout");
    assert.equal(pin.textContent, "unpin");
    await pin.onclick();
    assert.deepEqual(requests, ["unpin", "unpin"]);
});

test("a capacity warning takes priority over an unrelated selection broadcast", async () => {
    const { pin, runtime, onMessage, status } = await openPopup();
    runtime.sendMessage = async () => {
        onMessage.fire({ type: "selection", tabId: 2 });
        return "limit";
    };
    await pin.onclick();
    onMessage.fire({ type: "selection", tabId: 3 });
    assert.equal(status.textContent, "limit");
    assert.equal(pin.disabled, false);
});

function channel() {
    return {
        onMessage: new Signal(), onDisconnect: new Signal(), sent: [],
        postMessage(message) {
            assert.equal(this.closed, undefined);
            this.sent.push(JSON.parse(JSON.stringify(message)));
        },
        disconnect() { this.closed = true; }
    };
}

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
            async executeScript({ target: { tabId }, args: [, name] }) {
                const tab = data[tabId - 1];
                const sender = { tab, url: tab.url, frameId: 0 };
                const doc = Object.assign(channel(), { name, sender });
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

test("an automatic site's temporary volume is released on pin change or host disconnect", async () => {
    for (const disconnect of [true, false]) {
        const f = fixture(2);
        await pause();
        const doc = f.docs.get(1);
        const host = f.hosts[0];
        host.onMessage.fire({ type: "pin", id: doc.name });
        host.onMessage.fire({ type: "command", expiresAt: Date.now() + 2000, id: doc.name, request: "adjust", action: "volume", value: .4 });
        doc.onMessage.fire({ state: { volume: .4 }, request: "adjust", ok: true });
        if (disconnect) host.onDisconnect.fire();
        else host.onMessage.fire({ type: "pin", id: f.docs.get(2).name });
        assert.deepEqual(doc.sent.at(-1), { action: "restoreVolume" });
        assert.equal(f.docs.get(2).sent.length, 0);
    }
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
    const { port, elements, send } = player();
    port.onMessage.fire({ ...doc.sent[0], expiresAt: Date.now() - 1 });
    await pause();
    assert.equal(port.sent.at(-1).ok, false);
    assert.equal(elements[0].paused, false);
    await send("volume", .25);
    port.onMessage.fire({ action: "restoreVolume" });
    await pause();
    assert.equal(elements[0].volume, 1);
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

function player(title = "\u0001Track" + "x".repeat(400), origin = "https://a.test", setup) {
    const port = channel();
    class Media extends EventTarget {
        currentSrc = "test";
        isConnected = true;
        duration = 30;
        position = 4;
        get currentTime() { return this.position; }
        set currentTime(value) {
            this.position = value;
            this.dispatchEvent(new Event("seeked"));
        }
        paused = false;
        volume = 1;
        seekable = { length: 2, start: i => i ? 15 : 0, end: i => i ? 30 : 9 };
        pause() { this.paused = true; }
        async play() { this.paused = false; }
    }
    const elements = [new Media()];
    const window = { addEventListener() {} };
    window.top = window;
    const events = {};
    const context = {
        window, document: { title, querySelectorAll: () => elements, addEventListener(name, handler) { events[name] = handler; } },
        HTMLMediaElement: Media, location: { origin },
        chrome: { runtime: { connect: () => port } }, performance, AbortController,
        setTimeout() {}, clearTimeout() {}
    };
    setup?.(context);
    vm.runInNewContext(source("media.js") + "\nmonitorDocument(location.origin, 'id')", context);
    return { elements, port, events, context, send: async (action, value) => {
        port.onMessage.fire({ request: "test", action, value, expiresAt: Date.now() + 2000 });
        await pause();
        return port.sent.at(-1);
    } };
}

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

test("a web player with no attached media cannot control a remote device", async () => {
    const { elements, send, context } = player();
    context.location.hostname = "open.spotify.com";
    elements.length = 0;
    for (const action of ["play", "toggle", "seek", "next", "previous", "volume"]) {
        const reply = await send(action, .5);
        assert.equal(reply.ok, false);
        assert.equal(reply.state.canSeek, false);
        assert.equal(reply.state.title, "");
    }
});

test("ambiguous elements, autoplay rejection and invalid volume fail closed", async () => {
    const { send, elements } = player();
    assert.equal((await send("volume", .4)).state.volume, .4);
    assert.equal((await send("volume", 1.1)).ok, false);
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

function worldwidePlayer() {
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
        }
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
        assert.equal((await send("pause")).ok, false, outcome);
        // A later manual pause must not turn a failed command into permission to resume.
        site.archive = false;
        site.buttons = [button];
        button.state = "paused";
        assert.equal((await send("play")).ok, false, outcome);
        assert.equal(button.clicks, 1);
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

test("NTS never retries a refused restart or confirms an unexpected channel", async () => {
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
        else assert.equal(result.ok, false);
        assert.equal(button.clicks, 1);
        assert.equal(rows[1].clicks, 0);
    }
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

test("steady playback skips redundant reports but commands return the live position", async () => {
    const { elements, send, port, events } = player();
    elements[0].currentTime = 6;
    events.playing({ target: elements[0], isTrusted: true });
    assert.equal(port.sent.length, 1);
    assert.equal((await send("status")).state.position, 6);
    assert.equal(port.sent.length, 2);
});

test("volume adjustments restore the original value only while still owned", async () => {
    const { send, elements, port } = player();
    const media = elements[0];
    media.volume = .79;
    media.muted = true;
    assert.ok((await send("volume", .27)).ok);
    assert.ok((await send("volume", 0)).ok);
    assert.ok((await send("restoreVolume")).ok);
    assert.equal(media.volume, .79);
    assert.equal(media.muted, true);
    assert.equal((await send("restoreVolume")).ok, false);
    await send("volume", .3);
    media.volume = .48;
    assert.equal((await send("restoreVolume")).ok, false);
    assert.equal(media.volume, .48);
    await send("volume", .1);
    port.onDisconnect.fire();
    assert.equal(media.volume, .48);
});

test("a manual adjustment relinquishes ownership even if the slider returns to the applied value", async () => {
    const { elements, events, send } = player();
    const media = elements[0];
    await send("volume", .2);
    media.volume = .5;
    events.volumechange({ target: media, isTrusted: true });
    media.volume = .2;
    assert.equal((await send("restoreVolume")).ok, false);
    assert.equal(media.volume, .2);
});

test("volume restoration never transfers to a new source, player or detached element", async () => {
    for (const change of ["source", "stream", "detached", "replacement"]) {
        const { send, elements } = player();
        const media = elements[0];
        await send("volume", .33);
        if (change === "source") media.currentSrc = "another";
        else if (change === "stream") media.srcObject = {};
        else {
            media.isConnected = false;
            if (change === "replacement") elements[0] = new media.constructor();
        }
        assert.equal((await send("restoreVolume")).ok, false);
        assert.equal(media.volume, .33);
        if (change === "replacement") assert.equal(elements[0].volume, 1);
    }
});

test("localized strings and host allowlist match release manifests", () => {
    const messages = JSON.parse(source("messages.json"));
    assert.equal(Object.keys(messages).length, 8);
    for (const language of Object.values(messages)) assert.deepEqual(Object.keys(language), Object.keys(messages.en));
    const manifest = JSON.parse(source("manifest.json"));
    assert.deepEqual(manifest.permissions, ["activeTab", "scripting", "nativeMessaging", "alarms"]);
    const id = createHash("sha256").update(Buffer.from(manifest.key, "base64")).digest("hex")
        .slice(0, 32).replace(/./g, c => "abcdefghijklmnop"[parseInt(c, 16)]);
    const transport = source("../../AudioPilot.Core/Services/Browser/BrowserTransport.cs");
    for (const browser of ["chromium", "gecko"]) {
        const native = JSON.parse(source("../../AudioPilot.BrowserHost/audiopilot." + browser + ".json"));
        assert.equal(native.name, "com.audiopilot.browser");
        assert.equal(native.path, "AudioPilot.BrowserHost.exe");
        assert.equal(native.type, "stdio");
        if (browser === "chromium") assert.deepEqual(native.allowed_origins, ["chrome-extension://" + id + "/"]);
        else assert.deepEqual(native.allowed_extensions, ["audiopilot@haanuwaa.github.io"]);
    }
    const registration = source("../../scripts/register-BrowserHost.ps1");
    assert.ok(transport.includes('ChromeId = "' + id + '"'));
    const geckoId = "audiopilot@haanuwaa.github.io";
    assert.ok(transport.includes('GeckoId = "' + geckoId + '"'));
    assert.ok(source("build.ps1").includes("$firefoxId = '" + geckoId + "'"));
    // Standalone registration must accept exactly the same identities as the MSI.
    assert.deepEqual(registration.split(/\r?\n/).map(line => line.trim())
        .filter(line => line.startsWith("$data.allowed_")), [
        "$data.allowed_extensions = @('" + geckoId + "')",
        "$data.allowed_origins = @('chrome-extension://" + id + "/')"
    ]);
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
