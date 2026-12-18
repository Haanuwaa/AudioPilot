"use strict";
const api = globalThis.browser ?? chrome;
const el = id => document.getElementById(id);
const text = key => api.i18n.getMessage(key);
const pin = el("pin");
const allow = el("allow");
const sites = el("sites");
const list = el("siteList");
let busy = false;
let currentPattern;
let refreshStatus;
let siteRevision = 0;
let currentStatus;
let pinned = false;
document.documentElement.lang = api.i18n.getUILanguage();
for (const key of ["pin", "remember", "privacy", "manage"]) el(key).textContent = text(key);

for (const key of ["ready", "pinned", "offline", "missing", "timeout", "limit", "unavailable", "automatic", "consent"]) {
    const sample = document.createElement("span");
    sample.textContent = text(key);
    el("feedback").append(sample);
}

function show(status) {
    const message = allow.checked && status === "ready" && !allow.indeterminate ? "automatic" : status;
    if (message === currentStatus) return;
    currentStatus = message;
    el("status").textContent = text(message);
    if (status !== "timeout") pinned = status === "pinned";
    pin.textContent = text(pinned ? "unpin" : "pin");
    pin.disabled = status === "unavailable" || status === "consent";
    if (currentPattern && !allow.indeterminate) allow.disabled = (status === "consent" || status === "unavailable") && !allow.checked;
}

// Read only exact, per-site permissions. Never expand a wildcard into a list
// of visited hosts, or request access just to display this panel.
async function readSites(removed) {
    const revision = ++siteRevision;
    let origins;
    try {
        origins = (await api.permissions.getAll()).origins ?? [];
    } catch {
        if (revision !== siteRevision) return;
        list.replaceChildren();
        el("siteNotice").textContent = text("siteError");
        if (removed === currentPattern && currentPattern) {
            allow.indeterminate = true;
            allow.disabled = true;
        }
        return;
    }
    if (revision !== siteRevision) return;
    if (currentPattern) {
        allow.checked = origins.includes(currentPattern);
        if (allow.indeterminate) {
            allow.indeterminate = false;
            allow.disabled = pin.disabled && !allow.checked;
        }
    }
    if (!sites.open) return;
    const grants = origins.filter(p => /^https?:\/\/[a-z0-9-]+(?:\.[a-z0-9-]+)*\/\*$/.test(p)).sort();
    el("siteNotice").textContent = grants.includes(removed) ? text("siteError") : grants.length ? "" : text("empty");
    const rows = grants.map(pattern => {
        const row = document.createElement("div");
        const name = document.createElement("span");
        name.dir = "ltr";
        name.textContent = pattern.slice(0, -2);
        const revoke = document.createElement("button");
        revoke.type = "button";
        revoke.textContent = text("revoke");
        revoke.setAttribute("aria-label", revoke.textContent + " " + name.textContent);
        revoke.onclick = async () => {
            if (busy) return;
            busy = true;
            try {
                try { await api.permissions.remove({ origins: [pattern] }); }
                catch { /* Recheck the browser's actual permission below. */ }
                await readSites(pattern);
            } finally {
                busy = false;
            }
            if (sites.open) el("manage").focus();
            await refreshStatus?.();
        };
        row.append(name, revoke);
        return row;
    });
    list.replaceChildren(...rows);
}

sites.ontoggle = () => {
    if (sites.open) return readSites();
    list.replaceChildren();
    el("siteNotice").textContent = "";
};

async function start() {
    const [tab] = await api.tabs.query({ active: true, currentWindow: true });
    if (!tab?.url || tab.incognito) return show("unavailable");
    const { origin, protocol, hostname } = new URL(tab.url);
    if (!["https:", "http:"].includes(protocol) || !/^[a-z0-9-]+(\.[a-z0-9-]+)*$/.test(hostname)) return show("unavailable");
    const pattern = protocol + "//" + hostname + "/*";
    const grants = { origins: [pattern] };
    const granted = async () => (await api.permissions.getAll()).origins?.includes(pattern) || false;
    const send = action => api.runtime.sendMessage({ action, tabId: tab.id, origin });
    // Match the grant's protocol and hostname, without displaying a path or query.
    el("site").textContent = pattern.slice(0, -2);
    allow.checked = await granted();
    currentPattern = pattern;
    // Keep the controls focused and visually stable while the browser or
    // desktop responds. A pin may arrive as both a broadcast and a reply.
    let selection;
    api.runtime.onMessage.addListener(message => {
        if (message?.type !== "selection") return;
        const next = message.error ?? (message.tabId === tab.id ? "pinned" : "ready");
        if (busy) selection = next;
        else if (!pin.disabled && (currentStatus !== "limit" || next === "pinned")) show(next);
    });

    async function update(action) {
        if (busy) return;
        busy = true;
        el("controls").ariaBusy = "true";
        selection = undefined;
        let result;
        try {
            result = await action();
        } catch {
            result = "offline";
        } finally {
            busy = false;
            show(result === "ready" || result === "pinned" ? selection ?? result : result);
            el("controls").ariaBusy = "false";
        }
    }

    refreshStatus = () => update(() => send("check"));
    // Site access can also change in the browser's own permissions UI.
    const accessChanged = async () => {
        if (busy) return;
        await readSites();
        await refreshStatus();
    };
    api.permissions.onAdded?.addListener(accessChanged);
    api.permissions.onRemoved?.addListener(accessChanged);
    await refreshStatus();
    pin.onclick = () => update(() => send(pinned ? "unpin" : "pin"));
    // Cancel the native checkbox toggle before a second change can fire.
    allow.onclick = event => { if (busy) event.preventDefault(); };
    allow.onchange = () => update(async () => {
        try {
            if (allow.checked) await api.permissions.request(grants);
            else await api.permissions.remove(grants);
        } catch { /* A denied permission can reject instead of returning false. */ }
        try {
            allow.checked = await granted();
            if (sites.open) await readSites();
        } catch {
            allow.indeterminate = true;
            allow.disabled = true;
            return "unavailable";
        }
        return send("check");
    });
}

start().catch(() => show("unavailable"));
