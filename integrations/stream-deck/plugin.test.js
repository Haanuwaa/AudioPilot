"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const { EventEmitter } = require("node:events");
const { PassThrough } = require("node:stream");
const { readFileSync, existsSync } = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const dir = path.join(__dirname, "com.haanuwaa.audiopilot.sdPlugin");
const { cliPath, command, label, languageForHost } = require(path.join(dir, "plugin.js"));
const manifest = require(path.join(dir, "manifest.json"));
const locales = ["en", "id", "de", "es", "fr", "it", "pl", "pt_BR", "tr", "ru", "uk", "ar", "hi", "th", "ja", "zh_CN", "zh_TW", "ko"];

test("CLI selection respects explicit paths and fails closed for stale or redirected portable copies", () => {
    const env = { LOCALAPPDATA: "C:\\Local", PATH: "C:\\Unknown" };
    const selected = "D:\\音楽 🎧\\AudioPilot.Cli.exe";
    const fs = {
        lstatSync: () => ({ isFile: () => true, size: 100 }),
        realpathSync: { native: name => name },
        statSync: () => ({ isFile: () => true }),
        readFileSync: () => selected,
    };
    assert.equal(cliPath(env, fs), selected);
    assert.equal(cliPath({ ...env, AUDIOPILOT_CLI: selected }, {}), selected);
    for (const value of ["", "AudioPilot.Cli.exe", "C:\\..\\AudioPilot.Cli.exe", "\\\\remote\\AudioPilot.Cli.exe",
        "E:\\other.exe", selected + "\n", selected + ":stream", "C:\\file:ads\\AudioPilot.Cli.exe"])
        assert.throws(() => cliPath(env, { ...fs, readFileSync: () => value }));
    assert.throws(() => cliPath(env, { ...fs, realpathSync: { native: () => "D:\\different" } }));
    const missing = () => { throw Object.assign(new Error(), { code: "ENOENT" }); };
    assert.throws(() => cliPath(env, { ...fs, statSync: missing }), { message: "Check AudioPilot Stream Deck setup" });
    assert.throws(() => cliPath(env, { ...fs, readFileSync: file => { throw new Error(file); } }),
        { message: "Check AudioPilot Stream Deck setup" });
    assert.equal(cliPath(env, { lstatSync: missing }), "C:\\Local\\AudioPilot\\AudioPilot.Cli.exe");
});

test("each declared action has a key image and a supported command", () => {
    for (const action of manifest.Actions) {
        assert.ok(action.Controllers.includes("Keypad"), action.Name);
        assert.ok(existsSync(path.join(dir, action.States[0].Image + ".svg")));
        assert.ok(command(action.UUID.split(".").pop(), "keyDown", { routine: "Desk", scope: "foreground" }));
    }
});

test("key titles leave room for status and shortening never changes the command", () => {
    const settings = { scope:"foreground", caption:"Studio\t🎧\nLive stream" };
    const routine = { routine:"Живий ефір у студії" };
    for (const action of manifest.Actions) {
        for (const state of action.States) {
            assert.equal(state.TitleAlignment, "bottom");
            assert.equal(state.FontSize, 10);
        }
    }
    for (const locale of locales) {
        const strings = languageForHost("{}", locale);
        const lines = label("application", {}, settings, strings).split("\n");
        assert.equal(lines.length, 2);
        assert.doesNotMatch(lines[0], /[\t\r]/);
        assert.equal(lines[1], strings?.["Toggle mute"] ?? "Toggle mute");
        assert.match(label("routine", {}, routine, strings), /…$/);
    }
    assert.deepEqual(command("routine","keyDown",routine), ["routine","run",routine.routine]);
    assert.deepEqual(command("application","keyDown",settings), ["target","mute","foreground","toggle"]);
});

test("rapid dial input is bounded and mute only handles the press edge", () => {
    assert.deepEqual(command("input", "dialRotate", {}, -100), ["target","adjust","input","-100"]);
    assert.deepEqual(command("output", "dialRotate", {}, 4), ["target","adjust","output","+8"]);
    assert.deepEqual(command("deafen", "keyDown"), ["mute","deafen","toggle"]);
    assert.equal(command("output", "dialUp"), null);
    assert.equal(command("input", "keyUp"), null);
    assert.equal(command("routine", "keyDown", { routine: "--json" }), null);
    assert.deepEqual(command("routine", "keyDown", { routine: "Desk & Mic" }), ["routine","run","Desk & Mic"]);
});

test("labels represent absence, mute, zero, and active routines", () => {
    assert.equal(label("input", null), "Offline");
    assert.equal(label("output", {}), "Unavailable");
    assert.equal(label("input", { input: {volume: 0, muted: false} }), "0%");
    assert.equal(label("output", { output: {volume: 30, muted: true} }), "Muted\n30%");
    assert.equal(label("routine", { routines:["abc"] }, {routine:"abc"}), "abc");
});

test("Spanish Stream Deck names, encoder hints and feedback cover every action", () => {
    const spanish = require(path.join(dir, "es.json"));
    for (const action of manifest.Actions) {
        assert.ok(spanish[action.UUID].Name);
        if (action.Encoder) {
            for (const key of Object.keys(action.Encoder.TriggerDescription))
                assert.ok(spanish[action.UUID].Encoder.TriggerDescription[key]);
        }
    }
    const strings = languageForHost(JSON.stringify({application:{language:"es-ES"}}));
    assert.equal(label("input", null, {}, strings), "Sin conexión");
    assert.equal(label("input", {input:{volume:15, muted:true}}, {}, strings), "Silenciado\n15%");
    assert.equal(label("routine", {routines:["abc"]}, {routine:"abc"}, strings), "abc");
    assert.equal(label("routine", {}, {routine:"Muted"}, strings), "Muted");
    assert.equal(label("switch", {output:{device:"Output"}}, {}, strings), "Output");
    for (const info of [undefined, "bad", '{"application":{"language":"nl"}}'])
        assert.equal(label("input", null, {}, languageForHost(info)), "Offline");
});

function openPlugin() {
    const requests = [], children = [];
    let socket, timer, failNext = false, now = 0;
    const setTimeout = (callback, delay) => timer = {callback, delay};
    const clearTimeout = () => { timer = undefined; };
    class Socket {
        constructor(url) { assert.equal(url, "ws://127.0.0.1:4580"); socket = this; this.readyState = 1; }
        send(data) { requests.push(JSON.parse(data)); }
        emit(event, context, action, payload = {}, device = "main") {
            this.onmessage({ data: JSON.stringify({ event, context, device, action: manifest.UUID + "." + action, payload: {settings:{}, ...payload} }) });
        }
    }
    function spawn(file, args, opts) {
        assert.equal(file, path.join(dir, "AudioPilot.Cli.exe"));
        assert.equal(opts.shell, undefined);
        if (failNext) {
            failNext = false;
            throw new Error("Unavailable CLI");
        }
        const child = new EventEmitter();
        child.stdout = new PassThrough();
        child.kill = () => { child.killed = true; child.stdout.end(); };
        children.push({child, args:[...args]});
        return child;
    }
    function shim(id) {
        if (id === "node:child_process") return {spawn};
        if (id === "node:perf_hooks") return {performance:{now: () => now}};
        return require(id.startsWith("./") ? path.join(dir, id) : id);
    }
    vm.runInNewContext(readFileSync(path.join(dir, "plugin.js"), "utf8"), {
        require:shim, module:shim.main = {exports:{}}, WebSocket:Socket, setTimeout, clearTimeout,
        process:{env:{AUDIOPILOT_CLI:path.join(dir, "AudioPilot.Cli.exe")},argv:["node","plugin.js","-port","4580","-registerEvent","registerPlugin","-pluginUUID","test","-info",JSON.stringify({application:{language:"es"}})]},
    });
    socket.onopen();
    assert.deepEqual(requests[0], {event:"registerPlugin",uuid:"test"});
    return {
        socket, children, requests, get timer() { return timer; },
        failSpawn() { failNext = true; },
        advance(ms) { now += ms; },
        snapshot(state, index = 0) {
            children[index].child.stdout.write(JSON.stringify({schema:1, event:"snapshot", state:{routines:[], ...state}}) + "\n");
        },
    };
}

test("one watcher serves multiple keys and stops when the last disappears", () => {
    const plugin = openPlugin();
    const {socket, requests, children} = plugin;
    socket.emit("willAppear", "key1", "input");
    socket.emit("willAppear", "key2", "output");
    assert.ok(requests.some(x => x.context === "key2" && x.payload.title === "Sin conexión"));
    assert.equal(children.length, 1);
    assert.deepEqual(children[0].args, ["watch","--json"]);
    children[0].child.stdout.write('{"schema":1,"state":{"routines":[],"input":{"muted":false,"volume":17}}}\n');
    assert.ok(requests.some(x => x.context === "key1" && x.payload.title === "17%"));
    socket.emit("keyDown", "key1", "input");
    assert.deepEqual(children[1].args, ["target","mute","input","toggle","--json","--redact"]);
    socket.emit("keyDown", "key1", "input");
    socket.emit("willDisappear", "key1", "input");
    children[1].child.emit("close", 0);
    assert.equal(children.length, 2, "a hidden key cannot run queued commands");
    assert.ok(!children[0].child.killed);
    socket.emit("willAppear", "dial", "input", { controller: "Encoder" });
    assert.ok(requests.some(x => x.event === "setFeedback" && x.payload.value === "17%"));
    socket.emit("didReceiveSettings", "dial", "input", { settings: { feedbackLanguage: "ja" } });
    assert.deepEqual(requests.at(-1).payload, { title: "入力", value: "17%" });
    socket.emit("dialRotate", "dial", "input", { ticks: 3 });
    socket.emit("dialRotate", "dial", "input", { ticks: 5 });
    socket.emit("dialRotate", "dial", "input", { ticks: -1 });
    assert.deepEqual(children[2].args, ["target","adjust","input","+6","--json","--redact"]);
    children[2].child.emit("close", 0);
    assert.deepEqual(children[3].args, ["target","adjust","input","+8","--json","--redact"]);
    socket.emit("keyDown", "key2", "output");
    children[3].child.emit("close", 3);
    assert.equal(children.length, 4, "the command queue stops after a failure");
    socket.emit("willDisappear", "dial", "input");
    socket.emit("willDisappear", "key2", "output");
    assert.ok(children[0].child.killed);
    socket.emit("willAppear", "key3", "input");
    children[4].child.emit("close", 3);
    assert.equal(plugin.timer.delay, 3000);
    plugin.timer.callback();
    children[5].child.emit("close", 3);
    assert.equal(plugin.timer.delay, 6000);
    socket.emit("keyDown", "key3", "input");
    assert.deepEqual(children[6].args, ["watch", "--json"], "offline press refreshes state without toggling");
    assert.equal(plugin.timer.delay, 12000);
    children[6].child.stdout.write('{"schema":1,"state":{"routines":[]}}\n');
    children[6].child.emit("close", 3);
    assert.equal(plugin.timer.delay, 3000);
    socket.onclose();
    assert.equal(plugin.timer, undefined);
});

