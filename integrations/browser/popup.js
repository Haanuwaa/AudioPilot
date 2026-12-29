"use strict";
const api = globalThis.browser ?? chrome;
const el = id => document.getElementById(id);
let catalog;
const text = key => catalog?.[key]?.message ?? api.i18n.getMessage(key);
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
const locale = el("locale");
const appearance = el("appearance");
const languages = new Map(Array.from(locale.options, option => [option.value, option.lang]));
let siteNotice;
let shortcut;
let languageRevision = 0;
let saveRevision = 0;
const samples = new Map();
const local = el("local");
const playPause = el("playPause");
const muteTab = el("muteTab");
let localMessage = "localHint";
let playbackAction = "playPause";
let tabMuted;
let navigated = false;
const playerNotices = ["localNone", "localMultiple", "localSite"];

for (const key of ["ready", "pinned", "limited", "offline", "missing", "timeout", "limit", "unavailable",
    "automatic", "pinnedAutomatic", "limitedAutomatic", "revoked", "consent", "siteError"]) {
    const sample = document.createElement("span");
    samples.set(key, sample);
    el("feedback").append(sample);
}
for (const key of ["localHint", "localFailed", "played", "paused", ...playerNotices]) {
    const sample = document.createElement("span");
    samples.set(key, sample);
    el("localFeedback").append(sample);
}

function translate() {
    const lang = languages.get(locale.value || api.i18n.getMessage("popupLocale")) || "en";
    document.documentElement.lang = lang;
    document.documentElement.dir = lang === "ar" ? "rtl" : "ltr";
    for (const key of ["remember", "privacy", "manage", "settings", "theme", "system", "light", "dark",
        "language", "automaticLanguage", "shortcut", "troubleshoot", "helpText", "guide", "policy"]) {
        el(key).textContent = text(key);
    }
    for (const [id, key] of [["info", "settings"], ["back", "back"]]) {
        el(id).title = text(key);
        el(id).setAttribute("aria-label", text(key));
    }
    const base = "https://haanuwaa.github.io/AudioPilot/" + (lang === "en" ? "" : lang + "/");
    el("guide").href = base + "browser.html";
    el("policy").href = base + "browser-privacy.html";
    el("pinLabel").textContent = text(pinned ? "unpin" : "pin");
    local.setAttribute("aria-label", text("localHint"));
    el("playSize").textContent = text("playPause");
    el("muteSize").textContent = text("muteTab");
    el("unmuteSize").textContent = text("unmuteTab");
    el("localResult").textContent = text(localMessage);
    setPlayback(playbackAction);
    setMuted(tabMuted);
    if (currentMessage) el("status").textContent = text(currentMessage);
    if (siteNotice) el("siteNotice").textContent = text(siteNotice);
    if (shortcut === "") el("keys").textContent = text("unassigned");
    if (el("saveError").textContent) el("saveError").textContent = text("saveError");
    for (const [key, sample] of samples) sample.textContent = text(key);
    for (const row of list.children) labelRevoke(row.children[1], row.children[0]);
}

async function applyLanguage(value) {
    const revision = ++languageRevision;
    let messages;
    // Only packaged option values may select a resource. Browser default uses native i18n.
    if (value && languages.has(value)) {
        try {
            const response = await fetch(api.runtime.getURL("_locales/" + value + "/messages.json"));
            messages = await response.json();
            if (messages.popupLocale.message !== value) throw new Error();
        } catch {
            if (revision === languageRevision) locale.value = catalog?.popupLocale.message ?? "";
            return false;
        }
    }
    if (revision !== languageRevision) return false;
    catalog = messages;
    locale.value = messages ? value : "";
    translate();
    return true;
}

async function savePreferences() {
    const revision = ++saveRevision;
    try {
        await api.storage.local.set({ popupTheme: appearance.value, popupLanguage: catalog?.popupLocale.message ?? "" });
        if (revision === saveRevision) el("saveError").textContent = "";
    } catch {
        if (revision === saveRevision) el("saveError").textContent = text("saveError");
    }
}

function showPreferences(open) {
    el("preferences").hidden = !open;
    el("brand").hidden = el("controls").hidden = open;
    el("info").setAttribute("aria-expanded", String(open));
    el(open ? "back" : "info").focus();
}

