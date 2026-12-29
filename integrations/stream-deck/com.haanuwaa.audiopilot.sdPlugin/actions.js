"use strict";

// No free-form commands. The only arguments supplied by the inspector are validated selectors.
const windows = new Map([
    ["mixer", "Quick Mixer"], ["picker", "Devices"], ["media", "Now playing"],
    ["routines", "Routines"], ["routing", "Routing"], ["mix", "Mix balance"], ["settings", "Settings"],
]);
const buttons = new Map([
    ["toggle", "Toggle mute"], ["up", "Vol +"], ["down", "Vol −"], ["on", "Mute"], ["off", "Unmute"],
]);
const balance = new Map([["reset", "Center"], ["left", "Left"], ["right", "Right"]]);

function groupId(text) {
    return typeof text === "string" && /^[a-f0-9]{32}$/.test(text) && !/^0+$/.test(text);
}

function target(settings) {
    if (settings.scope === "foreground") return "foreground";
    if (settings.scope === "group" && groupId(settings.group)) return "id:" + settings.group;
    if (settings.scope !== "app" || typeof settings.app !== "string") return null;
    const app = settings.app.trim();
    if (app.length > 512 || app.startsWith("-") || /[\x00-\x1f"<>|?*]/.test(app)) return null;
    if (/^[a-z]:[\\/][^:]+\.exe$/i.test(app) || /^[a-z0-9][\w.-]*![\w.-]+$/i.test(app)) return app;
    return null;
}

function windowName(settings) {
    return settings.window === undefined ? "mixer" : settings.window;
}

function button(settings) {
    return settings.press === undefined ? "toggle" : settings.press;
}

function balanceKey(settings) {
    return settings.balance === undefined ? "reset" : settings.balance;
}

function command(action, event, settings, amount) {
    if (!settings || typeof settings !== "object" || Array.isArray(settings)) return null;
    const dial = event === "dialRotate";
    if (!dial && event !== "keyDown" && event !== "dialDown") return null;
    if (action === "open") {
        const name = windowName(settings);
        if (!windows.has(name) || event !== "keyDown") return null;
        return name === "media" ? ["media", "open"] : ["open", name];
    }
    if (action === "mix") {
        const key = balanceKey(settings);
        if (!balance.has(key)) return null;
        if (dial) return ["mix", "adjust", amount];
        return key === "reset" || event === "dialDown" ? ["mix", "reset"] :
            ["mix", "adjust", key === "left" ? "-5" : "+5"];
    }

    const selected = button(settings);
    if (!buttons.has(selected)) return null;
    const mode = event === "dialDown" ? "toggle" : selected;
    const change = dial ? amount : mode === "up" ? "+2" : mode === "down" ? "-2" : null;
    const verb = change ? "adjust" : "mute";
    // A single level and mute indicator describes one endpoint, even when
    // the desktop's mute shortcuts cover other Windows roles as well.
    if (action === "output" || action === "input")
        return ["target", verb, action, change ?? mode];
    const id = target(settings);
    if (action !== "application" || !id) return null;
    return settings.scope === "group" ? ["app", "group", verb, id, change ?? mode] :
        ["target", verb, id, change ?? mode];
}

function offset(value) {
    return value == null || !Number.isInteger(value) || Math.abs(value) > 100 ? null :
        value === 0 ? "0" : (value < 0 ? "◀ " : "▶ ") + Math.abs(value);
}

function hasLevel(endpoint) {
    return endpoint?.volume != null && endpoint.muted != null;
}

function label(action, state, settings, text, shortTitle) {
    if (!settings || typeof settings !== "object" || Array.isArray(settings)) return text("Unavailable");
    if (action === "open") return text(windows.get(windowName(settings)) ?? "Unavailable");
    if (action === "mix") {
        const name = balance.get(balanceKey(settings));
        const position = offset(state.mixOffset);
        return name && position != null ? text(name) + "\n" + position : text("Unavailable");
    }
    const name = buttons.get(button(settings));
    if (!name) return text("Unavailable");
    if (action === "application") {
        if (!target(settings)) return text("Unavailable");
        const caption = typeof settings.caption === "string" && settings.caption.trim();
        return (caption ? shortTitle(caption) : text(scopeName(settings))) + "\n" + text(name);
    }
    const endpoint = state[action];
    if (!hasLevel(endpoint)) return text("Unavailable");
    // The level still changes while muted. Show the confirmed level, never a
    // prediction based on the last tap (a device may round or cap the step).
    const level = endpoint.volume + "%";
    if (name === "Toggle mute") return endpoint.muted ? text("Muted") + "\n" + level : level;
    if (settings.press === "up" || settings.press === "down") return text(name) + "\n" + level;
    return text(name) + "\n" + (endpoint.muted ? text("Muted") : level);
}

// Resolve only bundled artwork. Captions and app selectors never become paths.
function icon(action, settings, state) {
    if (action === "open") {
        const panel = windowName(settings);
        return windows.has(panel) ? panel : "key";
    }
    if (action === "mix") {
        const side = balanceKey(settings);
        return side === "left" || side === "right" ? side : "key";
    }
    const mode = button(settings);
    if (!buttons.has(mode)) return "key";
    const muted = action !== "application" && state?.[action]?.muted;
    if (mode === "toggle") return muted ? "muted" : "key";
    return muted && (mode === "up" || mode === "down") ? mode + "-muted" : mode;
}

function scopeName(settings) {
    return settings.scope === "app" ? "App" : settings.scope === "group" ? "Group" : "Focused app";
}

function changed(action, a, b) {
    switch (action) {
        case "application": return a.scope !== b.scope || a.app !== b.app || a.group !== b.group || a.press !== b.press;
        case "input":
        case "output": return a.press !== b.press;
        case "mix": return a.balance !== b.balance;
        case "open": return a.window !== b.window;
        default: return false;
    }
}

module.exports = { command, label, icon, hasLevel, changed, offset, scopeName, groupId };
