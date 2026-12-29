"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const { source, grant, pause, Signal } = require("./fixtures");

const messages = JSON.parse(source("messages.json"));
const manifest = JSON.parse(source("manifest.json"));
const options = [...source("popup.html").matchAll(/<option value="([^"]+)" lang="([^"]+)"/g)]
    .map(([, value, lang]) => ({ value, lang }));

async function openPopup(url = "https://music.example.com/player", getAll = async () => ({ origins: [] }),
    language = "en", prefs = {}, shortcut = "Ctrl+Shift+K", configure) {
    const elements = {};
    const onMessage = new Signal();
    const runtime = { onMessage, sendMessage: async () => "ready",
        getManifest: () => manifest, getURL: path => path };
    const permissions = { getAll, onAdded: new Signal(), onRemoved: new Signal() };
    function element() {
        return {
            children: [], disabled: false, classList: { toggle() {} },
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) { this.children = items; },
            focus() { this.focused = true; },
            setAttribute(key, value) { this[key] = value; }
        };
    }
    const document = {
        documentElement: { dataset: {} },
        createElement: element,
        getElementById: id => elements[id] ??= element()
    };
    Object.defineProperty(document.getElementById("pin"), "textContent", {
        get: () => elements.pinLabel.textContent
    });
    document.getElementById("locale").options = options;
    const browser = {
        i18n: { getMessage: key => key === "popupLocale" ? language : key },
        storage: { local: { get: async () => prefs, set: async data => Object.assign(prefs, data) } },
        commands: { getAll: async () => [{ name: "_execute_action", shortcut }] },
        tabs: {
            query: async () => [{ id: 1, url, mutedInfo: { muted: false } }],
            onUpdated: new Signal()
        },
        runtime, permissions
    };
    const requests = [];
    const fetch = async path => {
        requests.push(path);
        const code = path.split("/")[1];
        assert.equal(path, "_locales/" + code + "/messages.json");
        const values = { ...messages[code], popupLocale: code };
        return { json: async () => Object.fromEntries(Object.entries(values).map(([k, message]) => [k, { message }])) };
    };
    const window = new EventTarget();
    configure?.(browser, window);
    vm.runInNewContext(source("popup.js"), { document, browser, URL, fetch, window, crypto });
    await pause();
    return { ...elements, siteNotice: document.getElementById("siteNotice"), permissions, runtime, onMessage, document, browser, requests };
}

test("settings work on restricted pages, persist locally and restore focus", async () => {
    const prefs = {};
    const popup = await openPopup("about:blank", undefined, "en", prefs);
    const { info, back, document, locale, appearance, version, keys, pin } = popup;
    assert.ok(pin.disabled && !info.disabled);
    assert.ok(popup.local.hidden);
    assert.equal(version.textContent, manifest.version);
    assert.equal(keys.textContent, "Ctrl+Shift+K");
    info.onclick();
    assert.ok(back.focused && document.getElementById("controls").hidden);
    appearance.value = "dark";
    await appearance.onchange();
    locale.value = "ar";
    await locale.onchange();
    back.onclick();
    assert.ok(info.focused && document.getElementById("preferences").hidden);
    assert.deepEqual(prefs, { popupLanguage: "ar", popupTheme: "dark" });
    const reopened = await openPopup("about:blank", undefined, "en", prefs, "");
    assert.equal(reopened.document.documentElement.dir, "rtl");
    assert.equal(reopened.document.documentElement.dataset.theme, "dark");
    assert.equal(reopened.keys.textContent, messages.ar.unassigned);
    assert.equal(reopened.status.textContent, messages.ar.unavailable);
});

test("the popup lists each packaged language once with its website language tag", () => {
    assert.deepEqual(options.map(option => option.value).sort(), Object.keys(messages).sort());
    const websiteTags = { pt_BR: "pt-BR", zh_CN: "zh-Hans", zh_TW: "zh-Hant" };
    for (const { value, lang } of options) {
        assert.equal(lang, websiteTags[value] ?? value, value);
    }
});

