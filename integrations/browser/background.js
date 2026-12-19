"use strict";

if (typeof importScripts === "function") importScripts("media.js");
const api = globalThis.browser ?? chrome;
const tabs = new Map();
const approved = new Set();
const documentLimit = 32;
let host;
let connectionError;
let timer;
let heartbeat;
let reconnect;
const retryAlarm = "retry-companion";
let overflow;
let rescan;
let retryDelay = 5000;
let currentPin;
let pendingSelection;
let selecting;
const gecko = typeof api.runtime.getBrowserInfo === "function";
const requiredData = ["browsingActivity", "websiteContent", "websiteActivity"];
let canShare = !gecko;
let browserName = gecko ? "" : navigator.userAgent.includes("Edg/") ? "Edge" : "Chrome";

function page(url) {
    try {
        const { protocol, origin, hostname } = new URL(url);
        if ((protocol === "https:" || protocol === "http:") && hostname.length <= 253 &&
            hostname.split(".").every(label => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(label))) {
            return { origin, site: hostname, pattern: protocol + "//" + hostname + "/*" };
        }
    } catch { /* No access to the URL. */ }
    return null;
}

function snapshot(pin) {
    const records = [];
    for (const item of tabs.values()) {
        if (item.state) records.push({ id: item.id, site: item.site, ...item.state, audible: item.audible, muted: item.muted });
    }
    const message = { type: "state", browser: browserName, tabs: records };
    if (pin !== undefined) message.pin = pin;
    if (pin === "") message.expected = currentPin;
    return message;
}

function flush(pin, reply) {
    clearTimeout(timer);
    clearTimeout(heartbeat);
    timer = undefined;
    if (!host) return;
    const state = snapshot(pin);
    host.postMessage(state);
    // A late request can race the scheduled empty snapshot. Reply before
    // closing the idle port, even when this flush consumed the shutdown timer.
    if (reply) host.postMessage(reply);
    if (state.tabs.some(tab => tab.audible && !tab.muted)) heartbeat = setTimeout(flush, 15000);
    if (!tabs.size) {
        host.disconnect();
        host = undefined;
    }
}

function changed() {
    if (!host && tabs.size && !reconnect) connect();
    if (host && !timer) timer = setTimeout(flush, 100);
}

function remove(item) {
    if (tabs.get(item.tabId) !== item) return;
    tabs.delete(item.tabId);
    if (item.state && overflow && !rescan) {
        rescan = setTimeout(() => {
            rescan = undefined;
            if (tabs.size < documentLimit && approved.size) void refresh();
        }, 500);
    }
    if (!tabs.size) cancelRetry();
    clearTimeout(item.expiry);
    if (item.id === currentPin) currentPin = undefined;
    if (item.id === pendingSelection?.id) pendingSelection.finish("unavailable");
    item.port?.disconnect();
    item.ready(false);
    // Losing the document while a command is in flight is not a negative
    // acknowledgement. Let the host classify the missing reply as unconfirmed.
    item.finish?.();
    changed();
}

function releaseVolume(item) {
    if (!item.volumeRequested) return;
    item.volumeRequested = false;
    try { item.port.postMessage({ action: "restoreVolume" }); } catch { /* Document already gone. */ }
}

function selected(id) {
    if (typeof id !== "string") return;
    let selectedTab;
    for (const item of tabs.values()) {
        if (item.id === id && item.state) selectedTab = item;
    }
    // A previous document can disappear while a notification is in flight.
    if (id && !selectedTab) return;
    const previous = currentPin;
    currentPin = id || undefined;
    if (pendingSelection?.id === id) pendingSelection.finish(id ? "pinned" : "ready");
    else if (pendingSelection?.id === "" && previous !== currentPin) pendingSelection.finish("ready");
    if (previous === currentPin) return;
    for (const item of tabs.values()) {
        if (item.id !== previous) continue;
        releaseVolume(item);
        if (item.id !== pendingSelection?.id && !approved.has(item.pattern)) remove(item);
    }
    // Keep a popup that is already open in sync with changes from the desktop.
    api.runtime.sendMessage({ type: "selection", tabId: selectedTab?.tabId }).catch(() => {});
}

function requestSelection(id) {
    if (!host) return connectionError ?? "offline";
    const previous = pendingSelection;
    previous?.finish("unavailable");
    if (previous?.id && previous.id !== id && previous.id !== currentPin) {
        for (const item of tabs.values()) {
            if (item.id === previous.id && !approved.has(item.pattern)) remove(item);
        }
    }
    return new Promise(resolve => {
        const expiry = setTimeout(() => {
            pendingSelection.finish("timeout");
            for (const item of tabs.values()) {
                if (item.id === id && item.id !== currentPin && !approved.has(item.pattern)) remove(item);
            }
        }, 3200);
        pendingSelection = { id, finish(status) {
            clearTimeout(expiry);
            pendingSelection = undefined;
            resolve(status);
        } };
        flush(id);
    });
}

function result(connection, request, ok) {
    if (host !== connection) return;
    flush(undefined, { type: "result", request, ok });
}