test("a lone static key follows desktop availability and never replays an offline press", () => {
    for (const [action, selection] of [
        ["open", {window:"mixer"}],
        ["application", {scope:"foreground", press:"down"}],
        ["media", {media:"pause"}],
    ]) {
        const {socket, children, requests, snapshot} = openPlugin();
        const settings = {...selection, feedbackLanguage:"en"};
        const emit = event => socket.emit(event, "key", action, {settings});
        const title = () => requests.findLast(request => request.event === "setTitle").payload.title;
        emit("willAppear");
        assert.equal(title(), "Offline");
        snapshot({});
        const ready = title();
        assert.notEqual(ready, "Offline");
        const drawn = requests.length;
        snapshot({output:{volume:50, muted:true}});
        assert.equal(requests.length, drawn, "unrelated volume changes do not redraw a static key");
        children[0].child.emit("close", 3);
        assert.equal(title(), "Offline");
        emit("keyDown");
        assert.equal(requests.at(-1).event, "showAlert");
        assert.deepEqual(children[1].args, ["watch", "--json"]);
        snapshot({}, 1);
        assert.equal(title(), ready);
        assert.equal(children.length, 2, "reconnection cannot issue the rejected command");
        socket.onclose();
    }
});

function openInspector(language, settings, actionName = "routine") {
    const action = manifest.Actions.find(item => item.UUID === manifest.UUID + ".routine");
    const html = readFileSync(path.join(dir, action.PropertyInspectorPath), "utf8");
    const documentElement = {lang: "en"};
    const fields = {};
    for (const [, id] of html.matchAll(/id="([^"]+)"/g)) fields[id] = { hidden: true };
    for (const [, id, contents] of html.matchAll(/<select id="([^"]+)"[^>]*>([\s\S]*?)<\/select>/g)) {
        fields[id].options = [...contents.matchAll(/<option [^>]*value="([^"]*)"[^>]*>/g)].map(([tag, value]) => ({
            value, lang: tag.match(/ lang="([^"]+)"/)?.[1],
        }));
        fields[id].add = option => fields[id].options.push(option);
    }
    // A select cannot retain a deleted group's ID when its options are reloaded.
    let selectedGroup = "";
    Object.defineProperty(fields.group, "value", {
        get() { return selectedGroup; },
        set(value) { selectedGroup = this.options.some(option => option.value === value) ? value : ""; },
    });
    const sent = [];
    let socket;
    class Socket {
        static OPEN = 1;
        constructor(url) {
            assert.equal(url, "ws://127.0.0.1:4580");
            this.readyState = 0;
            socket = this;
        }
        send(message) {
            assert.equal(this.readyState, Socket.OPEN);
            sent.push(JSON.parse(message));
        }
    }
    const context = {
        WebSocket: Socket,
        Option: class { constructor(text, value) { this.textContent = text; this.value = value; } },
        document: {documentElement, getElementById: id => fields[id]},
    };
    vm.runInNewContext(readFileSync(path.join(dir,"locale.js"),"utf8"), context);
    vm.runInNewContext(html.match(/<script>([\s\S]*?)<\/script>/)[1], context);
    context.connectElgatoStreamDeckSocket(
        "4580", "property-context", "registerPropertyInspector",
        JSON.stringify({application: {language}}), JSON.stringify({action: manifest.UUID + "." + actionName, payload: {settings}}),
    );
    return {
        documentElement, fields, sent,
        groups(groups) { socket.onmessage({data: JSON.stringify({event:"sendToPropertyInspector",payload:{groups}})}); },
        open() { socket.readyState = Socket.OPEN; socket.onopen(); },
        close() { socket.readyState = 3; socket.onclose(); },
    };
}

test("media inspector only offers localized, explicitly supported commands", () => {
    const expected = {
        "play-pause": ["media", "play-pause", "--require-running"],
        play: ["media", "play", "--require-running"],
        pause: ["media", "pause", "--require-running"],
        next: ["media", "next", "--require-running"],
        previous: ["media", "previous", "--require-running"],
        forward: ["media", "seek", "forward", "--require-running"],
        backward: ["media", "seek", "backward", "--require-running"],
        "cycle-step": ["media", "seek", "cycle", "--require-running"],
        cycle: ["media", "cycle"],
        unpin: ["media", "unpin"],
    };
    assert.deepEqual(command("media", "keyDown"), expected["play-pause"]);
    for (const invalid of ["", null, "constructor", "media seek", "--help", ["next"], false, {}]) {
        assert.equal(command("media", "keyDown", {media: invalid}), null);
        assert.equal(label("media", {}, {media: invalid}), "Unavailable");
    }
    assert.equal(command("media", "dialDown"), null);
    assert.equal(command("media", "keyUp"), null);
    assert.ok(openInspector("en", {}, "input").fields.media.hidden);
    for (const locale of locales) {
        const inspector = openInspector(locale, {}, "media");
        const {media, mediaLabel, routine, language} = inspector.fields;
        assert.ok(routine.hidden && !media.hidden && !mediaLabel.hidden);
        assert.equal(media.value, "play-pause");
        assert.deepEqual(media.options.map(option => option.value), Object.keys(expected));
        const strings = languageForHost("{}", locale);
        for (const option of media.options) {
            assert.ok(option.textContent);
            const settings = {media:option.value};
            assert.deepEqual(command("media", "keyDown", settings), expected[option.value]);
            const localized = label("media", {}, settings, strings);
            assert.ok(localized.length <= 13);
            if (locale !== "en") {
                assert.ok(Object.hasOwn(strings, label("media", {}, settings)));
                if (option.value !== "pause") assert.notEqual(localized, label("media", {}, settings));
            }
        }
        media.value = "forward";
        media.onchange();
        inspector.open();
        assert.deepEqual(inspector.sent.at(-1).payload, {media:"forward"});
        language.value = "ja";
        language.onchange();
        assert.equal(media.options.find(option => option.value === "forward").textContent, "早送り");
        assert.equal(media.value, "forward");
        inspector.close();
        assert.ok(media.disabled);
    }
});

test("automation keys preserve explicit pause and play requests in order without toggling", () => {
    const {socket, children, snapshot, requests} = openPlugin();
    assert.deepEqual(manifest.Actions.filter(x => x.SupportedInMultiActions).map(x => x.Name), ["Media controls"]);
    const sequence = media => ({controller:"Keypad", isInMultiAction:true, settings:{media}});
    for (const media of ["play", "pause"]) {
        socket.emit("willAppear", media, "media", sequence(media));
    }
    snapshot({});
    for (const media of ["pause", "pause", "play"]) {
        socket.emit("keyDown", media, "media", sequence(media));
        socket.emit("keyUp", media, "media", sequence(media));
    }
    for (const [index, media] of ["pause", "pause", "play"].entries()) {
        assert.equal(children.length, index + 2);
        assert.deepEqual(children[index + 1].args, ["media", media, "--require-running"]);
        children[index + 1].child.emit("close", 0);
    }
    assert.equal(children.length, 4);
    socket.emit("didReceiveSettings", "play", "media", sequence("cycle-step"));
    snapshot({seekStepSeconds:5});
    assert.ok(!requests.some(x => x.event === "setImage" || x.event === "setTitle"));
});

test("cycle seek step is distinct from cycle player in all inspector languages", () => {
    const names = {
        en: "Cycle seek step", de: "Sprungweite wechseln", es: "Cambiar intervalo", fr: "Changer de pas",
        ar: "تغيير مدة التخطي", it: "Cambia intervallo", ko: "탐색 간격 순환", tr: "Sarma adımını değiştir",
        ja: "シーク幅を切り替え", pt_BR: "Alternar intervalo", ru: "Сменить шаг перемотки", zh_CN: "切换跳转步长",
        hi: "स्किप अंतराल बदलें", id: "Ganti interval lompatan", uk: "Змінити крок перемотування",
        pl: "Przełącz krok przewijania", th: "วนระยะเลื่อนเวลา", zh_TW: "切換跳轉間隔",
    };
    assert.deepEqual(Object.keys(names).sort(), [...locales].sort());
    for (const [locale, name] of Object.entries(names)) {
        const inspector = openInspector("en", {media:"cycle", feedbackLanguage:locale}, "media");
        const {media, language} = inspector.fields;
        assert.equal(media.value, "cycle");
        assert.equal(media.options.find(option => option.value === "cycle-step").textContent, name);
        inspector.open();
        media.value = "cycle-step";
        media.onchange();
        assert.equal(inspector.sent.at(-1).payload.media, "cycle-step");
        language.value = "fr";
        language.onchange();
        assert.equal(media.value, "cycle-step");
        assert.equal(media.options.find(option => option.value === "cycle-step").textContent, names.fr);
    }
});

