"use strict";
const { spawn } = require("node:child_process");
const { join, isAbsolute } = require("node:path");
const { createInterface } = require("node:readline");
const { performance } = require("node:perf_hooks");

const prefix = "com.haanuwaa.audiopilot.";
const actions = new Set(["input", "output", "switch", "switchinput", "deafen", "routine", "media"]);

const gestureLifetimeMs = 2500;

// Never forward free-form inspector strings as CLI options or file names.
// Playback and seeking must stay in the UI session that owns the pinned tab.
const mediaCommands = new Map([
    ["play-pause", { title: "Play/pause", icon: "key", args: ["media", "play-pause", "--require-running"] }],
    ["play", { title: "Play", icon: "play", args: ["media", "play", "--require-running"] }],
    ["pause", { title: "Pause", icon: "pause", args: ["media", "pause", "--require-running"] }],
    ["next", { title: "Next", icon: "next", args: ["media", "next", "--require-running"] }],
    ["previous", { title: "Previous", icon: "previous", args: ["media", "previous", "--require-running"] }],
    ["forward", { title: "Forward", icon: "forward", args: ["media", "seek", "forward", "--require-running"] }],
    ["backward", { title: "Back", icon: "backward", args: ["media", "seek", "backward", "--require-running"] }],
    ["cycle-step", { title: "Seek step", icon: "step", args: ["media", "seek", "cycle", "--require-running"] }],
    ["cycle", { title: "Cycle", icon: "cycle", args: ["media", "cycle"] }],
    ["unpin", { title: "Unpin", icon: "unpin", args: ["media", "unpin"] }],
]);

function isSettingsObject(settings) {
    return settings !== null && typeof settings === "object" && !Array.isArray(settings);
}

function mediaChoice(settings) {
    if (!isSettingsObject(settings)) return undefined;
    return mediaCommands.get(settings.media === undefined ? "play-pause" : settings.media);
}

function command(action, event, settings = {}, ticks = 0) {
    if (event === "dialRotate") {
        if (!["output", "input"].includes(action) || !Number.isInteger(ticks) || !ticks) return null;
        const amount = Math.max(-100, Math.min(100, ticks * 2));
        return ["volume", "adjust", action === "output" ? "master" : "mic", (amount > 0 ? "+" : "") + amount];
    }
    if (event !== "keyDown" && event !== "dialDown") return null;
    switch (action) {
        case "input": return ["mute", "mic", "toggle"];
        case "output": return ["mute", "sound", "toggle"];
        case "deafen": return ["mute", "deafen", "toggle"];
        case "switch": return ["switch", "output"];
        case "switchinput": return ["switch", "input"];
        case "media": {
            const choice = mediaChoice(settings);
            return event === "keyDown" && choice ? [...choice.args] : null;
        }
        case "routine": {
            const id = typeof settings?.routine === "string" ? settings.routine.trim() : "";
            return id && id.length <= 128 && !/^[-/]|[\x00-\x1f]/.test(id) ? ["routine", "run", id] : null;
        }
        default: return null;
    }
}

const feedbackLocale = require("./locale.js");
function languageForHost(info, override) {
    const language = feedbackLocale(info, override);
    if (language !== "en") return require("./" + language + ".json").Localization;
}

let segmenter;
function shortTitle(value) {
    if (value.length <= 13) return value;
    if (/^[\x20-\x7e]+$/.test(value)) return value.slice(0, 13);
    segmenter ??= new Intl.Segmenter(undefined, { granularity: "grapheme" });
    let count = 0;
    for (const { index } of segmenter.segment(value)) {
        if (count++ === 13) return value.slice(0, index);
    }
    return value;
}

// Keep the title consistent with AudioPilot's overlay, including fractional steps.
function stepTitle(seconds) {
    const tenths = Math.round(seconds * 10);
    const minutes = Math.floor(tenths / 600);
    const remainder = (tenths % 600) / 10;
    return minutes === 0 ? remainder + "s" : minutes + "m" + (remainder ? " " + remainder + "s" : "");
}

function label(action, state, settings = {}, strings) {
    const text = key => strings?.[key] ?? key;
    if (!state) return text("Offline");
    if (action === "media") {
        if (settings?.media === "cycle-step" && state.seekStepSeconds != null) return stepTitle(state.seekStepSeconds);
        return text(mediaChoice(settings)?.title ?? "Unavailable");
    }
    if (action === "deafen") return state.deafen ? text("Deafened") : text("Deafen");
    if (action === "routine") {
        const routine = typeof settings.routine === "string" ? settings.routine.trim() : "";
        const caption = typeof settings.caption === "string" ? settings.caption.trim() : "";
        return routine ? shortTitle(caption || routine) : text("Pick routine");
    }
    if (action === "switch") return shortTitle(state.output?.device || text("No output"));
    if (action === "switchinput") return shortTitle(state.input?.device || text("No input"));
    const target = state[action];
    if (!target || target.volume == null || target.muted == null) return text("Unavailable");
    return target.muted ? text("Muted") : target.volume + "%";
}