test("each packaged language updates pinned state, site actions and help without new access", async () => {
    const popup = await openPopup(undefined, async () => ({ origins: [grant] }));
    const { locale, sites, siteList, info, back, guide, policy, status, pin, allow, onMessage, runtime } = popup;
    sites.open = true;
    await sites.ontoggle();
    const [name, revoke] = siteList.children[0].children;
    info.onclick();
    onMessage.fire({ type: "selection", tabId: 1, status: "pinned" });
    let calls = 0;
    runtime.sendMessage = async () => { calls++; };
    for (const { value, lang } of options) {
        locale.value = value;
        await locale.onchange();
        const expected = messages[value];
        assert.equal(info["aria-label"], expected.settings);
        assert.equal(back["aria-label"], expected.back);
        assert.equal(status.textContent, expected.pinnedAutomatic);
        assert.equal(pin.textContent, expected.unpin);
        assert.equal(popup.playPauseLabel.textContent, expected.playPause);
        assert.equal(popup.muteTabLabel.textContent, expected.muteTab);
        assert.equal(popup.localResult.textContent, expected.localHint);
        assert.ok(allow.checked);
        assert.equal(revoke["aria-label"], expected.revoke + " " + name.textContent);
        const base = "https://haanuwaa.github.io/AudioPilot/" + (lang === "en" ? "" : lang + "/");
        assert.equal(guide.href, base + "browser.html");
        assert.equal(policy.href, base + "browser-privacy.html");
    }
    assert.equal(calls, 0);
    assert.deepEqual(popup.requests, options.map(o => "_locales/" + o.value + "/messages.json"));
});

test("revoking a pinned site while settings is open clears the pin and translated site list", async () => {
    const { sites, siteList, siteNotice, info, back, locale, permissions, runtime, onMessage, pin, allow, status } =
        await openPopup(undefined, async () => ({ origins: [grant] }));
    sites.open = true;
    await sites.ontoggle();
    onMessage.fire({ type: "selection", tabId: 1, status: "pinned" });
    info.onclick();
    locale.value = "ar";
    await locale.onchange();
    assert.equal(pin.textContent, messages.ar.unpin);
    assert.equal(siteList.children.length, 1);

    permissions.getAll = async () => ({ origins: [] });
    runtime.sendMessage = async () => "unavailable";
    permissions.onRemoved.fire({ origins: [grant] });
    await pause();
    back.onclick();
    assert.equal(siteList.children.length, 0);
    assert.equal(siteNotice.textContent, messages.ar.empty);
    assert.equal(status.textContent, messages.ar.revoked);
    assert.equal(pin.textContent, messages.ar.pin);
    assert.ok(pin.disabled && !allow.checked);
});

test("invalid preferences cannot select external resources or override browser defaults", async () => {
    const prefs = { popupLanguage: "../../other", popupTheme: "unknown" };
    const popup = await openPopup(undefined, undefined, "zh_TW", prefs);
    assert.deepEqual(popup.requests, []);
    assert.equal(popup.document.documentElement.lang, "zh-Hant");
    assert.equal(popup.appearance.value, "system");
    popup.locale.value = "ar";
    const pending = popup.locale.onchange();
    popup.locale.value = "";
    await popup.locale.onchange();
    await pending;
    assert.equal(popup.document.documentElement.lang, "zh-Hant");
    assert.equal(popup.document.documentElement.dir, "ltr");
    assert.equal(prefs.popupLanguage, "");
});

test("a failed preference write leaves controls usable and clears the warning on retry", async () => {
    const { browser, appearance, document, saveError, pin } = await openPopup();
    const store = browser.storage.local;
    const set = store.set;
    store.set = async () => { throw new Error("unavailable"); };
    appearance.value = "light";
    await appearance.onchange();
    assert.equal(document.documentElement.dataset.theme, "light");
    assert.equal(saveError.textContent, "saveError");
    assert.equal(pin.disabled, false);
    store.set = set;
    appearance.value = "system";
    await appearance.onchange();
    assert.equal(saveError.textContent, "");
});