test("step keys share the watch snapshot, refresh only when needed and never predict changes", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    const step = {settings:{media:"cycle-step"}};
    socket.emit("willAppear", "a", "media", step);
    socket.emit("willAppear", "b", "media", step);
    socket.emit("willAppear", "player", "media", {settings:{media:"cycle"}});
    assert.equal(children.length, 1);
    snapshot({seekStepSeconds:10});
    const title = context => requests.findLast(x => x.context === context && x.event === "setTitle").payload.title;
    assert.equal(title("a"), "10s");
    const before = requests.length;
    socket.emit("keyDown", "a", "media");
    socket.emit("keyUp", "a", "media");
    assert.deepEqual(children[1].args, ["media", "seek", "cycle", "--require-running"]);
    children[1].child.emit("close", 0);
    snapshot({seekStepSeconds:10, deafen:true});
    assert.equal(requests.length, before);
    for (const [seconds, text] of [[30,"30s"], [60,"1m"], [90.5,"1m 30.5s"], [3599.9,"59m 59.9s"], [3600,"60m"], [0.1,"0.1s"]]) {
        const count = requests.length;
        snapshot({seekStepSeconds:seconds});
        assert.equal(requests.length, count + 2);
        assert.equal(title("a"), text);
        assert.equal(title("b"), text);
    }
    assert.equal(title("player"), "Cambiar");
    assert.equal(children.length, 2);
    children[0].child.emit("close", 0);
    assert.equal(title("a"), "Sin conexión");
    assert.equal(title("b"), "Sin conexión");
});

test("a rapid seek waits for step changes and is discarded if the change fails", () => {
    for (const exit of [0, 3]) {
        const {socket, children, snapshot, requests} = openPlugin();
        socket.emit("willAppear", "step", "media", {settings:{media:"cycle-step"}});
        socket.emit("willAppear", "seek", "media", {settings:{media:"backward"}});
        snapshot({seekStepSeconds:10});
        socket.emit("keyDown", "step", "media");
        socket.emit("keyDown", "seek", "media");
        assert.equal(children.length, 2);
        children[1].child.emit("close", exit);
        if (exit === 0) {
            assert.deepEqual(children[2].args, ["media", "seek", "backward", "--require-running"]);
        } else {
            assert.equal(children.length, 2);
            assert.equal(requests.at(-1).event, "showAlert");
            assert.equal(requests.at(-1).context, "step");
        }
    }
});

test("malformed step values cannot become key titles or trigger commands", () => {
    for (const value of [0, -1, 3601, 1.55, "private", true, [5]]) {
        const {socket, children, requests, snapshot} = openPlugin();
        socket.emit("willAppear", "step", "media", {settings:{media:"cycle-step"}});
        snapshot({seekStepSeconds:value});
        assert.ok(children[0].child.killed);
        assert.equal(children.length, 1);
        assert.doesNotMatch(JSON.stringify(requests), /private/);
    }
});

test("invalid media settings cannot toggle playback or reuse a queued selector", () => {
    for (const settings of [null, false, 42, []]) {
        const inspector = openInspector("en", settings, "media");
        inspector.open();
        const {language, media} = inspector.fields;
        assert.equal(media.value, "");
        language.value = "fr";
        language.onchange();
        assert.equal(command("media", "keyDown", inspector.sent.at(-1).payload), null);
        media.value = "pause";
        media.onchange();
        const {socket, children, requests, snapshot} = openPlugin();
        socket.emit("willAppear", "m", "media", {settings});
        snapshot({});
        socket.emit("keyDown", "m", "media");
        assert.equal(children.length, 1);
        assert.equal(requests.at(-1).event, "showAlert");
        socket.emit("didReceiveSettings", "m", "media", {settings:inspector.sent.at(-1).payload});
        socket.emit("keyDown", "m", "media");
        assert.deepEqual(children[1].args, ["media", "pause", "--require-running"]);
        socket.emit("keyDown", "m", "media");
        socket.emit("keyDown", "m", "media", {settings});
        assert.equal(requests.at(-1).event, "showAlert");
        children[1].child.emit("close", 0);
        assert.equal(children.length, 2);
    }
});

test("media keys require a session, use command icons and never display track metadata", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    socket.emit("willAppear", "m", "media");
    socket.emit("keyDown", "m", "media");
    assert.equal(children.length, 1);
    assert.equal(requests.at(-1).event, "showAlert");
    snapshot({media:{title:"Private track",site:"private.example"}});
    for (const media of ["play-pause", "play", "pause", "next", "previous", "forward", "backward", "cycle-step", "cycle", "unpin"]) {
        socket.emit("keyDown", "m", "media", {settings:{media}});
        const {child, args} = children.at(-1);
        assert.deepEqual(args, command("media","keyDown",{media}));
        const image = requests.findLast(message => message.event === "setImage").payload.image;
        assert.ok(existsSync(path.join(dir, image)));
        child.emit("close", 0);
    }
    assert.doesNotMatch(JSON.stringify(requests), /private/i);
    socket.emit("keyDown", "m", "media", {settings:{media:"forward"}});
    socket.emit("keyDown", "m", "media", {settings:{media:"forward"}});
    socket.emit("didReceiveSettings", "m", "media", {settings:{media:"cycle"}});
    const count = children.length;
    children.at(-1).child.emit("close", 0);
    assert.equal(children.length, count);
    // A key event lacking the selector must not accidentally dispatch the default command.
    socket.emit("keyDown", "m", "media", {settings:{}});
    assert.deepEqual(children.at(-1).args, ["media", "cycle"]);
    children[0].child.emit("close", 0);
    assert.ok(children.at(-1).child.killed);
    assert.equal(requests.at(-1).payload.title, "Sin conexión");
});

test("routine inspector registers before sending the latest edit and preserves other settings", () => {
    const inspector = openInspector("en", {routine: "Meeting", other: true});
    const {routine} = inspector.fields;
    assert.equal(routine.value, "Meeting");
    routine.value = "Mu";
    routine.oninput();
    routine.value = "  Música  ";
    routine.oninput();
    assert.equal(inspector.sent.length, 0);
    inspector.open();
    assert.deepEqual(inspector.sent, [
        {event: "registerPropertyInspector", uuid: "property-context"},
        {event: "setSettings", context: "property-context", payload: {routine: "Música", other: true}},
    ]);
    routine.value = "";
    routine.oninput();
    assert.equal(inspector.sent.at(-1).payload.routine, "");
});

test("inspector opening mid-composition sends only completed edits", () => {
    const inspector = openInspector("es");
    const input = inspector.fields.routine;
    input.value = "M";
    input.oninput();
    input.value = "Mu";
    input.oninput({isComposing:true});
    inspector.open();
    assert.equal(inspector.sent.at(-1).payload.routine, "M");
    input.value = "Música";
    input.oncompositionend({});
    assert.equal(inspector.sent.at(-1).payload.routine, "Música");
});

test("routine inspector uses the host language and exposes lost connections", () => {
    const inspector = openInspector("es");
    assert.equal(inspector.documentElement.lang, "es");
    assert.equal(inspector.fields.caption.textContent, "Rutina");
    assert.match(inspector.fields.hint.textContent, /activa/);
    inspector.open();
    assert.equal(inspector.sent.length, 1, "opening an action does not overwrite settings");
    inspector.close();
    assert.equal(inspector.fields.routine.readOnly, true);
    assert.equal(inspector.fields.status.hidden, false);
    assert.match(inspector.fields.status.textContent, /Sin conexión/);
    assert.equal(openInspector("fr").documentElement.lang, "fr");
});


test("input cycling, case-insensitive active IDs and grapheme-safe key titles", () => {
    assert.deepEqual(command("switchinput", "keyDown"), ["switch", "input"]);
    assert.equal(label("switchinput", {input:{device:"Studio"}}), "Studio");
    assert.equal(label("switchinput", {}, {}, languageForHost('{"application":{"language":"es"}}')), "Sin entrada");
    assert.equal(label("routine", {routines:["abc"]}, {routine:" ABC "}), "ABC");
    const prefix = "123456";
    assert.equal(label("switch", {output:{device:prefix + "👩‍💻work"}}), prefix + "👩‍💻…");
    assert.equal(label("routine", {}, {routine:prefix + "78e\u0301nding"}), prefix + "78e\u0301…");
    assert.equal(label("switchinput", {input:{device:"耳機麥克風測試裝置"}}), "耳機麥克風…");
    assert.equal(label("switch", {output:{device:"WWWWWWWWW"}}), "WWWWW…");
    assert.equal(label("routine", {}, {routine:"1234567890"}), "1234567890");
});

function readyEndpoint(generation, device = "Desk") {
    return {generation, device, muted:false, volume:50};
}

test("losing feedback disarms unmute and discards turns even without a device change", () => {
    const {socket, children, snapshot, requests} = openPlugin();
    const off = {settings:{press:"off"}};
    socket.emit("willAppear","dial","input",{controller:"Encoder"});
    socket.emit("willAppear","input-key","input",off);
    socket.emit("willAppear","speaker","output");
    const input = {...readyEndpoint(1), muted:true};
    const output = readyEndpoint(2);
    snapshot({input, output});
    socket.emit("keyDown","speaker","output");
    socket.emit("dialRotate","dial","input",{ticks:2});
    socket.emit("keyDown","input-key","input",off);
    snapshot({input:{...input,muted:null}, output});
    socket.emit("keyDown","input-key","input",off);
    assert.equal(requests.at(-1).event, "showAlert");
    snapshot({input, output});
    children[1].child.emit("close",0);
    assert.equal(children.length,2);
    snapshot({input, output:null});
    socket.emit("keyDown","speaker","output");
    assert.equal(requests.at(-1).event, "showAlert");
    socket.emit("dialRotate","dial","input",{ticks:1});
    assert.deepEqual(children[2].args, ["target","adjust","input","+2","--json","--redact"]);
});