async function dispatch(connection, command) {
    if (host !== connection) return;
    if (command?.type === "pin") return selected(command.id);
    if (command?.type !== "command" || typeof command.request !== "string") return;
    const item = Array.from(tabs.values()).find(entry => entry.id === command.id);
    const reject = () => result(connection, command.request, false);
    // A busy browser can deliver a command after the desktop already gave up.
    const { expiresAt } = command;
    if (!item?.state || item.finish || !Number.isSafeInteger(expiresAt) || Date.now() >= expiresAt) return reject();
    item.request = command.request;
    const timeout = setTimeout(() => {
        // A missed read cannot apply anything later. Keep the document and
        // ignore its late reply, even when the next request is already active.
        if (command.action === "status") return item.finish?.(false);
        // A hung playback promise must never unblock a second toggle against a stale document.
        remove(item);
    }, 1750);
    item.finish = ok => {
        clearTimeout(timeout);
        item.finish = undefined;
        item.request = undefined;
        if (typeof ok === "boolean") result(connection, command.request, ok);
    };
    try {
        if (command.action === "mute" || command.action === "unmute") {
            const tab = await api.tabs.get(item.tabId);
            if (connection !== host || Date.now() >= expiresAt || tab.incognito || tab.status !== "complete" ||
                page(tab.url)?.origin !== item.origin || tabs.get(item.tabId) !== item) {
                item.finish?.(false);
                return;
            }
            const muted = command.action === "mute";
            const updated = await api.tabs.update(item.tabId, { muted });
            item.muted = !!updated.mutedInfo?.muted;
            item.finish?.(item.muted === muted);
        } else {
            if (command.action === "volume") item.volumeRequested = true;
            item.port.postMessage({ request: command.request, action: command.action, value: command.value, expiresAt });
        }
    } catch { item.finish?.(false); }
}

function cancelRetry() {
    if (reconnect === retryAlarm) void api.alarms.clear(retryAlarm);
    else if (typeof reconnect === "number") clearTimeout(reconnect);
    reconnect = undefined;
}

// A Chromium service worker may be suspended before a long setTimeout fires.
// Startup also reconciles permitted tabs if the worker was unloaded.
api.alarms.onAlarm.addListener(alarm => {
    if (alarm.name === retryAlarm && !host) connect();
});

function connect() {
    cancelRetry();
    if (host || !tabs.size) return;
    let connection;
    try {
        connection = api.runtime.connectNative("com.audiopilot.browser");
    } catch {
        disconnected("offline");
        return;
    }
    host = connection;
    connectionError = undefined;
    connection.onMessage.addListener(command => dispatch(connection, command));
    connection.onDisconnect.addListener(() => {
        // Native error text may include local paths. Send only a fixed status.
        const error = api.runtime.lastError ?? connection.error;
        if (host !== connection) return;
        disconnected(/host not found|no such native application/i.test(error?.message) ? "missing" : "offline");
    });
    function disconnected(reason) {
        connectionError = reason;
        host = currentPin = undefined;
        pendingSelection?.finish(reason);
        api.runtime.sendMessage({ type: "selection", error: reason }).catch(() => {});
        clearTimeout(heartbeat);
        // A temporary pin is scoped to this desktop connection. Never replay it.
        reconnect = true;
        for (const item of tabs.values()) {
            releaseVolume(item);
            if (!approved.has(item.pattern)) remove(item);
        }
        reconnect = undefined;
        if (tabs.size) {
            if (retryDelay < 30000) reconnect = setTimeout(connect, retryDelay);
            else {
                reconnect = retryAlarm;
                api.alarms.create(retryAlarm, { delayInMinutes: retryDelay / 60000 });
            }
            retryDelay = Math.min(60000, 2 * retryDelay);
        }
    }
    setTimeout(() => {
        if (host === connection) retryDelay = 5000;
    }, 750);
    flush();
}

api.runtime.onConnect.addListener(port => {
    const tab = port.sender?.tab;
    const item = tabs.get(tab?.id);
    if (!item || tab.incognito || item.id !== port.name || item.port || port.sender.frameId !== 0 ||
        page(port.sender.url)?.origin !== item.origin) return port.disconnect();
    item.port = port;
    port.onDisconnect.addListener(() => remove(item));
    port.onMessage.addListener(({ state, request, ok }) => {
        if (tabs.get(item.tabId) !== item) return;
        if (request !== undefined && request !== item.request) return;
        item.state = state;
        clearTimeout(item.expiry);
        item.ready(true);
        changed();
        if (request !== undefined && request === item.request) item.finish?.(!!ok);
    });
});

async function attach(tab) {
    const info = page(tab.url);
    if (!canShare || !info || tab.incognito || tab.discarded || tab.id < 0) return false;
    const prior = tabs.get(tab.id);
    if (prior) return prior.origin === info.origin && await prior.attached;
    if (tabs.size >= documentLimit) {
        overflow = true;
        return false;
    }
    const item = { ...info, automatic: approved.has(info.pattern), id: crypto.randomUUID(), tabId: tab.id, audible: !!tab.audible, muted: !!tab.mutedInfo?.muted };
    item.attached = new Promise(resolve => { item.ready = resolve; });
    item.expiry = setTimeout(() => remove(item), 3000);
    tabs.set(tab.id, item);
    try {
        const results = await api.scripting.executeScript({
            target: { tabId: tab.id }, func: monitorDocument, args: [info.origin, item.id]
        });
        if (!results?.[0]?.result) remove(item);
    } catch { remove(item); }
    return item.attached;
}