test("Arabic mirrors the popup while site origins remain left-to-right", async () => {
    assert.deepEqual(options.map(o => o.value).sort(), Object.keys(messages).sort());
    for (const { value: language, lang } of options) {
        const popup = await openPopup(undefined, async () => ({ origins: [grant] }), language);
        assert.equal(popup.document.documentElement.lang, lang);
        assert.equal(popup.document.documentElement.dir, lang === "ar" ? "rtl" : "ltr");
        popup.sites.open = true;
        await popup.sites.ontoggle();
        assert.equal(popup.siteList.children[0].children[0].dir, "ltr");
        assert.match(source("popup.html"), /id="site" dir="ltr"/);
    }
});

test("a pinned tab distinguishes automatic sharing even without a controllable player", async () => {
    const { status, pin, permissions, onMessage, runtime } = await openPopup();
    permissions.getAll = async () => ({ origins: [grant] });
    runtime.sendMessage = async () => "pinned";
    permissions.onAdded.fire({ origins: [grant] });
    await pause();
    assert.equal(status.textContent, "pinnedAutomatic");
    assert.equal(pin["data-pinned"], "true");
    onMessage.fire({ type: "selection", tabId: 1, status: "limited" });
    assert.equal(status.textContent, "limitedAutomatic");
    onMessage.fire({ type: "selection", tabId: 2 });
    assert.equal(status.textContent, "automatic");
    assert.equal(pin["data-pinned"], "false");
});

test("only confirmed loss of this grant explains a hidden tab URL as revocation", async () => {
    const { status, allow, pin, permissions, runtime, manage, document } = await openPopup();
    permissions.request = async () => false;
    runtime.sendMessage = async () => "unavailable";
    allow.checked = true;
    await allow.onchange();
    assert.equal(status.textContent, "unavailable");
    permissions.getAll = async () => ({ origins: [grant] });
    runtime.sendMessage = async () => "pinned";
    permissions.onAdded.fire();
    await pause();
    document.activeElement = pin;
    permissions.getAll = async () => ({ origins: [] });
    runtime.sendMessage = async () => "unavailable";
    permissions.onRemoved.fire();
    await pause();
    assert.equal(status.textContent, "revoked");
    assert.ok(pin.disabled && allow.disabled && manage.focused);
    permissions.getAll = async () => ({ origins: [grant] });
    permissions.onAdded.fire();
    await pause();
    assert.equal(status.textContent, "unavailable");
    assert.ok(allow.checked && !allow.disabled);
});

test("limited tabs stay pinned and can be unpinned as the player appears or disappears", async () => {
    const { pin, runtime, status, onMessage } = await openPopup();
    const actions = [];
    runtime.sendMessage = async ({ action }) => {
        actions.push(action);
        return action === "pin" ? "limited" : "ready";
    };
    await pin.onclick();
    assert.equal(pin.textContent, "unpin");
    assert.equal(status.textContent, "limited");
    onMessage.fire({ type: "selection", tabId: 1, status: "pinned" });
    assert.equal(status.textContent, "pinned");
    onMessage.fire({ type: "selection", tabId: 1, status: "limited" });
    await pin.onclick();
    assert.deepEqual(actions, ["pin", "unpin"]);
    assert.equal(status.textContent, "ready");
});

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
    const { permissions, status, allow, pin, runtime, local } = await openPopup();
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
    assert.ok(local.hidden);
});

test("permission changes during a pin recheck access without repeating the command", async () => {
    const { permissions, status, allow, pin, runtime } = await openPopup();
    let origins = [grant];
    permissions.getAll = async () => ({ origins });
    permissions.onAdded.fire();
    await pause();
    assert.ok(allow.checked);
    const actions = [];
    let finish;
    runtime.sendMessage = async ({ action }) => {
        actions.push(action);
        if (action === "pin") return new Promise(resolve => { finish = resolve; });
        return "ready";
    };
    const pending = pin.onclick();
    origins = [];
    permissions.onRemoved.fire({ origins: [grant] });
    permissions.onRemoved.fire({ origins: [grant] });
    finish("limited");
    await pending;
    await pause();
    assert.equal(allow.checked, false);
    assert.equal(status.textContent, "ready");
    assert.equal(pin.textContent, "pin");
    assert.deepEqual(actions, ["pin", "check"]);
});