test("device replacement discards stale queued audio gestures but keeps other endpoints", () => {
    const { socket, children, snapshot } = openPlugin();
    socket.emit("willAppear", "input-key", "input", {controller:"Encoder"});
    socket.emit("willAppear", "out", "output");
    socket.emit("willAppear", "both", "deafen");
    snapshot({input:readyEndpoint(1, "Mic"), output:readyEndpoint(1)});
    socket.emit("keyDown", "out", "output");
    socket.emit("dialRotate", "input-key", "input", {ticks:3});
    socket.emit("dialDown", "input-key", "input");
    socket.emit("keyDown", "both", "deafen");
    socket.emit("keyDown", "out", "output");
    snapshot({input:readyEndpoint(2, "Mic"), output:readyEndpoint(1)});
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["target","mute","output","toggle","--json","--redact"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

for (const [action, endpoint, other] of [
    ["switch", "output", "input"],
    ["switchinput", "input", "output"],
]) {
    test(`${action} finishing before watch discards stale controls and keeps the other endpoint`, () => {
        const {socket, children, snapshot} = openPlugin();
        socket.emit("willAppear", "cycle", action);
        socket.emit("willAppear", "dial", endpoint, {controller:"Encoder"});
        socket.emit("willAppear", "other", other);
        socket.emit("willAppear", "both", "deafen");
        const initial = {[endpoint]:readyEndpoint(1, "Desk"), [other]:readyEndpoint(1)};
        snapshot(initial);
        socket.emit("keyDown", "cycle", action);
        socket.emit("dialDown", "dial", endpoint);
        socket.emit("dialRotate", "dial", endpoint, {ticks:3});
        socket.emit("keyDown", "both", "deafen");
        socket.emit("keyDown", "other", other);
        socket.emit("willDisappear", "cycle", action);
        children[1].child.emit("close", 0);
        assert.deepEqual(children[2].args, ["target","mute",other,"toggle","--json","--redact"]);
        children[2].child.emit("close", 0);
        snapshot({...initial, [other]:readyEndpoint(2)});
        socket.emit("dialDown", "dial", endpoint);
        socket.emit("keyDown", "both", "deafen");
        assert.equal(children.length, 3, "an unrelated watch change cannot release the switched endpoint");
        snapshot({[endpoint]:readyEndpoint(2, "Desk"), [other]:readyEndpoint(2)});
        socket.emit("keyDown", "both", "deafen");
        assert.deepEqual(children[3].args, ["mute","deafen","toggle","--json","--require-running"]);
        socket.onclose();
    });

    test(`${action} queued during a switch still waits for its generation after the timeout`, () => {
        const {socket, children, snapshot, advance} = openPlugin();
        socket.emit("willAppear", "cycle", action);
        snapshot({[endpoint]:readyEndpoint(1), [other]:readyEndpoint(1)});
        socket.emit("keyDown", "cycle", action);
        children[1].child.emit("close", 0);
        advance(2000);
        socket.emit("keyDown", "cycle", action);
        advance(600);
        snapshot({[endpoint]:readyEndpoint(1), [other]:readyEndpoint(2)});
        assert.equal(children.length, 2, "unrelated activity must not replay the queued cycle");
        snapshot({[endpoint]:readyEndpoint(2), [other]:readyEndpoint(2)});
        assert.deepEqual(children[2].args, ["switch",endpoint,"--json"]);
        children[2].child.emit("close", 0);
        advance(2500);
        socket.emit("keyDown", "cycle", action);
        assert.deepEqual(children[3].args, ["switch",endpoint,"--json"], "a fresh press works after the timeout");
        socket.onclose();
    });
}

test("a routine changing the main input guards it until watch catches up, leaving output available", () => {
    const {socket, children, snapshot} = openPlugin();
    const settings = {routine:"Meeting"};
    socket.emit("willAppear", "r", "routine", {settings});
    socket.emit("willAppear", "input-key", "input");
    socket.emit("willAppear", "out", "output");
    snapshot({input:readyEndpoint(1), output:readyEndpoint(1)});
    socket.emit("keyDown", "r", "routine", {settings});
    socket.emit("keyDown", "input-key", "input");
    socket.emit("keyDown", "out", "output");
    children[1].child.stdout.write('{"data":{"routeToApplication":false,');
    children[1].child.stdout.write('"appliedInputDeviceName":"[device]","appliedOutputDeviceName":null}}');
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["target","mute","output","toggle","--json","--redact"]);
    children[2].child.emit("close", 0);
    socket.emit("keyDown", "input-key", "input");
    assert.equal(children.length, 3);
    snapshot({input:readyEndpoint(2), output:readyEndpoint(1)});
    socket.emit("keyDown", "input-key", "input");
    assert.deepEqual(children[3].args, ["target","mute","input","toggle","--json","--redact"]);
    socket.onclose();
});

for (const mode of ["watch first", "per-app route", "malformed", "oversized"]) {
    test("routine result guard handles " + mode, () => {
        const {socket, children, snapshot} = openPlugin();
        const settings = {routine:"Setup"};
        socket.emit("willAppear", "r", "routine", {settings});
        socket.emit("willAppear", "out", "output");
        snapshot({output:readyEndpoint(1)});
        socket.emit("keyDown", "r", "routine", {settings});
        if (mode === "watch first") snapshot({output:readyEndpoint(2)});
        socket.emit("keyDown", "out", "output");
        const reply = JSON.stringify({data:{routeToApplication:mode === "per-app route", appliedOutputDeviceName:"[device]"}});
        children[1].child.stdout.write(mode === "malformed" ? "{" : mode === "oversized" ? " ".repeat(65536) + reply : reply);
        children[1].child.emit("close", 0);
        if (mode === "watch first" || mode === "per-app route") {
            assert.deepEqual(children[2].args, ["target","mute","output","toggle","--json","--redact"]);
        } else {
            assert.equal(children.length, 2);
        }
        socket.onclose();
    });
}

test("watch arriving before switch completion preserves gestures for the new generation", () => {
    const {socket, children, snapshot} = openPlugin();
    socket.emit("willAppear", "cycle", "switch");
    socket.emit("willAppear", "out", "output", {controller:"Encoder"});
    socket.emit("willAppear", "both", "deafen");
    snapshot({output:readyEndpoint(1, "Desk")});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("dialDown", "out", "output");
    socket.emit("keyDown", "both", "deafen");
    snapshot({output:readyEndpoint(2, "Desk")});
    socket.emit("dialRotate", "out", "output", {ticks:4});
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["target","adjust","output","+8","--json","--redact"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

test("a failed switch clears queued gestures even if its key has disappeared or been reused", () => {
    for (const reused of [false, true]) {
        const {socket, children, requests, snapshot} = openPlugin();
        socket.emit("willAppear", "cycle", "switch");
        socket.emit("willAppear", "out", "output");
        snapshot({output:readyEndpoint(1)});
        socket.emit("keyDown", "cycle", "switch");
        socket.emit("keyDown", "out", "output");
        socket.emit("willDisappear", "cycle", "switch");
        if (reused) socket.emit("willAppear", "cycle", "switch");
        children[1].child.emit("close", 1);
        assert.equal(children.length, 2);
        assert.ok(!requests.some(x => x.event === "showAlert"));
        socket.emit("keyDown", "out", "output");
        assert.deepEqual(children[2].args, ["target","mute","output","toggle","--json","--redact"]);
        socket.onclose();
    }
});

test("an unobserved switch bounds the wait and never replays old presses", () => {
    const {socket, children, snapshot, advance} = openPlugin();
    socket.emit("willAppear", "cycle", "switch");
    socket.emit("willAppear", "out", "output");
    snapshot({output:readyEndpoint(1)});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "out", "output");
    children[1].child.emit("close", 0);
    advance(2499);
    socket.emit("keyDown", "out", "output");
    assert.equal(children.length, 2);
    advance(1);
    socket.emit("keyDown", "out", "output");
    assert.deepEqual(children[2].args, ["target","mute","output","toggle","--json","--redact"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

test("consecutive cycles wait for distinct generations without stalling the main input", () => {
    const {socket, children, snapshot} = openPlugin();
    socket.emit("willAppear", "cycle", "switch");
    socket.emit("willAppear", "out", "output");
    socket.emit("willAppear", "input-key", "input");
    snapshot({output:readyEndpoint(1), input:readyEndpoint(1)});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "input-key", "input");
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["target","mute","input","toggle","--json","--redact"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    snapshot({output:readyEndpoint(2), input:readyEndpoint(1)});
    assert.deepEqual(children[3].args, ["switch","output","--json"]);
    socket.emit("keyDown", "out", "output");
    children[3].child.emit("close", 0);
    assert.equal(children.length, 4);
    snapshot({output:readyEndpoint(3), input:readyEndpoint(1)});
    socket.emit("keyDown", "out", "output");
    assert.deepEqual(children[4].args, ["target","mute","output","toggle","--json","--redact"]);
    socket.onclose();
});

test("a key press can update or clear a routine before the settings notification", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    const old = {settings:{routine:"Old"}}, edited = {settings:{routine:"New"}};
    socket.emit("willAppear", "input-key", "input");
    socket.emit("willAppear", "r", "routine", old);
    snapshot({input:readyEndpoint(1)});
    socket.emit("keyDown", "input-key", "input");
    socket.emit("keyDown", "r", "routine", old);
    socket.emit("keyDown", "r", "routine", edited);
    assert.equal(requests.at(-1).payload.title, "New");
    socket.emit("didReceiveSettings", "r", "routine", edited);
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["routine","run","New","--json","--redact"]);
    socket.emit("keyDown", "r", "routine", edited);
    socket.emit("keyDown", "r", "routine", {settings:{}});
    assert.equal(requests.at(-1).event, "showAlert");
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

test("reusing a context ignores late events from the prior controller and device", () => {
    const {socket, children, snapshot} = openPlugin();
    socket.emit("willAppear", "x", "output", {controller:"Encoder"}, "previous");
    snapshot({});
    socket.emit("willAppear", "x", "routine", {settings:{routine:"New"}});
    socket.emit("willDisappear", "x", "output");
    socket.emit("willDisappear", "x", "routine", {}, "previous");
    socket.emit("keyDown", "x", "routine", {settings:{routine:"Old"}}, "previous");
    assert.equal(children.length, 1);
    socket.emit("keyDown", "x", "routine", {settings:undefined});
    assert.deepEqual(children[1].args, ["routine","run","New","--json","--redact"]);
    socket.onclose();
});

test("late command completion and old watch records cannot affect a reconnected profile", () => {
    const plugin = openPlugin();
    const {socket, children, requests, snapshot} = plugin;
    socket.emit("willAppear", "key", "output");
    snapshot({output:{muted:false,volume:25}});
    socket.emit("keyDown", "key", "output");
    children[0].child.emit("close", 3);
    assert.ok(children[1].child.killed);
    plugin.timer.callback();
    snapshot({output:{muted:false,volume:67}}, 2);
    snapshot({output:{muted:true,volume:25}}, 0);
    assert.equal(requests.at(-1).payload.title, "67%");
    socket.emit("keyDown", "key", "output");
    socket.emit("keyDown", "key", "output");
    children[1].child.emit("close", 3);
    assert.equal(children.length, 4);
    children[3].child.emit("close", 0);
    assert.equal(children.length, 5);
    assert.ok(!requests.some(x => x.event === "showAlert"));
    socket.onclose();
    assert.ok(children[4].child.killed);
    assert.ok(children[2].child.killed);
});

test("device removal, malformed host frames and watch failures leave the plugin recoverable", () => {
    const plugin = openPlugin();
    const {socket, children, requests, snapshot} = plugin;
    for (const data of ["{", "null", "{}", '{"event":"willAppear","context":"x"}'])
        socket.onmessage({data});
    socket.emit("willAppear", "unknown", "other");
    assert.equal(children.length, 0);
    plugin.failSpawn();
    socket.emit("willAppear", "x", "output");
    assert.equal(plugin.timer.delay, 3000);
    plugin.timer.callback();
    snapshot({output:{volume:"invalid"}});
    assert.ok(children[0].child.killed);
    plugin.timer.callback();
    snapshot({output:{volume:27,muted:false}}, 1);
    plugin.failSpawn();
    socket.emit("keyDown", "x", "output");
    assert.equal(requests.at(-1).event, "showAlert");
    socket.emit("willAppear", "y", "input", {}, "second");
    socket.emit("deviceDidDisconnect", undefined, undefined);
    assert.ok(!children[1].child.killed);
    socket.emit("deviceDidDisconnect", undefined, undefined, {}, "second");
    assert.ok(children[1].child.killed);
    assert.equal(plugin.timer, undefined);
});

test("key repeats stay bounded, opposite dial turns cancel and identical state avoids redraws", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    socket.emit("willAppear", "dial", "input", {controller:"Encoder"});
    socket.emit("willAppear", "out", "output");
    const state = {input:{muted:false,volume:70},output:{muted:false,volume:20}};
    snapshot(state);
    const before = requests.length;
    for (let i = 0; i < 50; i++) snapshot(state);
    assert.equal(requests.length, before);
    socket.emit("dialRotate", "dial", "input", {ticks:1});
    for (let i = 0; i < 11; i++) socket.emit("keyDown", "out", "output");
    socket.emit("dialRotate", "dial", "input", {ticks:2});
    socket.emit("keyDown", "out", "output");
    socket.emit("dialRotate", "dial", "input", {ticks:-2});
    assert.equal(requests.filter(x => x.event === "showAlert").length, 1);
    for (let i = 1; i <= 12; i++) children[i].child.emit("close", 0);
    assert.equal(children.length, 13);
    socket.onclose();
});

test("inspector recognizes regional hosts and commits composed routine names once", () => {
    for (const [host, lang, composing, complete] of [
        ["es-MX", "es", "Mu", "Música"],
        ["ko-KR", "ko", "음아", "음악"],
        ["tr-TR", "tr", "İş", "İş görüşmesi"],
        ["pl-PL", "pl", "Głoś", "Głośność"],
        ["hi-IN", "hi", "संग", "संगीत"],
        ["th-TH", "th", "เสี", "เสียง"],
        ["zh-Hant-HK", "zh-TW", "ㄧㄣ", "音樂"],
    ]) {
        const inspector = openInspector(host);
        assert.equal(inspector.documentElement.lang, lang);
        inspector.open();
        const input = inspector.fields.routine;
        input.value = composing;
        input.oninput({isComposing:true});
        assert.equal(inspector.sent.length, 1);
        input.value = complete;
        input.oncompositionend();
        input.oninput({isComposing:false});
        assert.equal(inspector.sent.length, 2);
        assert.equal(inspector.sent.at(-1).payload.routine, complete);
    }
});

test("snapshot deadline recovers a silent startup, then stays idle without polling", () => {
    const plugin = openPlugin();
    plugin.socket.emit("willAppear", "input-key", "input");
    assert.equal(plugin.timer.delay, 12000);
    plugin.timer.callback();
    assert.ok(plugin.children[0].child.killed);
    assert.equal(plugin.timer.delay, 3000);
    plugin.socket.emit("willAppear", "dial", "input", {controller:"Encoder"});
    for (let i = 0; i < 30; i++) plugin.socket.emit("dialRotate", "dial", "input", {ticks:1});
    assert.equal(plugin.children.length, 1, "offline dial turns respect the reconnect delay");
    plugin.timer.callback();
    plugin.snapshot({}, 1);
    assert.equal(plugin.timer, undefined);
    plugin.socket.onclose();
});

test("a stalled command never replays stale turns and a fresh turn still works", () => {
    const {socket, snapshot, children, advance, requests} = openPlugin();
    socket.emit("willAppear", "dial", "output", {controller:"Encoder"});
    snapshot({output:{generation:2,volume:40,muted:false}});
    socket.emit("dialDown", "dial", "output");
    socket.emit("dialRotate", "dial", "output", {ticks:8});
    advance(3000);
    socket.emit("dialRotate", "dial", "output", {ticks:1});
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["target","adjust","output","+2","--json","--redact"]);
    assert.equal(requests.at(-1).event, "showAlert");
    socket.onclose();
});

test("all feedback languages work without letting action settings select a resource path", () => {
    const cases = [
        ["en", "en", "Routine"], ["es", "es", "Rutina"], ["de", "de", "Routine"],
        ["fr", "fr", "Routine"], ["pt_BR", "pt-BR", "Rotina"], ["ru","ru","Сценарий"],
        ["zh_CN","zh-CN","规则"], ["ja","ja","ルーチン"],
        ["it","it","Routine"], ["ar","ar","روتين"], ["ko","ko","루틴"], ["tr","tr","Rutin"],
        ["hi", "hi", "रूटीन"], ["id", "id", "Rutinitas"], ["uk", "uk", "Сценарій"],
        ["pl", "pl", "Procedura"], ["th", "th", "กิจวัตร"], ["zh_TW", "zh-TW", "規則"],
    ];
    const options = openInspector("en").fields.language.options;
    assert.deepEqual(options.map(option => option.value), ["", ...locales]);
    assert.deepEqual(options.slice(1).map(option => option.lang), locales.map(code => code.replace("_", "-")));
    assert.deepEqual(cases.map(([code]) => code).sort(), [...locales].sort());
    for (const [code, language, caption] of cases) {
        const inspector = openInspector("en", {feedbackLanguage: code});
        assert.equal(inspector.documentElement.lang, language);
        assert.equal(inspector.documentElement.dir, code === "ar" ? "rtl" : "ltr");
        assert.equal(inspector.fields.caption.textContent, caption);
        if (code === "en") continue;
        const resource = require(path.join(dir, code + ".json"));
        assert.deepEqual(languageForHost(JSON.stringify({application:{language}})), resource.Localization);
        for (const name of Object.keys(require(path.join(dir, "es.json")).Localization)) assert.ok(resource.Localization[name]);
        for (const action of manifest.Actions) {
            assert.ok(resource[action.UUID].Name);
            assert.equal(action.PropertyInspectorPath, "routine.html");
            if (action.Encoder) {
                for (const key of Object.keys(action.Encoder.TriggerDescription))
                    assert.ok(resource[action.UUID].Encoder.TriggerDescription[key]);
            }
        }
    }
    assert.equal(languageForHost("{}", "../../elsewhere"), undefined);
    assert.equal(languageForHost('{"application":{"language":"zz-ZZ"}}'), undefined);
    for (const language of ["zh_TW", "zh-Hant", "zh-HK", "zh-MO", "zh_Hant_TW"]) {
        assert.equal(languageForHost(JSON.stringify({application:{language}})).Offline, "未連線");
    }
    for (const language of ["zh", "zh-Hans", "zh-SG", "zh-Hans-HK"]) {
        assert.equal(languageForHost(JSON.stringify({application:{language}})).Offline, "未连接");
    }
    const input = openInspector("es", {custom:true}, "input");
    input.open();
    assert.equal(input.fields.routine.hidden, true);
    input.fields.language.value = "pt_BR";
    input.fields.language.onchange();
    assert.equal(input.documentElement.lang, "pt-BR");
    assert.deepEqual(input.sent.at(-1).payload, {custom:true, feedbackLanguage:"pt_BR"});
});

test("feedback follows regional hosts and overrides without changing user text", () => {
    const settings = {routine:"Studio 1", caption:"مكتب 2"};
    const ui = openInspector("ar-SA", settings);
    ui.open();
    assert.equal(ui.documentElement.dir, "rtl");
    assert.equal(ui.fields.languageLabel.textContent, "اللغة");
    ui.fields.language.value = "it";
    ui.fields.language.onchange();
    assert.equal(ui.documentElement.dir, "ltr");
    assert.equal(ui.fields.languageLabel.textContent, "Lingua");
    assert.deepEqual(ui.sent.at(-1).payload, {...settings, feedbackLanguage:"it"});
    ui.fields.language.value = "";
    ui.fields.language.onchange();
    assert.equal(ui.documentElement.dir, "rtl");
    assert.deepEqual(ui.sent.at(-1).payload, settings);
    for (const [language, expected] of [["it_IT", "Silenziato"], ["ar-EG", "مكتوم"], ["ko-KR", "음소거됨"], ["tr_TR", "Sessizde"]]) {
        const strings = languageForHost(JSON.stringify({application:{language}}));
        assert.equal(label("input", {input:{volume:20, muted:true}}, {}, strings), expected + "\n20%");
        assert.equal(label("routine", {}, settings, strings), settings.caption);
        assert.equal(label("switch", {}, {}, strings), strings["No output"]);
        assert.equal(label("switchinput", {}, {}, strings), strings["No input"]);
    }
});

test("routine status is independent of the display title, commands and stream updates", () => {
    const {socket,requests,children,snapshot} = openPlugin();
    const settings = {routine:"session-id", caption:"Studio"};
    socket.emit("willAppear","key","routine",{settings});
    const image = () => requests.findLast(message => message.event === "setImage").payload.image;
    const title = () => requests.findLast(message => message.event === "setTitle").payload.title;
    snapshot({automaticPaused:true});
    assert.equal(image(), "images/routine-paused.svg");
    assert.equal(title(), "Studio");
    snapshot({routines:["SESSION-ID"]});
    assert.equal(image(), "images/routine-active.svg");
    snapshot({routines:["SESSION-ID"],duckingRoutines:["session-id"]});
    assert.equal(image(), "images/routine-ducking.svg");
    const count = requests.length;
    snapshot({output:{volume:38},routines:["SESSION-ID"],duckingRoutines:["session-id"]});
    assert.equal(requests.length,count);
    socket.emit("didReceiveSettings","key","routine",{settings:{...settings,caption:"Video"}});
    assert.equal(title(),"Video");
    assert.equal(image(),"images/routine-ducking.svg");
    socket.emit("keyDown","key","routine",{settings});
    assert.deepEqual(children[1].args,["routine","run","session-id","--json","--redact"]);
    snapshot({routines:["SESSION-ID"],duckingRoutines:[]});
    assert.equal(image(),"images/routine-active.svg");
    snapshot({routines:["other"],duckingRoutines:["other"]});
    assert.equal(image(),"images/routine-key.svg");
    for(const request of requests.filter(message=>message.event==="setImage"))
        assert.ok(existsSync(path.join(dir,request.payload.image)));
    snapshot({routines:[],duckingRoutines:["other"]});
    assert.equal(title(),"Sin conexión");
    socket.onclose();
});

test("an inspector title edit never changes the routine selector", () => {
    const inspector = openInspector("en",{routine:"abc"});
    inspector.open();
    inspector.fields.title.value = "Studio";
    inspector.fields.title.oninput();
    assert.deepEqual(inspector.sent.at(-1).payload,{routine:"abc",caption:"Studio"});
    inspector.fields.title.value = "";
    inspector.fields.title.oninput();
    assert.deepEqual(inspector.sent.at(-1).payload,{routine:"abc"});
});

test("application commands require explicit selectors and keep paths and group IDs off the keys", () => {
    const path = "C:\\Program Files\\A & B\\Demo.exe";
    const app = {scope:"app", app:path};
    assert.deepEqual(command("application", "keyDown", app), ["target","mute",path,"toggle"]);
    assert.deepEqual(command("application", "keyDown", {...app,press:"up"}), ["target","adjust",path,"+2"]);
    assert.deepEqual(command("application", "dialRotate", {...app,app:"Foo_0123abc!Bar"}, -2),
        ["target","adjust","Foo_0123abc!Bar","-4"]);
    assert.deepEqual(command("application", "dialDown", {...app,press:"on"}), ["target","mute",path,"toggle"]);
    assert.equal(label("application", {}, app), "App\nToggle mute");
    assert.equal(label("application", {}, {...app,caption:"Game\r\nChat",press:"on"}), "Game Chat\nMute");
    assert.equal(label("application", {}, {scope:"group",group:"a".repeat(32),press:"down"}), "Group\nVol −");
    for (const bad of [null, "foreground", "demo.exe", "C:\\bad\r.exe", "--inject_a!b", "C:\\?.exe", ["C:\\test.exe"]])
        assert.equal(command("application", "keyDown", {scope:"app", app:bad}), null);
    for (const settings of [null, {}, [], {scope:"group",group:"Games"}, {scope:"group",group:"0".repeat(32)}, {...app,press:null}, {...app,press:"constructor"}])
        assert.equal(command("application", "keyDown", settings), null);
    for (const malformed of [null, [], "up"]) assert.equal(label("output",{},malformed), "Unavailable");
    assert.equal(command("output", "keyDown", {press:""}), null);
    assert.equal(command("mix", "keyDown", {balance:"constructor"}), null);
    assert.equal(command("open", "keyDown", {window:"__proto__"}), null);
    assert.equal(command("open", "dialDown"), null);
    assert.deepEqual(command("open","keyDown",{window:"media"}), ["media","open"]);
    for (const name of ["mixer","picker","routines","routing","mix","settings"])
        assert.deepEqual(command("open","keyDown",{window:name}), ["open",name]);
});

test("a malformed dial selector cannot toggle mute while showing unavailable", () => {
    const plugin = openPlugin();
    const {socket,children,requests} = plugin;
    for (const action of ["application", "output"]) {
        const settings = {scope:"foreground",press:null,feedbackLanguage:"en"};
        socket.emit("willAppear", action, action, {settings,controller:"Encoder"});
        plugin.snapshot({output:{volume:70,muted:false}});
        assert.equal(requests.at(-1).payload.value, "Unavailable");
        socket.emit("dialDown", action, action, {settings});
        assert.equal(requests.at(-1).event, "showAlert");
        assert.equal(children.length, 1);
    }
});

test("a saved group is selected by ID only and a changed target discards pending turns", () => {
    const plugin = openPlugin();
    const {socket,children,requests} = plugin;
    const group = "a".repeat(32), settings = {scope:"group",group};
    socket.emit("willAppear","dial","application",{settings,controller:"Encoder"});
    plugin.snapshot({});
    assert.equal(children.length, 1);
    socket.emit("dialRotate","dial","application",{settings,ticks:1});
    socket.emit("dialRotate","dial","application",{settings,ticks:3});
    assert.deepEqual(children[1].args, ["app","group","adjust","id:"+group,"+2","--json","--redact"]);
    const newSettings = {scope:"group",group:"b".repeat(32)};
    socket.emit("didReceiveSettings","dial","application",{settings:newSettings});
    children[1].child.emit("close",0);
    assert.equal(children.length, 2);
    socket.emit("dialDown","dial","application",{settings:newSettings});
    assert.deepEqual(children[2].args, ["app","group","mute","id:"+newSettings.group,"toggle","--json","--redact"]);
    children[2].child.emit("close",5);
    assert.equal(requests.at(-1).event,"showAlert");
    assert.ok(!JSON.stringify(requests).includes(group));
});

test("the inspector requests saved groups only on demand, edits targets safely and localizes all controls", () => {
    const group = "a".repeat(32);
    for (const locale of locales) {
        for (const [action, control] of [["open","window"],["mix","balance"],["application","scope"],["output","press"]]) {
            const ui = openInspector(locale, {}, action);
            const selector = ui.fields[control];
            assert.ok(!selector.hidden && ui.fields[control+"Label"].textContent);
            for (const option of selector.options) assert.ok(option.textContent);
            ui.open();
            assert.equal(ui.sent.length,1);
            ui.close();
            assert.ok(selector.disabled);
        }
        const ui = openInspector(locale,{scope:"app",app:"C:\\demo.exe"},"application");
        ui.open();
        assert.ok(ui.fields.hint.textContent && !ui.fields.hint.hidden);
        ui.fields.scope.value = "group";
        ui.fields.scope.onchange();
        assert.deepEqual(ui.sent[1].payload,{scope:"group"});
        assert.equal(ui.sent[2].event,"sendToPlugin");
        ui.groups([{id:group,name:"<game>"}]);
        assert.equal(ui.fields.group.options[1].textContent,"<game>");
        assert.equal(ui.fields.group.value,"");
        ui.fields.group.value = group;
        ui.fields.group.onchange();
        assert.deepEqual(ui.sent.at(-1).payload,{scope:"group",group});
        ui.fields.scope.value = "foreground";
        ui.fields.scope.onchange();
        assert.deepEqual(ui.sent.at(-1).payload,{scope:"foreground"});
        ui.fields.scope.value = "group";
        ui.fields.scope.onchange();
        ui.groups(null);
        assert.ok(ui.fields.group.disabled && !ui.fields.hint.hidden && ui.fields.hint.textContent);
    }
});

test("app inspector accepts Explorer paths without interpreting arguments or silently replacing missing groups", () => {
    const ui = openInspector("en", {scope:"app"}, "application");
    ui.open();
    const app = ui.fields.app;
    app.value = '"C:\\Program Files\\My Player.exe"';
    app.oninput();
    assert.equal(ui.sent.at(-1).payload.app, "C:\\Program Files\\My Player.exe");
    assert.equal(app.value, ui.sent.at(-1).payload.app);
    app.value = '"C:\\Player.exe" /flag';
    app.oninput();
    assert.equal(ui.sent.at(-1).payload.app, '"C:\\Player.exe" /flag');
    ui.close();
    const saved = openInspector("en", {scope:"group", group:"a".repeat(32)}, "application");
    saved.open();
    saved.groups([{id:"b".repeat(32),name:"Another group"}]);
    assert.equal(saved.fields.group.value, "");
    assert.ok(!saved.fields.group.disabled && !saved.fields.hint.hidden);
    assert.equal(saved.fields.hint.textContent, saved.fields.group.options[0].textContent);
    assert.ok(!saved.sent.some(message => message.event === "setSettings"));
});

test("group discovery exposes only valid IDs and names to the requesting inspector", () => {
    const {socket,children,requests} = openPlugin();
    const group = {id:"a".repeat(32),name:"Games"};
    const lookup = () => socket.emit("sendToPlugin","pi","application",{request:"groups"});
    lookup();
    assert.deepEqual(children[0].args, ["app","group","list","--json"]);
    children[0].child.stdout.write(JSON.stringify({data:{groups:[{...group,members:2,extra:"private"},{id:"bad",name:"apps"}]}}));
    children[0].child.emit("close",0);
    assert.deepEqual(requests.at(-1), {event:"sendToPropertyInspector",context:"pi",payload:{groups:[group]}});
    lookup();
    children[1].child.stdout.write("oversized".repeat(30000));
    children[1].child.emit("close",0);
    assert.equal(requests.at(-1).payload.groups, null);
    lookup();
    children[2].child.emit("error",new Error());
    assert.equal(requests.at(-1).payload.groups, null);
});

test("mix dials coalesce turns, reset on push, follow offset and stop when the pair disappears", () => {
    const plugin = openPlugin();
    const {socket,children,requests} = plugin;
    const settings = {feedbackLanguage:"en"};
    socket.emit("willAppear","dial","mix",{settings,controller:"Encoder"});
    for (const mixOffset of [undefined, null, 2.5, 101, "0"]) {
        plugin.snapshot({mixOffset});
        socket.emit("dialDown","dial","mix",{settings});
        assert.equal(requests.at(-1).event,"showAlert");
    }
    assert.equal(children.length,1);
    plugin.snapshot({mixOffset:-5});
    assert.deepEqual(requests.at(-1).payload, {title:"Mix balance",value:"◀ 5"});
    socket.emit("dialDown","dial","mix",{settings});
    assert.deepEqual(children[1].args,["mix","reset","--json","--redact"]);
    for (const ticks of [7, -2, 1]) socket.emit("dialRotate","dial","mix",{settings,ticks});
    children[1].child.emit("close",0);
    assert.deepEqual(children[2].args,["mix","adjust","+12","--json","--redact"]);
    socket.emit("dialDown","dial","mix",{settings});
    plugin.snapshot({mixOffset:null});
    children[2].child.emit("close",0);
    assert.equal(children.length,3);
});

test("queued mix turns can cross center without losing movement to the CLI step limit", () => {
    const plugin = openPlugin();
    const {socket, children} = plugin;
    socket.emit("willAppear", "dial", "mix", {controller:"Encoder"});
    plugin.snapshot({mixOffset:-100});
    for (const ticks of [1, 35, 40]) socket.emit("dialRotate", "dial", "mix", {ticks});
    for (const [index, delta] of ["+2", "+70", "+80"].entries()) {
        assert.deepEqual(children[index + 1].args, ["mix", "adjust", delta, "--json", "--redact"]);
        children[index + 1].child.emit("close", 0);
    }
    assert.equal(children.length, 4);
});

test("a foreground action never waits behind a command that could change focus", () => {
    const plugin = openPlugin();
    const {socket,children,requests} = plugin;
    const settings = {scope:"foreground",press:"down"};
    socket.emit("willAppear","a","application",{settings});
    socket.emit("willAppear","b","open");
    plugin.snapshot({});
    socket.emit("keyDown","b","open");
    socket.emit("keyDown","a","application",{settings});
    assert.equal(requests.at(-1).event,"showAlert");
    children[1].child.emit("close",0);
    assert.equal(children.length,2);
    socket.emit("keyDown","a","application",{settings});
    assert.deepEqual(children[2].args,["target","adjust","foreground","-2","--json","--redact"]);
});

test("phone keys follow confirmed levels, including changes while muted, without speculative redraws", () => {
    const {socket, requests, snapshot, children} = openPlugin();
    const keys = ["down", "toggle", "up"];
    const emit = (event, press) => socket.emit(event, press, "output", {settings:{press, feedbackLanguage:"en"}});
    keys.forEach(press => emit("willAppear", press));
    const shown = (key, event = "setTitle") => requests.findLast(r => r.context === key && r.event === event)?.payload;
    const levels = (volume, muted) => snapshot({output:{generation:1, volume, muted}});
    levels(100, false);
    const initial = requests.length;
    emit("keyDown", "down");
    children[1].child.emit("close", 0);
    levels(100, false);
    assert.equal(requests.length, initial);
    for (const [volume, muted] of [[98,false], [100,false], [100,true], [98,true], [98,false], [0,false]]) {
        levels(volume, muted);
        for (const key of keys) {
            const title = shown(key).title;
            assert.equal(title.split("\n").at(-1), volume+"%");
            if (key === "toggle") assert.equal(title.includes("Muted"), muted);
            else {
                assert.equal(title.split("\n")[0], key === "up" ? "Vol +" : "Vol −");
                const icon = shown(key, "setImage").image;
                assert.equal(icon, "images/output-"+key+(muted ? "-muted" : "")+".svg");
                assert.ok(existsSync(path.join(dir, icon)));
            }
        }
        assert.equal(shown("toggle", "setImage").image, muted ? "images/output-muted.svg" : "images/output-key.svg");
    }
    assert.equal(requests.filter(r => r.event === "setImage" && r.context === "down").length, 3);
    snapshot({output:null});
    for (const key of keys) assert.equal(shown(key).title, "Unavailable");
});

test("configurable keys use distinct bundled icons and never turn a selector into an image path", () => {
    const {socket, requests, snapshot} = openPlugin();
    const icons = new Set();
    function checkIcon(context) {
        const image = requests.findLast(r => r.context === context && r.event === "setImage").payload.image;
        assert.match(image, /^images\/[a-z-]+\.svg$/);
        const svg = readFileSync(path.join(dir, image), "utf8");
        const large = readFileSync(path.join(dir, image.replace(".svg","@2x.svg")), "utf8");
        assert.equal(large, svg.replace('width="72" height="72"', 'width="144" height="144"'));
        assert.ok(!icons.has(svg), image);
        icons.add(svg);
    }
    for (const action of ["input","output","application","mix","open"]) {
        const field = action === "mix" ? "balance" : action === "open" ? "window" : "press";
        const selector = openInspector("en", {}, action).fields[field];
        assert.equal(selector.hidden, false);
        for (const {value} of selector.options) {
            const settings = {[field]:value, scope:"foreground"};
            const context = action + value;
            socket.emit("willAppear", context, action, {settings});
            checkIcon(context);
        }
        socket.emit("willAppear", action, action, {settings:{[field]:"../../invalid"}});
        assert.equal(requests.findLast(r => r.context === action && r.event === "setImage").payload.image,
            "images/" + action + "-key.svg");
    }
    assert.equal(icons.size,25);
    socket.emit("willAppear","deafen","deafen");
    checkIcon("deafen");
    snapshot({deafen:true,input:{muted:true,volume:30},output:{muted:true,volume:20}});
    checkIcon("deafen");
    snapshot({deafen:true,deafenPartial:true,input:{muted:true,volume:30},output:{muted:true,volume:20}});
    checkIcon("deafen");
    for (const endpoint of ["input","output"])
        for (const mode of ["up","down","toggle"]) checkIcon(endpoint + mode);
});

test("primary controls stay independent of scope mute and partial Deafen is never reported as complete", () => {
    const {socket,requests,snapshot,children} = openPlugin();
    for (const action of ["input","output","deafen"])
        socket.emit("willAppear",action,action,{settings:{feedbackLanguage:"en"}});
    const shown = (key, event = "setTitle") => requests.findLast(r => r.context === key && r.event === event).payload;
    const input = {volume:41, muted:true, scopeMute:"partial"};
    const output = {volume:89, muted:false, scopeMute:"unavailable"};
    snapshot({input,output,deafen:false});
    assert.equal(shown("input").title, "Muted\n41%");
    assert.equal(shown("output").title, "89%");
    assert.equal(shown("deafen").title, "Deafen");
    const count = requests.length;
    snapshot({input:{...input,scopeMute:"muted"},output,deafen:false});
    assert.equal(requests.length, count);

    const both = {input,output:{...output,muted:true},deafen:true};
    snapshot(both);
    assert.equal(shown("deafen").title, "Deafened");
    snapshot({...both,deafenPartial:true});
    assert.equal(shown("deafen").title, "Partial");
    assert.equal(shown("deafen","setImage").image, "images/deafen-partial.svg");
    socket.emit("keyDown","deafen","deafen");
    assert.deepEqual(children[1].args, ["mute","deafen","toggle","--json","--require-running"]);
    children[1].child.emit("close",1);
    assert.equal(requests.at(-1).event,"showAlert");
    assert.equal(shown("deafen").title,"Partial");
    snapshot({...both,deafenPartial:false});
    assert.equal(shown("deafen").title,"Deafened");
    snapshot({...both,deafenPartial:"false"});
    assert.equal(shown("deafen").title,"Offline");
    assert.ok(children[0].child.killed);
});

test("every inspector language explains primary and all-default coverage separately", () => {
    for (const locale of locales) {
        const hints = ["input","output","deafen"].map(action => {
            const hint = openInspector(locale, {}, action).fields.hint;
            assert.equal(hint.hidden,false);
            assert.ok(hint.textContent);
            return hint.textContent;
        });
        assert.equal(new Set(hints).size, 3);
        const strings = languageForHost("{}",locale);
        const partial = label("deafen",{deafen:true,deafenPartial:true},{},strings);
        assert.ok(partial && partial !== label("deafen",{deafen:true},{},strings));
        if (locale !== "en") {
            assert.ok(strings.Partial);
            assert.ok(strings.Input && strings.Output);
            assert.notEqual(strings.Input, strings.Output);
        }
    }
});

test("main input keys use mute-preserving volume steps, explicit mute and live feedback", () => {
    const {socket, requests, children, snapshot} = openPlugin();
    const settings = {press:"down",feedbackLanguage:"en"};
    socket.emit("willAppear","input-key","input",{settings});
    snapshot({input:{muted:true,volume:42,generation:1}});
    const shown = event => requests.findLast(r => r.context === "input-key" && r.event === event).payload;
    assert.equal(shown("setImage").image, "images/input-down-muted.svg");
    socket.emit("keyDown","input-key","input",{settings});
    assert.deepEqual(children[1].args, ["target","adjust","input","-2","--json","--redact"]);
    assert.equal(shown("setTitle").title,"Vol −\n42%");
    snapshot({input:{muted:true,volume:40,generation:1}});
    assert.equal(shown("setTitle").title,"Vol −\n40%");
    socket.emit("keyDown","input-key","input",{settings});
    socket.emit("didReceiveSettings","input-key","input",{settings:{press:"off"}});
    children[1].child.emit("close",0);
    assert.equal(children.length,2, "a queued volume step must not become an unmute");
    socket.emit("keyDown","input-key","input",{settings:{press:"off"}});
    assert.deepEqual(children[2].args,["target","mute","input","off","--json","--redact"]);
    children[2].child.emit("close",0);
    for (const invalid of [null, [], {press:null}, {press:"other"}])
        socket.emit("keyDown","input-key","input",{settings:invalid});
    assert.equal(children.length,3);
    assert.deepEqual(command("input","keyDown",{press:"up"}),["target","adjust","input","+2"]);
    assert.deepEqual(command("input","keyDown",{press:"on"}),["target","mute","input","on"]);
    assert.deepEqual(command("input","dialDown",{press:"off"}),["target","mute","input","toggle"]);
    for (const locale of locales) {
        const ui = openInspector(locale, {}, "input");
        assert.ok(ui.fields.press.options.every(o => o.textContent));
    }
});

test("endpoint dials show muted levels without replacing the dial image", () => {
    const {socket, requests, snapshot} = openPlugin();
    socket.emit("willAppear","input-key","input",{controller:"Encoder",settings:{feedbackLanguage:"en"}});
    socket.emit("willAppear","dial","output",{controller:"Encoder",settings:{feedbackLanguage:"en"}});
    snapshot({input:{muted:true,volume:52},output:{muted:true,volume:98}});
    assert.deepEqual(requests.findLast(r => r.context === "input-key").payload, {title:"Muted",value:"52%"});
    assert.deepEqual(requests.findLast(r => r.context === "dial").payload, {title:"Muted",value:"98%"});
    assert.ok(!requests.some(r => r.event === "setImage"));
    for (const mode of ["toggle","on","off"]) {
        assert.deepEqual(command("output","keyDown",{press:mode}), ["target","mute","output",mode]);
    }
    assert.deepEqual(command("output","dialDown",{press:"off"}), ["target","mute","output","toggle"]);
});

test("six-key mobile pilot shares one watch, dispatches the selected actions and drops queued taps on disconnect", () => {
    const plugin = openPlugin();
    const {socket,children} = plugin;
    const keys = [
        ["output",{press:"down"},["target","adjust","output","-2","--json","--redact"]],
        ["output",{press:"toggle"},["target","mute","output","toggle","--json","--redact"]],
        ["output",{press:"up"},["target","adjust","output","+2","--json","--redact"]],
        ["mix",{balance:"left"},["mix","adjust","-5","--json","--redact"]],
        ["mix",{balance:"reset"},["mix","reset","--json","--redact"]],
        ["mix",{balance:"right"},["mix","adjust","+5","--json","--redact"]],
    ];
    const draw = event => keys.forEach(([action,settings], i) => socket.emit(event,"k"+i,action,{settings},"phone"));
    draw("willAppear");
    plugin.snapshot({output:{volume:20,muted:false},mixOffset:0});
    draw("keyDown");
    for (let i=0; i<keys.length; i++) {
        assert.deepEqual(children[i+1].args,keys[i][2]);
        children[i+1].child.emit("close",0);
    }
    draw("keyDown");
    socket.emit("deviceDidDisconnect","unused","unused",{},"phone");
    assert.equal(children.length,8);
    assert.ok(children[0].child.killed && children[7].child.killed);
    // Mobile can reconnect without willAppear, and each key replies separately.
    socket.emit("deviceDidConnect","unused","unused",{},"phone");
    const refreshes = plugin.requests.filter(r => r.event === "getSettings");
    assert.deepEqual(refreshes.map(r => r.context).sort(), keys.map((_, i) => "k"+i));
    draw("keyDown");
    assert.equal(children.length,8, "stale taps cannot restart the watch");
    for (let i = keys.length - 1; i >= 0; i--) {
        const [action, settings] = keys[i];
        socket.emit("didReceiveSettings", "k"+i, action, {controller:"Keypad", settings}, "phone");
    }
    assert.deepEqual(children[8].args, ["watch","--json"]);
    plugin.requests.length = 0;
    plugin.snapshot({output:{volume:98,muted:false},mixOffset:5},8);
    assert.equal(children.length,9, "one fresh watch and no replayed commands");
    const titles = plugin.requests.filter(r => r.event === "setTitle");
    assert.equal(titles.length, keys.length);
    keys.forEach(([action], i) => {
        const title = titles.find(r => r.context === "k"+i)?.payload.title;
        assert.equal(title?.split("\n").at(-1), action === "mix" ? "▶ 5" : "98%");
    });
    socket.emit("keyDown","k4","mix",{settings:{balance:"reset"}},"phone");
    assert.deepEqual(children[9].args,keys[4][2]);
});

test("reconnecting a phone refreshes its key without replaying taps or disrupting another deck", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    const phone = event => socket.emit(event, "mobile", "output", {settings:{press:"down"}}, "phone");
    socket.emit("willAppear", "desktop", "input");
    phone("willAppear");
    snapshot({input:readyEndpoint(1), output:{volume:40, muted:false}});
    socket.emit("keyDown", "desktop", "input");
    assert.deepEqual(children[1].args, ["target","mute","input","toggle","--json","--redact"]);
    phone("keyDown"); // Queued behind the other deck's command.
    socket.onmessage({data:JSON.stringify({event:"deviceDidDisconnect", device:"phone"})});
    phone("keyDown"); // Late event for the removed context.
    assert.equal(children.length, 2);
    assert.ok(children.every(({child}) => !child.killed));
    children[1].child.emit("close", 0);
    snapshot({output:{volume:24, muted:false}});
    requests.length = 0;
    phone("willAppear");
    assert.equal(children.length, 2);
    const title = requests.find(r => r.context === "mobile" && r.event === "setTitle")?.payload.title;
    assert.equal(title?.split("\n").at(-1), "24%");
    phone("keyDown");
    assert.equal(children.length, 3);
    assert.deepEqual(children[2].args, ["target","adjust","output","-2","--json","--redact"]);
});

test("mobile reconnect without willAppear verifies current settings before accepting taps", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    const device = event => socket.onmessage({data:JSON.stringify({event, device:"phone"})});
    const key = (event, media) => socket.emit(event, "step", "media", {controller:"Keypad", settings:{media}}, "phone");
    key("willAppear", "play");
    snapshot({seekStepSeconds:10});
    device("deviceDidDisconnect");
    assert.ok(children[0].child.killed);
    key("didReceiveSettings", "play");
    device("deviceDidConnect");
    device("deviceDidConnect");
    assert.deepEqual(requests.filter(r => r.event === "getSettings"), [{event:"getSettings", context:"step"}]);
    key("keyDown", "play");
    socket.emit("didReceiveSettings", "step", "media", {}, "other");
    socket.emit("didReceiveSettings", "step", "output", {}, "phone");
    socket.emit("didReceiveSettings", "step", "media", {settings:null}, "phone");
    assert.equal(children.length, 1);
    key("didReceiveSettings", "cycle-step");
    assert.deepEqual(children[1].args, ["watch", "--json"]);
    snapshot({seekStepSeconds:30}, 1);
    assert.equal(requests.filter(r => r.event === "setTitle").at(-1).payload.title, "30s");
    assert.equal(children.length, 2);
    key("keyDown", "cycle-step");
    assert.deepEqual(children[2].args, ["media", "seek", "cycle", "--require-running"]);
});

test("disconnect, removal and replacement invalidate pending mobile settings", () => {
    const {socket, children, requests} = openPlugin();
    const device = event => socket.onmessage({data:JSON.stringify({event, device:"phone"})});
    const key = event => socket.emit(event, "open", "open", {settings:{window:"mixer"}}, "phone");
    key("willAppear");
    device("deviceDidDisconnect");
    device("deviceDidConnect");
    device("deviceDidDisconnect");
    key("didReceiveSettings");
    assert.equal(children.length, 1);
    device("deviceDidConnect");
    key("willDisappear");
    key("didReceiveSettings");
    device("deviceDidConnect");
    assert.equal(requests.filter(r => r.event === "getSettings").length, 2);
    assert.equal(children.length, 1);
    key("willAppear");
    device("deviceDidDisconnect");
    device("deviceDidConnect");
    socket.emit("willAppear", "open", "input", {}, "other");
    key("didReceiveSettings");
    key("keyDown");
    assert.equal(children.length, 3);
    assert.ok(!children[2].child.killed);
});