async function setupPreferences() {
    el("version").textContent = api.runtime.getManifest().version;
    let saved;
    try { saved = await api.storage.local.get(["popupTheme", "popupLanguage"]); }
    catch { /* Storage may be unavailable. Keep tab controls usable. */ }
    appearance.value = ["light", "dark"].includes(saved?.popupTheme) ? saved.popupTheme : "system";
    document.documentElement.dataset.theme = appearance.value;
    if (!await applyLanguage(saved?.popupLanguage)) translate();
    appearance.onchange = () => {
        document.documentElement.dataset.theme = appearance.value;
        return savePreferences();
    };
    locale.onchange = async () => {
        if (await applyLanguage(locale.value)) await savePreferences();
    };
    el("back").onclick = () => showPreferences(false);
    el("info").onclick = () => showPreferences(true);
    el("info").disabled = false;
    try {
        const action = (await api.commands.getAll()).find(command => command.name === "_execute_action");
        if (!action) return;
        shortcut = action.shortcut || "";
        el("keys").textContent = shortcut || text("unassigned");
        el("keys").dir = shortcut ? "ltr" : "auto";
        el("keys").classList.toggle("assigned", !!shortcut);
        el("keyBinding").hidden = false;
    } catch { /* Some browsers do not expose the toolbar command. */ }
}

function labelRevoke(button, name) {
    button.textContent = text("revoke");
    button.setAttribute("aria-label", button.textContent + " " + name.textContent);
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
    local.hidden = unavailable || navigated || allow.indeterminate || (playPause.hidden && muteTab.hidden);
    pin.disabled = unavailable || (allow.indeterminate && !pinned);
    allow.disabled = !currentPattern || allow.indeterminate || (unavailable && !siteGranted);
    if ((focused === pin || focused === allow) && focused.disabled) el("manage").focus();
}

function setMuted(muted) {
    tabMuted = muted;
    muteTab.hidden = typeof muted !== "boolean";
    muteTab.setAttribute("data-muted", String(muted));
    el("muteTabLabel").textContent = text(muted ? "unmuteTab" : "muteTab");
}

function setPlayback(action) {
    playbackAction = action;
    playPause.setAttribute("data-action", action);
    el("playPauseLabel").textContent = text(action);
}

function localFeedback(message) {
    if (message === localMessage) return;
    localMessage = message;
    el("localResult").textContent = text(message);
}

// Runs in the main document's isolated world. The popup's private port carries
// only the action or reason and a refresh counter. No player identity, URL or title leaves the page.
async function localPlayer(origin, opened, deadline, action, channel) {
    if (window !== window.top || location.origin !== origin || document.hidden ||
        performance.timeOrigin > opened || Date.now() >= deadline) return;
    function identify() {
        let player;
        for (const media of document.querySelectorAll("audio,video")) {
            if (!(media instanceof HTMLMediaElement) || media.error ||
                (!media.currentSrc && !media.srcObject && !media.readyState)) continue;
            if (player) return "localMultiple";
            player = media;
        }
        if (!player || player.ended) return "localNone";
        if (player.srcObject || (player.loop && player.muted) || player.remote?.state === "connected" ||
            player.remote?.state === "connecting" || document.querySelector(".ad-showing")) return "localSite";
        if (!player.currentSrc || !player.readyState) return "localNone";
        return player;
    }
    if (action === "watch") {
        const connections = (globalThis.browser ?? chrome).runtime.onConnect;
        // If the popup closes before tabs.connect, leave no waiting listener.
        const timeout = setTimeout(() => connections.removeListener(attach), 2000);
        function attach(port) {
            if (port.name !== channel) return;
            clearTimeout(timeout);
            connections.removeListener(attach);
            const events = ["play", "playing", "pause", "ended", "loadedmetadata", "emptied", "error", "volumechange"];
            const capture = { capture: true };
            let previous;
            let stopped = false;
            function refresh(event, revision) {
                if (stopped || (event && !(event.target instanceof HTMLMediaElement))) return;
                const media = identify();
                const next = media instanceof HTMLMediaElement ? (media.paused ? "play" : "pause") : media;
                // A late playing event can settle a Play that timed out while buffering.
                const started = event?.type === "playing" && media === event.target && next === "pause";
                if (next === previous && !started && !revision) return;
                previous = next;
                try { port.postMessage(revision ? { revision, action: next } : started ? "playing" : next); }
                catch { stop(); }
            }
            function stop() {
                if (stopped) return;
                stopped = true;
                for (const name of events) document.removeEventListener(name, refresh, capture);
                window.removeEventListener("pagehide", stop);
                port.disconnect();
            }
            port.onDisconnect.addListener(stop);
            port.onMessage.addListener(revision => {
                if (Number.isSafeInteger(revision) && revision > 0 && location.origin === origin && !document.hidden)
                    refresh(null, revision);
            });
            window.addEventListener("pagehide", stop);
            for (const name of events) document.addEventListener(name, refresh, capture);
            refresh();
        }
        connections.addListener(attach);
        return "ready";
    }
    const player = identify();
    if (!player || Date.now() >= deadline) return;
    if (typeof player === "string") return player;
    const source = player.currentSrc;
    // An external control may already have performed the displayed action.
    const play = action === "playPause" ? player.paused : action === "play";
    if (play !== player.paused) return play ? "played" : "paused";
    if (play) {
        let timer;
        try {
            // A pending play request can clear paused before playback actually starts.
            const started = await Promise.race([
                player.play().then(() => true),
                new Promise(resolve => { timer = setTimeout(() => resolve(false), 1200); })
            ]);
            if (!started) return;
        } catch (error) { return error?.name === "NotAllowedError" ? "localSite" : undefined; }
        finally { clearTimeout(timer); }
    } else player.pause();
    if (player.isConnected && player.currentSrc === source && !player.error && !player.ended &&
        player.paused !== play) return play ? "played" : "paused";
}