test("revocation cancelling a pending pin leaves the still-open page available for manual pinning", async () => {
    const { permissions, status, pin, runtime } = await openPopup();
    runtime.sendMessage = async ({ action }) => {
        if (action === "check") return "ready";
        permissions.onRemoved.fire({ origins: [grant] });
        return "unavailable";
    };
    await pin.onclick();
    assert.equal(status.textContent, "ready");
    assert.equal(pin.disabled, false);
});

test("timeout does not silently switch an unpin attempt to a new pin", async () => {
    const { pin, runtime, onMessage, status, permissions, allow } = await openPopup();
    onMessage.fire({ type: "selection", tabId: 1 });
    const requests = [];
    permissions.getAll = async () => ({ origins: [grant] });
    runtime.sendMessage = async ({ action }) => {
        requests.push(action);
        permissions.onAdded.fire({ origins: [grant] });
        return "timeout";
    };
    await pin.onclick();
    assert.equal(allow.checked, true);
    assert.equal(status.textContent, "timeout");
    assert.equal(pin.textContent, "unpin");
    await pin.onclick();
    assert.deepEqual(requests, ["unpin", "unpin"]);
});

test("a failed initial permission read cannot promise temporary sharing and can recover in place", async () => {
    const { sites, allow, pin, permissions, status, local } = await openPopup(undefined, async () => { throw new Error("denied"); });
    assert.equal(status.textContent, "siteError");
    assert.ok(pin.disabled && allow.indeterminate && allow.disabled);
    assert.ok(local.hidden);
    permissions.getAll = async () => ({ origins: [grant] });
    sites.open = true;
    await sites.ontoggle();
    assert.ok(!pin.disabled && allow.checked && !allow.indeterminate && !allow.disabled);
    assert.ok(!local.hidden);
    assert.equal(status.textContent, "automatic");
});