function validEndpoint(value) {
    return value == null || (typeof value === "object" && !Array.isArray(value)
        && (value.device == null || typeof value.device === "string")
        && (value.volume == null || (Number.isInteger(value.volume) && value.volume >= 0 && value.volume <= 100))
        && (value.muted == null || typeof value.muted === "boolean")
        && (value.generation == null || Number.isSafeInteger(value.generation)));
}

function run(argv) {
    const arg = name => {
        const index = argv.indexOf("-" + name);
        return index < 0 ? undefined : argv[index + 1];
    };
    const info = arg("info");
    const port = Number(arg("port"));
    if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error("Invalid Stream Deck port");
    const cli = process.env.AUDIOPILOT_CLI || join(process.env.LOCALAPPDATA || "", "AudioPilot", "AudioPilot.Cli.exe");
    if (!isAbsolute(cli) || (process.platform === "win32" && !/^(?:[A-Za-z]:[\\/]|\\\\)/.test(cli)))
        throw new Error("AudioPilot requires an absolute CLI path");
    const socket = new WebSocket("ws://127.0.0.1:" + port);
    const send = message => { if (socket.readyState === 1) socket.send(JSON.stringify(message)); };
    socket.onopen = () => send({ event: arg("registerEvent"), uuid: arg("pluginUUID") });
    const visible = new Map();
    const queue = [];
    const blockedUntil = { input: 0, output: 0 };
    let watcher, retry, startup, state, active, activeIds, duckingIds, retryMs = 3000;

    function forget(context) {
        for (let i = queue.length - 1; i >= 0; i--) {
            if (queue[i].context === context) queue.splice(i, 1);
        }
    }

    function discardControls(endpoint) {
        for (let i = queue.length - 1; i >= 0; i--) {
            const action = queue[i].key.action;
            if (action === endpoint || action === "deafen") queue.splice(i, 1);
        }
    }

    function controlsBlocked(action) {
        if (action === "deafen") return performance.now() < Math.max(blockedUntil.input, blockedUntil.output);
        return (action === "input" || action === "output") && performance.now() < blockedUntil[action];
    }

    function draw(context, key) {
        // The containing Multi Action owns the physical key's title and image.
        if (key.inSequence) return;
        let icon;
        if (key.action === "routine") {
            const id = typeof key.settings.routine === "string" ? key.settings.routine.trim().toUpperCase() : "";
            icon = !state || !id ? "key" : duckingIds.has(id) ? "ducking" :
                activeIds.has(id) ? "active" : state.automaticPaused ? "paused" : "key";
        } else if (key.action === "media") {
            icon = mediaChoice(key.settings)?.icon ?? "key";
        }
        if (icon && key.icon !== icon) {
            key.icon = icon;
            send({ event: "setImage", context, payload: { image: "images/" + key.action + "-" + icon + ".svg", target: 0 } });
        }
        const strings = key.strings;
        const title = label(key.action, state, key.settings, strings);
        const name = key.action === "input" ? "Mic" : "Output";
        const dialTitle = key.encoder ? strings?.[name] ?? name : undefined;
        if (key.title === title && key.dialTitle === dialTitle) return;
        key.title = title;
        key.dialTitle = dialTitle;
        if (key.encoder) {
            send({ event: "setFeedback", context, payload: { title: dialTitle, value: title } });
        } else send({ event: "setTitle", context, payload: { title, target: 0 } });
    }

    function update(next) {
        const previous = state;
        let routinesChanged = !previous || previous.routines.length !== next.routines.length;
        for (let i = 0; i < next.routines.length; i++) {
            if (typeof next.routines[i] !== "string") return reconnect();
            if (!routinesChanged && previous.routines[i] !== next.routines[i]) routinesChanged = true;
        }
        const ducks = next.duckingRoutines ?? [];
        const duckingChanged = !previous || (previous.duckingRoutines?.length ?? 0) !== ducks.length
            || ducks.some((id, i) => id !== previous.duckingRoutines[i]);
        if (routinesChanged) activeIds = new Set(next.routines.map(id => id.toUpperCase()));
        if (duckingChanged || routinesChanged) {
            duckingIds = new Set();
            for (const id of ducks) {
                if (typeof id !== "string" || !activeIds.has(id.toUpperCase())) return reconnect();
                duckingIds.add(id.toUpperCase());
            }
        }
        if (startup) {
            clearTimeout(startup);
            startup = undefined;
            retryMs = 3000;
        }
        state = next;

        // A queued turn or mute belongs to the endpoint that was visible when it was requested.
        for (const endpoint of ["input", "output"]) {
            if (previous?.[endpoint]?.generation === next[endpoint]?.generation) continue;
            blockedUntil[endpoint] = 0;
            discardControls(endpoint);
        }
        if (queue.length) pump();
        for (const [context, key] of visible) {
            if (previous) {
                const action = key.action;
                if (action === "media" && (key.settings.media !== "cycle-step" ||
                    previous.seekStepSeconds === next.seekStepSeconds)) continue;
                if (action === "routine" && !routinesChanged && !duckingChanged
                    && previous.automaticPaused === next.automaticPaused) continue;
                if (action === "deafen" && previous.deafen === next.deafen) continue;
                if (action === "switch" && previous.output?.device === next.output?.device) continue;
                if (action === "switchinput" && previous.input?.device === next.input?.device) continue;
                if ((action === "input" || action === "output")
                    && previous[action]?.muted === next[action]?.muted
                    && previous[action]?.volume === next[action]?.volume) continue;
            }
            draw(context, key);
        }
    }

    function disconnect() {
        clearTimeout(retry);
        clearTimeout(startup);
        startup = undefined;
        const oldWatcher = watcher, oldCommand = active;
        watcher = active = state = retry = activeIds = duckingIds = undefined;
        queue.length = 0;
        blockedUntil.input = blockedUntil.output = 0;
        oldWatcher?.kill();
        oldCommand?.kill();
        for (const [context, key] of visible) draw(context, key);
    }

    function reconnect() {
        disconnect();
        if (!visible.size || socket.readyState !== 1) return;
        retry = setTimeout(() => { retry = undefined; watch(); }, retryMs);
        retryMs = Math.min(30000, retryMs * 2);
    }

    function watch() {
        if (watcher || retry || !visible.size || socket.readyState !== 1) return;
        try {
            const child = watcher = spawn(cli, ["watch", "--json"], { windowsHide: true, stdio: ["ignore", "pipe", "ignore"] });
            child.on("error", () => { if (child === watcher) reconnect(); });
            child.once("close", () => {
                if (child !== watcher) return;
                watcher = undefined;
                reconnect();
            });
            // watch sends an initial snapshot, then can be silent indefinitely on an idle desktop.
            startup = setTimeout(() => { if (child === watcher) reconnect(); }, 12000);
            const lines = createInterface({ input: child.stdout });
            lines.on("error", () => { if (child === watcher) reconnect(); });
            lines.on("line", line => {
                if (child !== watcher) return;
                let data;
                try { data = JSON.parse(line); } catch { return reconnect(); }
                const next = data?.state;
                if (data?.schema !== 1 || !Array.isArray(next?.routines)
                    || (next.seekStepSeconds != null && (typeof next.seekStepSeconds !== "number" ||
                        next.seekStepSeconds < 0.1 || next.seekStepSeconds > 3600 || !Number.isInteger(next.seekStepSeconds * 10)))
                    || (next.automaticPaused != null && typeof next.automaticPaused !== "boolean")
                    || (next.duckingRoutines != null && !Array.isArray(next.duckingRoutines))
                    || !validEndpoint(next.input) || !validEndpoint(next.output)
                    || (next.deafen != null && typeof next.deafen !== "boolean")) return reconnect();
                update(next);
            });
        } catch { reconnect(); }
    }

    function dropExpired() {
        // A slow CLI must not replay old physical gestures seconds after the user stops.
        while (queue.length && performance.now() - queue[0].queuedAt >= gestureLifetimeMs) {
            send({ event: "showAlert", context: queue.shift().context });
        }
    }

    function pump() {
        if (active || !state) return;
        dropExpired();
        if (!queue.length) return;
        // Only fresh presses can bypass a timed-out switch. Earlier presses need
        // the matching generation change to clear blockedUntil before they expire.
        const index = queue.findIndex(({args, queuedAt}) => args[0] !== "switch" || queuedAt >= blockedUntil[args[1]]);
        if (index < 0) return;
        const { context, key, args } = index === 0 ? queue.shift() : queue.splice(index, 1)[0];
        const routine = args[0] === "routine";
        const before = state;
        let response = "";
        function guardSwitch(endpoint) {
            // Watch may already have discarded stale gestures and received fresh ones.
            if (state[endpoint]?.generation !== before[endpoint]?.generation) return;
            discardControls(endpoint);
            blockedUntil[endpoint] = performance.now() + gestureLifetimeMs;
        }
        function complete(failed) {
            active = undefined;
            let result;
            if (routine && !failed) {
                try { result = JSON.parse(response)?.data; } catch { /* Uncertain command result. */ }
                failed = typeof result?.routeToApplication !== "boolean";
            }
            if (failed) {
                // Never replay toggles after an uncertain result.
                queue.length = 0;
                if (visible.get(context) === key) send({ event: "showAlert", context });
            } else if (args[0] === "switch") {
                guardSwitch(args[1]);
            } else if (routine && !result.routeToApplication) {
                if (result.appliedOutputDeviceName) guardSwitch("output");
                if (result.appliedInputDeviceName) guardSwitch("input");
            }
            pump();
        }
        try {
            // Media actions use the exit status only. Transport controls do not support --json.
            const argv = routine ? [...args, "--json", "--redact"] : args[0] === "media" ? args : [...args, "--json"];
            const child = active = spawn(cli, argv, { windowsHide: true, timeout: 12000,
                stdio: routine ? ["ignore", "pipe", "ignore"] : "ignore" });
            if (routine) {
                // Drain even an oversized response. Never log or retain routine details.
                child.stdout.setEncoding("utf8");
                child.stdout.on("data", chunk => {
                    if (response !== null) response = response.length + chunk.length <= 65536 ? response + chunk : null;
                });
                child.stdout.on("error", () => { response = null; });
            }
            child.on("error", () => { if (child === active) complete(true); });
            child.once("close", code => { if (child === active) complete(code !== 0); });
        } catch { complete(true); }
    }

    socket.onmessage = message => {
        let data;
        try { data = JSON.parse(message.data); } catch { return; }
        const { event, action, context, payload, device } = data ?? {};
        if (event === "deviceDidDisconnect" && typeof device === "string") {
            for (const [id, key] of visible) if (key.device === device) remove(id);
            return;
        }
        if (typeof context !== "string" || !context) return;
        const name = typeof action === "string" && action.startsWith(prefix) && action.slice(prefix.length);
        let key = visible.get(context);
        if (event !== "willAppear") {
            if (!key || (device && key.device && device !== key.device) || (action && key.action !== name)) return;
            if (event === "willDisappear") return remove(context);
        }
        if (!actions.has(name)) return;
        // A missing selector is valid on a press. Corrupt settings must disarm the key,
        // otherwise a Pause action can turn into the default Play/Pause toggle.
        const malformedMedia = name === "media" && payload?.settings !== undefined && !isSettingsObject(payload.settings);
        // A key press can carry the edited selector before didReceiveSettings arrives.
        const selectorPress = event === "keyDown" && (name === "routine" && payload?.settings !== undefined ||
            malformedMedia || name === "media" && payload?.settings?.media !== undefined);
        if (event === "willAppear" || event === "didReceiveSettings" || selectorPress) {
            const settings = malformedMedia ? { media: null } : payload?.settings ?? {};
            const encoder = payload?.controller ? payload.controller === "Encoder" : event !== "willAppear" && key.encoder;
            if (event === "willAppear" || key.encoder !== encoder || key.settings.routine !== settings.routine ||
                (name === "media" && mediaChoice(key.settings) !== mediaChoice(settings))) {
                forget(context);
                key = { action: name, settings, encoder, device: device ?? key?.device,
                    inSequence: event === "willAppear" ? payload?.isInMultiAction === true : key.inSequence,
                    strings: languageForHost(info, settings.feedbackLanguage) };
                visible.set(context, key);
                draw(context, key);
                watch();
            } else if (event === "didReceiveSettings") {
                // Presentation changes do not invalidate an already queued command.
                key.settings = settings;
                key.strings = languageForHost(info, settings.feedbackLanguage);
                draw(context, key);
            }
        }
        if (event === "dialRotate" || event === "keyDown" || event === "dialDown") {
            if (key.encoder !== (event !== "keyDown")) return;
            const args = command(name, event, key.settings, payload?.ticks);
            if (!state && retry && event !== "dialRotate") {
                clearTimeout(retry);
                retry = undefined;
                watch();
            }
            if (!args || !state || controlsBlocked(name)) return send({ event: "showAlert", context });
            dropExpired();
            const last = queue.at(-1);
            if (event === "dialRotate" && last?.context === context && last.args[0] === "volume") {
                const delta = Math.max(-100, Math.min(100, Number(last.args[3]) + Number(args[3])));
                if (delta) last.args[3] = (delta > 0 ? "+" : "") + delta;
                else queue.pop();
            } else {
                if (queue.length >= 12) return send({ event: "showAlert", context });
                queue.push({ context, key, args, queuedAt: performance.now() });
            }
            pump();
        }
    };

    function remove(context) {
        if (!visible.delete(context)) return;
        forget(context);
        if (!visible.size) {
            retryMs = 3000;
            disconnect();
        }
    }

    socket.onclose = () => {
        visible.clear();
        disconnect();
    };
    socket.onerror = () => socket.close();
}

module.exports = { command, label, languageForHost, run };
if (require.main === module) run(process.argv);
