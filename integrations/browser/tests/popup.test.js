"use strict";

const { test } = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const { source, grant, pause, Signal } = require("./fixtures");

async function openPopup(url = "https://music.example.com/player", getAll = async () => ({ origins: [] })) {
    const elements = {};
    const onMessage = new Signal();
    const runtime = { onMessage, sendMessage: async () => "ready" };
    const permissions = { getAll, onAdded: new Signal(), onRemoved: new Signal() };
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
    Object.defineProperty(document.getElementById("pin"), "textContent", {
        get: () => elements.pinLabel.textContent
    });
    const browser = {
        i18n: { getMessage: key => key, getUILanguage: () => "en" },
        tabs: { query: async () => [{ id: 1, url }] },
        runtime, permissions
    };
    vm.runInNewContext(source("popup.js"), { document, browser, URL });
    await pause();
    return { ...elements, siteNotice: document.getElementById("siteNotice"), permissions, runtime, onMessage, document };
}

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
    const { sites, allow, pin, permissions, status } = await openPopup(undefined, async () => { throw new Error("denied"); });
    assert.equal(status.textContent, "siteError");
    assert.ok(pin.disabled && allow.indeterminate && allow.disabled);
    permissions.getAll = async () => ({ origins: [grant] });
    sites.open = true;
    await sites.ontoggle();
    assert.ok(!pin.disabled && allow.checked && !allow.indeterminate && !allow.disabled);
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