test("a failed permission refresh hides stale grant state until the next successful read", async () => {
    const { allow, permissions, status } = await openPopup();
    permissions.getAll = async () => ({ origins: [grant] });
    permissions.onAdded.fire();
    await pause();
    assert.equal(status.textContent, "automatic");
    permissions.getAll = async () => { throw new Error("unknown"); };
    permissions.onRemoved.fire();
    await pause();
    assert.ok(allow.indeterminate && allow.disabled);
    assert.equal(status.textContent, "siteError");
    permissions.getAll = async () => ({ origins: [] });
    permissions.onRemoved.fire();
    await pause();
    assert.ok(!allow.indeterminate && !allow.disabled && !allow.checked);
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

async function localPlayer(url = "https://music.example.com/player?private", watch = false) {
    const current = { id: 1, active: true, status: "complete", url, mutedInfo: { muted: false } };
    const calls = [];
    class Media {
        isConnected = true;
        currentSrc = "private";
        readyState = 4;
        paused = false;
        pause() { this.paused = true; calls.push("pause"); }
        async play() { this.paused = false; calls.push("play"); }
    }
    const media = new Media();
    const elements = [media];
    const window = new EventTarget();
    window.top = window;
    const page = {
        HTMLMediaElement: Media, window, location: new URL(url), performance: { timeOrigin: 0 },
        document: Object.assign(new EventTarget(), { querySelectorAll: () => elements, querySelector: () => null }),
        setTimeout, clearTimeout
    };
    const scripting = { async executeScript({ target, func, args }) {
        assert.equal(target.tabId, current.id);
        assert.equal(target.allFrames, undefined);
        assert.equal(args[0], new URL(url).origin);
        assert.doesNotMatch(JSON.stringify(args), /private/);
        const action = vm.runInNewContext("(" + func + ")", page);
        return [{ result: await action(...args) }];
    } };
    const connections = new Signal();
    connections.removeListener = cb => { connections.listeners = connections.listeners.filter(fn => fn !== cb); };
    const sent = [];
    const port = { onMessage: new Signal(), onDisconnect: new Signal(),
        postMessage(value) { queueMicrotask(() => listener.onMessage.fire(value)); },
        disconnect() { if (!this.closed) { this.closed = true; listener.onDisconnect.fire(); port.onDisconnect.fire(); } } };
    const listener = { onMessage: new Signal(), onDisconnect: new Signal(),
        postMessage(value) { sent.push(value); queueMicrotask(() => port.onMessage.fire(value)); },
        disconnect: () => port.disconnect() };
    page.browser = { runtime: { onConnect: connections } };
    const popup = await openPopup(url, undefined, "en", {}, "", browser => {
        const { tabs } = browser;
        tabs.get = async id => { assert.equal(id, current.id); return current; };
        tabs.update = async (id, { muted }) => {
            assert.equal(id, current.id);
            calls.push(muted);
            current.mutedInfo = { muted };
            return current;
        };
        browser.scripting = scripting;
        if (watch) tabs.connect = (id, { name, frameId }) => {
            assert.equal(id, current.id);
            assert.equal(frameId, 0);
            listener.name = name;
            connections.fire(listener);
            return port;
        };
    });
    popup.runtime.sendMessage = async () => { calls.push("shared"); };
    function event(type) {
        const e = new Event(type);
        Object.defineProperty(e, "target", { value: media });
        page.document.dispatchEvent(e);
    }
    return { ...popup, current, calls, media, elements, page, event, sent, connections, port };
}

test("open popup follows a single local player and never sends player metadata", async () => {
    const f = await localPlayer(undefined, true);
    assert.equal(f.playPauseLabel.textContent, "pause");
    assert.equal(f.playPause["data-action"], "pause");
    assert.equal(f.connections.listeners.length, 0);
    f.media.paused = true;
    f.event("pause");
    f.event("volumechange");
    await pause();
    assert.equal(f.playPauseLabel.textContent, "play");
    for (const { value } of options) {
        f.locale.value = value;
        await f.locale.onchange();
        assert.equal(f.playPauseLabel.textContent, messages[value].play);
    }
    f.media.ended = true;
    f.event("ended");
    await pause();
    assert.equal(f.playPause["data-action"], "playPause");
    assert.deepEqual(f.calls, []);
    assert.equal(f.playPause.disabled, true);
    assert.deepEqual(f.sent, ["pause", "play", "localNone"]);
});

test("delayed clicks cannot reverse external changes or erase a matching confirmation", async () => {
    const f = await localPlayer(undefined, true);
    f.media.paused = true;
    await f.playPause.onclick();
    f.event("pause");
    await pause();
    assert.equal(f.localResult.textContent, "paused");
    assert.equal(f.playPauseLabel.textContent, "play");
    f.media.paused = false;
    await f.playPause.onclick();
    f.event("play");
    await pause();
    assert.equal(f.localResult.textContent, "played");
    assert.deepEqual(f.calls, []);
    f.elements.push(new f.page.HTMLMediaElement());
    f.event("loadedmetadata");
    await pause();
    assert.equal(f.playPauseLabel.textContent, "playPause");
    assert.equal(f.localResult.textContent, "localMultiple");
    assert.equal(f.playPause.disabled, true);
});

test("unavailable players explain the reason, leave mute active and recover on playback", async () => {
    const f = await localPlayer(undefined, true);
    for (const reason of ["localNone", "localMultiple", "localSite"]) {
        if (reason === "localNone") f.elements.pop();
        if (reason === "localMultiple") f.elements.push(new f.page.HTMLMediaElement());
        if (reason === "localSite") f.media.remote = { state: "connected" };
        f.event("volumechange");
        await pause();
        assert.ok(f.playPause.disabled && !f.muteTab.disabled);
        for (const { value } of options) {
            f.locale.value = value;
            await f.locale.onchange();
            assert.ok(messages[value][reason]);
            assert.equal(f.localResult.textContent, messages[value][reason]);
        }
        await f.playPause.onclick();
        await f.muteTab.onclick();
        assert.equal(f.localResult.textContent, messages[f.locale.value][reason]);
        f.elements.splice(0, f.elements.length, f.media);
        delete f.media.remote;
        f.event("playing");
        await pause();
        assert.equal(f.playPause.disabled, false);
        assert.equal(f.playPause["data-action"], "pause");
        assert.equal(f.localResult.textContent, messages[f.locale.value].localHint);
    }
    assert.deepEqual(f.calls, [true, false, true]);
});

test("in-page navigation rechecks the original document and ignores queued clicks and stale replies", async () => {
    const f = await localPlayer(undefined, true);
    const pending = f.playPause.onclick();
    const update = f.browser.tabs.onUpdated;
    f.current.url += "#new-private-fragment";
    f.media.paused = true;
    update.fire(1, { url: f.current.url }, f.current);
    f.current.url += "-later";
    update.fire(1, { url: f.current.url }, f.current);
    f.port.onMessage.fire({ revision: 1, action: "pause" });
    assert.equal(f.local.hidden, false);
    assert.equal(f.local.ariaBusy, "true");
    await f.muteTab.onclick();
    await pending;
    await pause();
    assert.deepEqual(f.calls, []);
    assert.equal(f.local.hidden, false);
    assert.equal(f.local.ariaBusy, "false");
    assert.equal(f.playPauseLabel.textContent, "play");
    assert.doesNotMatch(JSON.stringify(f.sent), /private/);
    await f.playPause.onclick();
    await f.muteTab.onclick();
    assert.deepEqual(f.calls, ["play", true]);
    assert.equal(f.pin.textContent, "pin");
});

test("a history change reported as loading can recover only on the original live document", async () => {
    for (const change of ["history", "replacement", "cross-origin"]) {
        const f = await localPlayer(undefined, true);
        f.current.url = change === "cross-origin" ? "https://elsewhere.test/" : f.current.url + "#fragment";
        f.browser.tabs.onUpdated.fire(1, { status: "loading", url: f.current.url }, f.current);
        await f.playPause.onclick();
        assert.deepEqual(f.calls, []);
        if (change === "replacement") f.page.window.dispatchEvent(new Event("pagehide"));
        f.browser.tabs.onUpdated.fire(1, { status: "complete" }, f.current);
        await pause();
        await f.playPause.onclick();
        await f.muteTab.onclick();
        assert.deepEqual(f.calls, change === "history" ? ["pause", true] : []);
    }
});

test("a late playing event clears a stale unconfirmed notice without retrying", async () => {
    const f = await localPlayer(undefined, true);
    f.media.paused = true;
    f.event("pause");
    await pause();
    f.media.play = () => {
        f.calls.push("play");
        f.media.paused = false;
        f.event("play");
        return new Promise(() => {});
    };
    f.page.setTimeout = callback => callback();
    await f.playPause.onclick();
    assert.equal(f.localResult.textContent, "localFailed");
    f.event("playing");
    await pause();
    assert.equal(f.localResult.textContent, "localHint");
    assert.equal(f.playPauseLabel.textContent, "pause");
    assert.deepEqual(f.calls, ["play"]);
});

test("page exit, navigation and popup disconnect all stop the playback listener", async () => {
    for (const close of [f => f.page.window.dispatchEvent(new Event("pagehide")),
        f => f.browser.tabs.onUpdated.fire(1, { status: "loading" }), f => f.port.disconnect()]) {
        const f = await localPlayer(undefined, true);
        close(f);
        f.media.paused = true;
        f.event("pause");
        await pause();
        assert.deepEqual(f.sent, ["pause"]);
    }
});

test("closing during injection cannot attach a late playback observer", async () => {
    let finish;
    let attempts = 0;
    let connections = 0;
    const pending = new Promise(resolve => { finish = resolve; });
    await openPopup(undefined, undefined, "en", {}, "", (browser, window) => {
        browser.tabs.connect = () => { connections++; };
        browser.scripting = { executeScript() {
            attempts++;
            window.dispatchEvent(new Event("pagehide"));
            return pending;
        } };
    });
    finish([{ result: "ready" }]);
    await pause();
    assert.equal(attempts, 1);
    assert.equal(connections, 0);
});

test("active-tab controls need no desktop, pin, persistent grant or metadata", async () => {
    const { local, playPause, muteTab, muteTabLabel, localResult, allow, pin, calls, runtime } = await localPlayer();
    runtime.onMessage.fire({ type: "selection", error: "missing" });
    assert.ok(!local.hidden && !allow.checked);
    await playPause.onclick();
    assert.equal(localResult.textContent, "paused");
    await playPause.onclick();
    assert.equal(localResult.textContent, "played");
    await muteTab.onclick();
    assert.equal(muteTabLabel.textContent, "unmuteTab");
    await muteTab.onclick();
    assert.equal(muteTabLabel.textContent, "muteTab");
    assert.equal(pin.textContent, "pin");
    assert.deepEqual(calls, ["pause", "play", true, false]);
});

test("custom and remote transports get only the browser tab mute action", async () => {
    for (const host of ["open.spotify.com", "soundcloud.com", "www.nts.live", "www.worldwidefm.net"]) {
        const { playPause, muteTab, calls, sent } = await localPlayer("https://" + host, true);
        assert.deepEqual(sent, []);
        assert.ok(playPause.hidden);
        await playPause.onclick();
        await muteTab.onclick();
        assert.deepEqual(calls, [true]);
    }
});

test("multiple players explain why playback stayed unchanged without disabling tab mute", async () => {
    const f = await localPlayer();
    f.elements.push(new f.page.HTMLMediaElement());
    await f.playPause.onclick();
    assert.equal(f.localResult.textContent, "localMultiple");
    assert.deepEqual(f.calls, []);
    await f.muteTab.onclick();
    assert.deepEqual(f.calls, [true]);
});

test("local player directs the user to the site for unsupported sources or autoplay denial", async () => {
    for (const change of [
        f => f.media.remote = { state: "connected" },
        f => f.media.srcObject = {},
        f => f.media.muted = f.media.loop = true,
        f => f.page.document.querySelector = () => ({}),
        f => {
            f.media.paused = true;
            f.media.play = async () => { throw new DOMException("Denied", "NotAllowedError"); };
        }
    ]) {
        const f = await localPlayer();
        change(f);
        await f.playPause.onclick();
        assert.deepEqual(f.calls, []);
        assert.equal(f.localResult.textContent, "localSite");
    }
});

test("local player rejects inactive and replaced documents", async () => {
    for (const change of [
        f => f.page.location = new URL("https://other.example"),
        f => f.page.performance.timeOrigin = Date.now() + 10000,
        f => f.page.document.hidden = true,
        f => f.page.window.top = {},
        f => f.current.incognito = true,
        f => f.current.active = false,
        f => f.current.pendingUrl = "https://other.example",
        f => f.current.url += "#another"
    ]) {
        const f = await localPlayer();
        change(f);
        await f.playPause.onclick();
        assert.deepEqual(f.calls, []);
        assert.equal(f.localResult.textContent, "localFailed");
    }
});

test("a stalled play promise or replaced source cannot confirm local playback", async () => {
    const f = await localPlayer();
    f.media.paused = true;
    f.media.play = () => { f.media.paused = false; return new Promise(() => {}); };
    f.page.setTimeout = callback => callback();
    await f.playPause.onclick();
    assert.equal(f.localResult.textContent, "localFailed");
    f.media.pause = () => { f.media.paused = true; f.media.currentSrc = "replaced"; };
    await f.playPause.onclick();
    assert.equal(f.localResult.textContent, "localFailed");
});

test("local actions respect navigation, confirmation failures and concurrent mute changes", async () => {
    const f = await localPlayer();
    f.media.paused = true;
    f.media.play = async () => { f.calls.push("play"); throw new Error("autoplay denied"); };
    await Promise.all([f.playPause.onclick(), f.playPause.onclick()]);
    assert.deepEqual(f.calls, ["play"]);
    assert.equal(f.localResult.textContent, "localFailed");
    f.current.mutedInfo.muted = true;
    await f.muteTab.onclick();
    assert.equal(f.muteTabLabel.textContent, "unmuteTab");
    f.browser.tabs.onUpdated.fire(1, { mutedInfo: { muted: false } });
    assert.equal(f.muteTabLabel.textContent, "muteTab");
    f.browser.tabs.onUpdated.fire(1, { status: "loading" });
    await f.muteTab.onclick();
    await f.playPause.onclick();
    assert.ok(f.local.hidden);
    assert.deepEqual(f.calls, ["play"]);
});
