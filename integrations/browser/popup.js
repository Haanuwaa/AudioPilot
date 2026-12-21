"use strict";
const api = globalThis.browser ?? chrome;
const el = id => document.getElementById(id);
const text = key => api.i18n.getMessage(key);
const pin = el("pin");
const allow = el("allow");
const sites = el("sites");
const list = el("siteList");
let busy = false;
let accessPending = false;
let currentPattern;
let refreshStatus;
let siteRevision = 0;
let currentStatus;
let currentMessage;
let pinned = false;
let siteGranted = false;
let revoked = false;
document.documentElement.lang = api.i18n.getUILanguage();
el("pinLabel").textContent = text("pin");
for (const key of ["remember", "privacy", "manage"]) el(key).textContent = text(key);

for (const key of ["ready", "pinned", "limited", "offline", "missing", "timeout", "limit", "unavailable",
    "automatic", "pinnedAutomatic", "limitedAutomatic", "revoked", "consent", "siteError"]) {
    const sample = document.createElement("span");
    sample.textContent = text(key);
    el("feedback").append(sample);
}

const isPinned = status => status === "pinned" || status === "limited";

// The checkbox toggles before the browser confirms a grant. Only a verified
// transition can distinguish losing URL access from opening a restricted page.
function setAccess(granted) {
    if (granted) revoked = false;
    else if (siteGranted) revoked = true;
    siteGranted = allow.checked = granted;
    allow.indeterminate = false;
}

function show(status) {
    currentStatus = status;
    let message = status;
    if (allow.indeterminate) {
        if (status === "ready" || isPinned(status) || status === "unavailable") message = "siteError";
    } else {
        if (revoked && status === "unavailable") message = "revoked";
        if (siteGranted && status === "ready") message = "automatic";
        if (siteGranted && isPinned(status)) message = status + "Automatic";
    }
    if (message !== currentMessage) {
        currentMessage = message;
        el("status").textContent = text(message);
    }
    const focused = document.activeElement;
    if (status !== "timeout" && pinned !== isPinned(status)) {
        pinned = isPinned(status);
        el("pinLabel").textContent = text(pinned ? "unpin" : "pin");
        pin.setAttribute("data-pinned", String(pinned));
    }
    const unavailable = status === "unavailable" || status === "consent";
    pin.disabled = unavailable || (allow.indeterminate && !pinned);
    allow.disabled = !currentPattern || allow.indeterminate || (unavailable && !siteGranted);
    if ((focused === pin || focused === allow) && focused.disabled) el("manage").focus();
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
        if (currentPattern) allow.indeterminate = true;
        return;
    }
    if (revision !== siteRevision) return;
    if (currentPattern) setAccess(origins.includes(currentPattern));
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
                accessPending = false;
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

sites.ontoggle = async () => {
    if (sites.open) {
        await readSites();
        if (!busy && currentStatus) show(currentStatus);
        return;
    }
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
    const send = action => api.runtime.sendMessage({ action, tabId: tab.id, origin });
    // Match the grant's protocol and hostname, without displaying a path or query.
    el("site").textContent = pattern.slice(0, -2);
    currentPattern = pattern;
    // Keep the controls focused and visually stable while the browser or
    // desktop responds. A pin may arrive as both a broadcast and a reply.
    let selection;
    api.runtime.onMessage.addListener(message => {
        if (message?.type !== "selection") return;
        const next = message.error ?? (message.tabId === tab.id ? message.status ?? "pinned" : "ready");
        if (busy) selection = next;
        else if (!pin.disabled && (currentStatus !== "limit" || isPinned(next))) show(next);
    });

    async function update(action) {
        if (busy) return;
        busy = true;
        el("controls").ariaBusy = "true";
        selection = undefined;
        let result;
        try {
            result = await action().catch(() => "offline");
            // Coalesce notifications without repeating a user action or
            // hiding an unconfirmed command behind a successful check.
            while (accessPending) {
                accessPending = false;
                await readSites();
                // Revoking access can also cancel a pending attachment.
                if (result === "ready" || result === "unavailable" || isPinned(result)) {
                    selection = undefined;
                    result = await send("check");
                }
            }
        } catch {
            result = "offline";
        } finally {
            busy = false;
            show(result === "ready" || isPinned(result) ? selection ?? result : result);
            el("controls").ariaBusy = "false";
        }
    }

    refreshStatus = () => update(() => send("check"));
    // Site access can also change in the browser's own permissions UI.
    const accessChanged = () => {
        if (busy) {
            accessPending = true;
            return;
        }
        return update(async () => {
            await readSites();
            return send("check");
        });
    };
    api.permissions.onAdded?.addListener(accessChanged);
    api.permissions.onRemoved?.addListener(accessChanged);
    await accessChanged();
    pin.onclick = () => update(() => send(pinned ? "unpin" : "pin"));
    // Cancel the native checkbox toggle before a second change can fire.
    allow.onclick = event => { if (busy) event.preventDefault(); };
    allow.onchange = () => update(async () => {
        try {
            if (allow.checked) await api.permissions.request(grants);
            else await api.permissions.remove(grants);
        } catch { /* A denied permission can reject instead of returning false. */ }
        accessPending = false;
        await readSites();
        if (allow.indeterminate) return "unavailable";
        return send("check");
    });
}

start().catch(() => show("unavailable"));
