"use strict";
const { spawn } = require("node:child_process");
const { isAbsolute } = require("node:path");
const { createInterface } = require("node:readline");
const { performance } = require("node:perf_hooks");

const prefix = "com.haanuwaa.audiopilot.";
const controls = require("./actions.js");
const configurable = new Set(["application", "mix", "open", "output", "input"]);
const actions = new Set([...configurable, "switch", "switchinput", "deafen", "routine", "media"]);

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
        if (!Number.isSafeInteger(ticks) || !ticks) return null;
        const delta = Math.max(-100, Math.min(100, ticks * 2));
        const amount = (delta > 0 ? "+" : "") + delta;
        return controls.command(action, event, settings, amount);
    }
    if (event !== "keyDown" && event !== "dialDown") return null;
    switch (action) {
        case "input":
        case "output":
        case "application":
        case "open":
        case "mix": return controls.command(action, event, settings);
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
    // Reserve the second line for the assigned action. Stream Deck chooses
    // the actual font, so budget conservatively for wide letters and emoji.
    value = value.replace(/[\x00-\x1f\u2028\u2029]+/g, " ");
    const ascii = /^[\x20-\x7e]+$/.test(value);
    if (ascii && value.length <= 6) return value;
    const parts = ascii ? value :
        (segmenter ??= new Intl.Segmenter(undefined, { granularity: "grapheme" })).segment(value);
    let width = 0, end = 0, count = 0;
    for (const part of parts) {
        const char = ascii ? part : part.segment;
        const size = /[\p{Extended_Pictographic}\p{Regional_Indicator}]/u.test(char) ? 14
            : /[\u2e80-\u9fff\uac00-\ud7af\uff01-\uff60MW@%]/u.test(char) ? 10
            : /[ ilI.,:|!']/.test(char) ? 3 : /[a-z0-9]/.test(char) ? 6 : 8;
        width += size;
        if (width > 65 || ++count > 13) return value.slice(0, end).trimEnd() + "…";
        if (width <= 55) end = ascii ? count : part.index + char.length;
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
    if (configurable.has(action)) return controls.label(action, state, settings, text, shortTitle);
    if (action === "media") {
        if (settings?.media === "cycle-step" && state.seekStepSeconds != null) return stepTitle(state.seekStepSeconds);
        return text(mediaChoice(settings)?.title ?? "Unavailable");
    }
    if (action === "deafen") return text(deafenStatus(state));
    if (action === "routine") {
        const routine = typeof settings.routine === "string" ? settings.routine.trim() : "";
        const caption = typeof settings.caption === "string" ? settings.caption.trim() : "";
        return routine ? shortTitle(caption || routine) : text("Pick routine");
    }
    if (action === "switch") return state.output?.device ? shortTitle(state.output.device) : text("No output");
    if (action === "switchinput") return state.input?.device ? shortTitle(state.input.device) : text("No input");
    return text("Unavailable");
}

// Deafen targets all defaults. Neither primary levels nor the user's
// narrower mute shortcut scopes can confirm that every device is muted.
function deafenStatus(state) {
    return state?.deafenPartial ? "Partial" : state?.deafen ? "Deafened" : "Deafen";
}

function validEndpoint(value) {
    return value == null || (typeof value === "object" && !Array.isArray(value)
        && (value.device == null || typeof value.device === "string")
        && (value.volume == null || (Number.isInteger(value.volume) && value.volume >= 0 && value.volume <= 100))
        && (value.muted == null || typeof value.muted === "boolean")
        && (value.generation == null || Number.isSafeInteger(value.generation)));
}

// Same-user, explicit desktop selection. Never guess a replacement if a portable
// copy moves. Only a missing selection allows the standard installation path.
function cliPath(env, fs = require("node:fs")) {
    if (env.AUDIOPILOT_CLI) return env.AUDIOPILOT_CLI;
    try { return selectedCli(env.LOCALAPPDATA, fs); }
    catch {
        // Native filesystem errors include the user's profile and executable paths.
        throw new Error("Check AudioPilot Stream Deck setup");
    }
}

function selectedCli(local, fs) {
    const path = require("node:path").win32;
    if (!local || !/^[a-z]:\\/i.test(local)) throw new Error("Missing local profile");
    const file = path.join(local, "AudioPilot.StreamDeck", "cli.txt");
    let stat;
    try { stat = fs.lstatSync(file); }
    catch (error) {
        if (error.code === "ENOENT") return path.join(local, "AudioPilot", "AudioPilot.Cli.exe");
        throw error;
    }
    if (!stat.isFile() || stat.size > 32768 || fs.realpathSync.native(file).toLowerCase() !== file.toLowerCase())
        throw new Error("Invalid AudioPilot selection");
    const target = fs.readFileSync(file, "utf8");
    if (!/^[a-z]:\\[^:\r\n\0]+$/i.test(target) || path.normalize(target) !== target ||
        path.basename(target).toLowerCase() !== "audiopilot.cli.exe" ||
        fs.realpathSync.native(target).toLowerCase() !== target.toLowerCase() || !fs.statSync(target).isFile())
        throw new Error("Check AudioPilot Stream Deck setup");
    return target;
}

function run(argv) {
    const arg = name => {
        const index = argv.indexOf("-" + name);
        return index < 0 ? undefined : argv[index + 1];
    };
    const info = arg("info");
    const port = Number(arg("port"));
    if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error("Invalid Stream Deck port");
    const cli = cliPath(process.env);
    if (!isAbsolute(cli) || (process.platform === "win32" && !/^(?:[A-Za-z]:[\\/]|\\\\)/.test(cli)))
        throw new Error("AudioPilot requires an absolute CLI path");
    const socket = new WebSocket("ws://127.0.0.1:" + port);
    const send = message => { if (socket.readyState === 1) socket.send(JSON.stringify(message)); };
    socket.onopen = () => send({ event: arg("registerEvent"), uuid: arg("pluginUUID") });
    const visible = new Map();
    // Mobile can reconnect without a new willAppear. Keep only the identity of
    // each disconnected action until it leaves the profile or is verified again.
    const suspended = new Map();
    const queue = [];
    const blockedUntil = { input: 0, output: 0 };
    let watcher, retry, startup, state, active, activeIds, duckingIds, retryMs = 3000;

    let lookup;
    // Ask only while editing a group key. No group names or app paths on watch or key feedback.
    function listGroups(context) {
        const reply = groups => send({ event: "sendToPropertyInspector", context, payload: { groups } });
        if (lookup) return reply(null);
        try {
            const child = lookup = spawn(cli, ["app", "group", "list", "--json"], {
                windowsHide: true, timeout: 6000, stdio: ["ignore", "pipe", "ignore"],
            });
            let result = "";
            function complete(code) {
                if (lookup !== child) return;
                lookup = undefined;
                if (code !== 0 || result === null) return reply(null);
                try {
                    const groups = JSON.parse(result)?.data?.groups;
                    if (!Array.isArray(groups) || groups.length > 300) return reply(null);
                    reply(groups.filter(g => controls.groupId(g?.id) && typeof g.name === "string" && g.name.length <= 64)
                        .map(g => ({ id: g.id, name: g.name })));
                } catch { reply(null); }
            }
            child.stdout.setEncoding("utf8");
            child.stdout.on("data", chunk => {
                if (result !== null) result = result.length + chunk.length <= 196608 ? result + chunk : null;
            });
            child.stdout.on("error", () => { result = null; });
            child.once("error", () => complete(-1));
            child.once("close", complete);
        } catch { lookup = undefined; reply(null); }
    }

    function forget(context) {
        for (let i = queue.length - 1; i >= 0; i--) {
            if (queue[i].context === context) queue.splice(i, 1);
        }
    }

    function discardControls(endpoint, includeDeafen = true) {
        for (let i = queue.length - 1; i >= 0; i--) {
            const action = queue[i].key.action;
            if (action === endpoint || (includeDeafen && action === "deafen")) queue.splice(i, 1);
        }
    }

    function controlsBlocked(action) {
        if (action === "deafen") return performance.now() < Math.max(blockedUntil.input, blockedUntil.output);
        return (action === "input" || action === "output") &&
            (!controls.hasLevel(state[action]) || performance.now() < blockedUntil[action]);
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
        } else if (key.action === "deafen") {
            const status = deafenStatus(state);
            icon = status === "Partial" ? "partial" : status === "Deafened" ? "active" : "key";
        } else if (!key.encoder && configurable.has(key.action)) {
            icon = controls.icon(key.action, key.settings, state);
        }
        if (icon && key.icon !== icon) {
            key.icon = icon;
            send({ event: "setImage", context, payload: { image: "images/" + key.action + "-" + icon + ".svg", target: 0 } });
        }
        const strings = key.strings;
        let title = label(key.action, state, key.settings, strings);
        const name = key.action === "input" ? "Input" : "Output";
        let dialTitle = key.encoder ? strings?.[name] ?? name : undefined;
        if (key.encoder && (key.action === "output" || key.action === "input") && controls.hasLevel(state?.[key.action]) && title.includes("\n")) {
            const endpoint = state[key.action];
            if (endpoint.muted) dialTitle = strings?.Muted ?? "Muted";
            title = endpoint.volume + "%";
        } else if (key.encoder && key.action === "application") {
            const scope = controls.scopeName(key.settings);
            dialTitle = strings?.[scope] ?? scope;
            if (title.includes("\n")) {
                const caption = title.split("\n")[0];
                title = caption === dialTitle ? strings?.["Toggle mute"] ?? "Toggle mute" : caption;
            }
        } else if (key.encoder && key.action === "mix") {
            dialTitle = strings?.["Mix balance"] ?? "Mix balance";
            title = controls.offset(state?.mixOffset) ?? title;
        }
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
            if (previous?.[endpoint]?.generation !== next[endpoint]?.generation) {
                blockedUntil[endpoint] = 0;
                discardControls(endpoint);
            } else if (controls.hasLevel(previous?.[endpoint]) && !controls.hasLevel(next[endpoint])) {
                // A failed level read need not change the endpoint generation.
                discardControls(endpoint, false);
            }
        }
        if (next.mixOffset == null && previous?.mixOffset != null)
            for (const [id, key] of visible) if (key.action === "mix") forget(id);
        if (queue.length) pump();
        for (const [context, key] of visible) {
            if (previous) {
                const action = key.action;
                if (action === "application" || action === "open" ||
                    (action === "mix" && previous.mixOffset === next.mixOffset)) continue;
                if (action === "media" && (key.settings.media !== "cycle-step" ||
                    previous.seekStepSeconds === next.seekStepSeconds)) continue;
                if (action === "routine" && !routinesChanged && !duckingChanged
                    && previous.automaticPaused === next.automaticPaused) continue;
                if (action === "deafen" && deafenStatus(previous) === deafenStatus(next)) continue;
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
                    || (next.deafen != null && typeof next.deafen !== "boolean")
                    || (next.deafenPartial != null && typeof next.deafenPartial !== "boolean")) return reconnect();
                if (controls.offset(next.mixOffset) == null) next.mixOffset = null;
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
            } else if (key.action === "application" && visible.get(context) === key && !key.encoder) {
                send({ event: "showOk", context });
            } else if (args[0] === "switch") {
                guardSwitch(args[1]);
            } else if (routine && !result.routeToApplication) {
                if (result.appliedOutputDeviceName) guardSwitch("output");
                if (result.appliedInputDeviceName) guardSwitch("input");
            }
            pump();
        }
        try {
            const argv = args[0] === "media" || args[0] === "open" ? args :
                args[0] === "mute" ? [...args, "--json", "--require-running"] :
                routine || args[0] === "target" || key.action === "application" || key.action === "mix" ?
                    [...args, "--json", "--redact"] : [...args, "--json"];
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
        if (event === "deviceDidDisconnect" && typeof device === "string" && device) {
            for (const key of suspended.values()) if (key.device === device) key.pending = false;
            for (const [id, key] of visible) {
                if (key.device !== device) continue;
                suspended.set(id, { device, action: key.action, pending: false });
                remove(id);
            }
            return;
        }
        if (event === "deviceDidConnect") {
            for (const [id, key] of suspended) {
                if (key.device !== device || key.pending) continue;
                key.pending = true;
                send({ event: "getSettings", context: id });
            }
            return;
        }
        if (typeof context !== "string" || !context) return;
        const name = typeof action === "string" && action.startsWith(prefix) && action.slice(prefix.length);
        if (event === "sendToPlugin" && name === "application" && payload?.request === "groups")
            return listGroups(context);
        const prior = suspended.get(context);
        const same = prior && prior.device === device && prior.action === name;
        if (same && event === "willDisappear") suspended.delete(context);
        const appearing = event === "willAppear" || (same && prior.pending &&
            event === "didReceiveSettings" && isSettingsObject(payload?.settings));
        let key = visible.get(context);
        if (!appearing) {
            if (!key || (device && key.device && device !== key.device) || (action && key.action !== name)) return;
            if (event === "willDisappear") return remove(context);
        }
        if (!actions.has(name)) return;
        if (appearing) suspended.delete(context);
        // A missing media selector is valid on a press. Corrupt settings must disarm the key,
        // otherwise a Pause action can turn into the default Play/Pause toggle.
        const malformedMedia = name === "media" && payload?.settings !== undefined && !isSettingsObject(payload.settings);
        // A key press can carry the edited selector before didReceiveSettings arrives.
        const selectorPress = event === "keyDown" && (name === "routine" && payload?.settings !== undefined ||
            malformedMedia || name === "media" && payload?.settings?.media !== undefined);
        const control = configurable.has(name);
        const supplied = payload?.settings;
        const controlPress = control && ["keyDown", "dialRotate", "dialDown"].includes(event) && supplied !== undefined &&
            (!isSettingsObject(supplied) || name === "application" || supplied.press !== undefined ||
                supplied.balance !== undefined || supplied.window !== undefined);
        if (appearing || event === "didReceiveSettings" || selectorPress || controlPress) {
            const settings = control && payload?.settings !== undefined && !isSettingsObject(payload.settings)
                ? { press: null, balance: null, window: null } : malformedMedia ? { media: null } : payload?.settings ?? {};
            const encoder = payload?.controller ? payload.controller === "Encoder" : !appearing && key.encoder;
            if (appearing || key.encoder !== encoder || key.settings.routine !== settings.routine ||
                (control && controls.changed(name, key.settings, settings)) ||
                (name === "media" && mediaChoice(key.settings) !== mediaChoice(settings))) {
                forget(context);
                key = { action: name, settings, encoder, device: device ?? key?.device,
                    inSequence: appearing ? payload?.isInMultiAction === true : key.inSequence,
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
            if (!args || !state || controlsBlocked(name) || (name === "mix" && state.mixOffset == null))
                return send({ event: "showAlert", context });
            dropExpired();
            // Focus is resolved at execution. Never defer a foreground change behind another command.
            if (args[0] === "target" && args[2] === "foreground" && (active || queue.length))
                return send({ event: "showAlert", context });
            const last = queue.at(-1);
            const turn = event === "dialRotate";
            // Mix spans 200 points, but each CLI adjustment accepts at most 100.
            // Keep the next turn as a separate command if it would overflow one adjustment.
            const i = args.length - 1;
            const combined = turn && last?.turn && last.context === context && last.key === key
                ? Number(last.args[i]) + Number(args[i]) : null;
            if (combined !== null && (name !== "mix" || Math.abs(combined) <= 100)) {
                const delta = Math.max(-100, Math.min(100, combined));
                if (delta) last.args[i] = (delta > 0 ? "+" : "") + delta;
                else queue.pop();
            } else {
                if (queue.length >= 12) return send({ event: "showAlert", context });
                queue.push({ context, key, args, turn, queuedAt: performance.now() });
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
        lookup?.kill();
        lookup = undefined;
        visible.clear();
        suspended.clear();
        disconnect();
    };
    socket.onerror = () => socket.close();
}

module.exports = { cliPath, command, label, languageForHost, run };
if (require.main === module) run(process.argv);