let revision = 0;
async function refresh() {
    const token = ++revision;
    // Ignore wildcard grants from browser settings. Only explicit sites participate.
    const permissions = await api.permissions.getAll();
    if (token !== revision) return;
    const grants = permissions.origins ?? [];
    approved.clear();
    if (gecko) {
        const data = permissions.data_collection ?? [];
        canShare = requiredData.every(type => data.includes(type));
        if (!canShare) {
            for (const item of tabs.values()) remove(item);
            return;
        }
        // Only use the product name to distinguish tabs. Controls work without it.
        let label = "";
        if (data.includes("technicalAndInteraction")) {
            const info = await api.runtime.getBrowserInfo().catch(() => null);
            if (token !== revision) return;
            if (info) label = /floorp/i.test(info.name) ? "Floorp" : "Firefox";
        }
        if (label !== browserName) {
            browserName = label;
            changed();
        }
    }
    for (const pattern of grants) {
        if (page(pattern)?.pattern === pattern) approved.add(pattern);
    }
    overflow = false;
    for (const item of tabs.values()) {
        if (approved.has(item.pattern)) item.automatic = true;
        else if (item.automatic) remove(item);
    }
    if (approved.size) {
        const matches = await api.tabs.query({ url: Array.from(approved) });
        for (const tab of matches) {
            if (token !== revision) return;
            if (tabs.has(tab.id) || tab.status !== "complete" || !approved.has(page(tab.url)?.pattern)) continue;
            if (tabs.size >= documentLimit) {
                overflow = true;
                return;
            }
            void attach(tab);
        }
    }
}

api.permissions.onAdded.addListener(() => void refresh());
api.permissions.onRemoved.addListener(change => {
    if (gecko && change.data_collection?.some(type => requiredData.includes(type))) {
        canShare = false;
        approved.clear();
        for (const item of tabs.values()) remove(item);
    }
    if (gecko && change.data_collection?.includes("technicalAndInteraction")) {
        browserName = "";
        changed();
    }
    for (const pattern of change.origins ?? []) approved.delete(pattern);
    for (const item of tabs.values()) {
        if (change.origins?.includes(item.pattern)) remove(item);
    }
    void refresh();
});
api.tabs.onRemoved.addListener(id => {
    const item = tabs.get(id);
    if (item) remove(item);
});
api.tabs.onUpdated.addListener((id, change, tab) => {
    const item = tabs.get(id);
    if (item) {
        if (tab.incognito || tab.discarded ||
            ((change.status || change.url) && page(tab.url)?.origin !== item.origin)) {
            return remove(item);
        }
        if (change.audible !== undefined || change.mutedInfo !== undefined) {
            item.audible = !!tab.audible;
            item.muted = !!tab.mutedInfo?.muted;
            changed();
        }
    } else if ((change.status === "complete" || (change.audible && tab.status === "complete")) &&
        approved.size && approved.has(page(tab.url)?.pattern)) {
        void attach(tab);
    }
});

async function popup({ action, tabId, origin }) {
    if (!canShare) {
        await startup;
        if (!canShare) return "consent";
    }
    const attempt = { tabId };
    if (action === "pin" || action === "unpin") selecting = attempt;
    const tab = await api.tabs.get(tabId);
    const info = page(tab.url);
    if (!info || tab.incognito || !tab.active || info.origin !== origin) return "unavailable";
    const item = tabs.get(tabId);
    if (!item && tabs.size >= documentLimit && action !== "unpin") return "limit";
    if (action === "check") {
        if (item && item.id === currentPin) return "pinned";
        return item && !host && connectionError ? connectionError : "ready";
    }
    if (selecting !== attempt) return "unavailable";
    if (action === "unpin" && item && item.id === currentPin) return requestSelection("");
    if (action !== "pin") return "unavailable";
    const attaching = attach(tab);
    const target = tabs.get(tabId);
    if (!await attaching) return "unavailable";
    if (selecting !== attempt) {
        if (target && selecting.tabId !== tabId && target.id !== currentPin && !approved.has(target.pattern)) remove(target);
        return "unavailable";
    }
    if (!host && connectionError && tabs.get(tabId) !== target) return connectionError;
    connect();
    if (!host) return connectionError ?? "offline";
    const selected = tabs.get(tabId);
    if (selected !== target || !selected?.state || selected.origin !== origin) return "unavailable";
    return requestSelection(selected.id);
}

api.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.url !== api.runtime.getURL("popup.html")) return false;
    popup(message).then(respond, () => respond("unavailable"));
    return true;
});
// During browser startup a restored tab may already be complete by the time
// listeners run, yet absent from the first permitted query. Reconcile once.
const startup = refresh().then(() => {
    if (approved.size) setTimeout(() => void refresh(), 1500);
});