function setupLocal(tab, origin, hostname) {
    const opened = Date.now();
    let observer;
    let closed = false;
    let revision = 0;
    let refreshing = false;
    let currentUrl = tab.url;
    let pending = false;
    let notice;
    let latePlay = false;
    function display(action) {
        notice = playerNotices.includes(action) ? action : undefined;
        setPlayback(notice ? "playPause" : action);
        if (notice && document.activeElement === playPause && !muteTab.hidden) muteTab.focus();
        playPause.disabled = !!notice;
    }
    function stopWatching() {
        closed = true;
        const port = observer;
        observer = undefined;
        port?.disconnect();
    }
    function lostDocument() {
        navigated = local.hidden = true;
        stopWatching();
    }
    // The companion's special adapters have checks a one-shot action cannot
    // reproduce. Never guess which device or live channel a page would address.
    playPause.hidden = /(^|\.)(spotify\.com|soundcloud\.com|nts\.live|worldwidefm\.net)$/.test(hostname);
    setMuted(tab.mutedInfo?.muted);
    if (playPause.hidden) {
        notice = "localSite";
        localFeedback(notice);
    }
    api.tabs.onUpdated?.addListener((id, change, updated) => {
        if (id !== tab.id || closed) return;
        if (change.mutedInfo) setMuted(change.mutedInfo.muted);
        if (change.status === "loading" || (change.url && change.url !== currentUrl)) {
            revision++;
            latePlay = false;
            // History changes can look like loads. Only the original document's
            // live port can re-enable playback. Never inject into the new URL.
            const url = change.url ?? updated?.url;
            if (!url || new URL(url).origin !== origin || (!observer && !playPause.hidden)) return lostDocument();
            // Block clicks in place, without moving the sharing checkbox under the pointer.
            refreshing = true;
            local.ariaBusy = "true";
            currentUrl = url;
            if (change.status === "loading") return;
        } else if (!refreshing || change.status !== "complete") return;
        if (observer) {
            try { observer.postMessage(revision); } catch { lostDocument(); }
        } else if (playPause.hidden) {
            refreshing = false;
            local.ariaBusy = String(pending);
        }
    });
    async function watch() {
        if (local.hidden || playPause.hidden || !api.tabs.connect || tab.discarded || tab.pendingUrl) return;
        window.addEventListener("pagehide", stopWatching, { once: true });
        try {
            const name = crypto.randomUUID();
            const [reply] = await api.scripting.executeScript({
                target: { tabId: tab.id }, func: localPlayer, args: [origin, opened, Date.now() + 1500, "watch", name]
            });
            if (reply?.result !== "ready" || local.hidden || closed) return;
            const port = observer = api.tabs.connect(tab.id, { frameId: 0, name });
            port.onMessage.addListener(message => {
                if (port !== observer) return;
                if (refreshing && message?.revision !== revision) return;
                const state = refreshing ? message.action : message;
                if (state !== "play" && state !== "pause" && state !== "playing" && !playerNotices.includes(state)) return;
                const action = state === "playing" ? "pause" : state;
                display(action);
                if (refreshing) {
                    refreshing = false;
                    local.ariaBusy = String(pending);
                    localFeedback(notice ?? "localHint");
                }
                if (state !== "pause") latePlay = false;
                // A media event can arrive after the command reply. Keep its
                // confirmation until the page actually changes state again.
                if (!pending && !latePlay &&
                    !(localMessage === "paused" && action === "play") &&
                    !(localMessage === "played" && action === "pause"))
                    localFeedback(notice ?? "localHint");
            });
            port.onDisconnect.addListener(() => {
                void api.runtime.lastError;
                if (port === observer) {
                    observer = undefined;
                    lostDocument();
                }
            });
        } catch { /* Restricted page. Keep the one-shot control available. */ }
    }
    async function control(mute) {
        if (pending || busy || refreshing || local.hidden || (mute ? muteTab.hidden : playPause.hidden || playPause.disabled)) return;
        pending = true;
        latePlay = false;
        const started = revision;
        local.ariaBusy = "true";
        const desired = !tabMuted;
        const action = playbackAction;
        const deadline = Date.now() + 1500;
        let result;
        try {
            const current = await api.tabs.get(tab.id);
            if (busy || local.hidden || started !== revision || current.url !== currentUrl || current.incognito ||
                current.discarded || current.pendingUrl || !current.active ||
                (!mute && current.status !== "complete") || Date.now() >= deadline) return;
            if (mute) {
                // Honor the displayed action even if a tab context menu changed mute in the meantime.
                if (typeof current.mutedInfo?.muted !== "boolean") return;
                const updated = current.mutedInfo.muted === desired ? current : await api.tabs.update(tab.id, { muted: desired });
                if (started !== revision) return;
                setMuted(updated.mutedInfo?.muted);
                if (tabMuted === desired) result = notice ?? "localHint";
            } else {
                const [reply] = await api.scripting.executeScript({
                    target: { tabId: tab.id }, func: localPlayer, args: [origin, opened, deadline, action]
                });
                if (reply?.result === "played" || reply?.result === "paused" || playerNotices.includes(reply?.result))
                    result = reply.result;
            }
        } catch { /* A site, browser policy or navigation can prevent confirmation. */ }
        finally {
            if (started === revision) {
                latePlay = !mute && !result && action === "play";
                localFeedback(!mute && notice ? notice : result ?? "localFailed");
            }
            local.ariaBusy = String(refreshing);
            pending = false;
        }
    }
    playPause.onclick = () => control(false);
    muteTab.onclick = () => control(true);
    return watch;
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
        siteNotice = "siteError";
        el("siteNotice").textContent = text(siteNotice);
        if (currentPattern) allow.indeterminate = true;
        return;
    }
    if (revision !== siteRevision) return;
    if (currentPattern) setAccess(origins.includes(currentPattern));
    if (!sites.open) return;
    const grants = origins.filter(p => /^https?:\/\/[a-z0-9-]+(?:\.[a-z0-9-]+)*\/\*$/.test(p)).sort();
    siteNotice = grants.includes(removed) ? "siteError" : grants.length ? "" : "empty";
    el("siteNotice").textContent = siteNotice ? text(siteNotice) : "";
    const rows = grants.map(pattern => {
        const row = document.createElement("div");
        const name = document.createElement("span");
        name.dir = "ltr";
        name.textContent = pattern.slice(0, -2);
        const revoke = document.createElement("button");
        revoke.type = "button";
        labelRevoke(revoke, name);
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
    siteNotice = "";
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
    const watch = setupLocal(tab, origin, hostname);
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
    void watch();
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

setupPreferences();
start().catch(() => show("unavailable"));
