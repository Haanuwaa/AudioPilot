"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const { EventEmitter } = require("node:events");
const { PassThrough } = require("node:stream");
const { readFileSync, existsSync } = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const dir = path.join(__dirname, "com.haanuwaa.audiopilot.sdPlugin");
const { command, label, languageForHost } = require(path.join(dir, "plugin.js"));
const manifest = require(path.join(dir, "manifest.json"));

test("each declared action has a key image and a supported command", () => {
    for (const action of manifest.Actions) {
        assert.ok(existsSync(path.join(dir, action.States[0].Image + ".svg")));
        assert.ok(command(action.UUID.split(".").pop(), "keyDown", { routine: "Desk" }));
    }
});

test("rapid dial input is bounded and mute only handles the press edge", () => {
    assert.deepEqual(command("input", "dialRotate", {}, -100), ["volume","adjust","mic","-100"]);
    assert.deepEqual(command("output", "dialRotate", {}, 4), ["volume","adjust","master","+8"]);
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
    assert.equal(label("output", { output: {volume: 30, muted: true} }), "Muted");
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
    assert.equal(label("input", {input:{volume:15, muted:true}}, {}, strings), "Silenciado");
    assert.equal(label("routine", {routines:["abc"]}, {routine:"abc"}, strings), "abc");
    assert.equal(label("routine", {}, {routine:"Muted"}, strings), "Muted");
    assert.equal(label("switch", {output:{device:"Output"}}, {}, strings), "Output");
    for (const info of [undefined, "bad", '{"application":{"language":"it"}}'])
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
    assert.deepEqual(children[1].args, ["mute","mic","toggle","--json"]);
    socket.emit("keyDown", "key1", "input");
    socket.emit("willDisappear", "key1", "input");
    children[1].child.emit("close", 0);
    assert.equal(children.length, 2, "a hidden key cannot run queued commands");
    assert.ok(!children[0].child.killed);
    socket.emit("willAppear", "dial", "input", { controller: "Encoder" });
    assert.ok(requests.some(x => x.event === "setFeedback" && x.payload.value === "17%"));
    socket.emit("didReceiveSettings", "dial", "input", { settings: { feedbackLanguage: "ja" } });
    assert.deepEqual(requests.at(-1).payload, { title: "マイク", value: "17%" });
    socket.emit("dialRotate", "dial", "input", { ticks: 3 });
    socket.emit("dialRotate", "dial", "input", { ticks: 5 });
    socket.emit("dialRotate", "dial", "input", { ticks: -1 });
    assert.deepEqual(children[2].args, ["volume","adjust","mic","+6","--json"]);
    children[2].child.emit("close", 0);
    assert.deepEqual(children[3].args, ["volume","adjust","mic","+8","--json"]);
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

function openInspector(language, settings, actionName = "routine") {
    const action = manifest.Actions.find(item => item.UUID === manifest.UUID + ".routine");
    const html = readFileSync(path.join(dir, action.PropertyInspectorPath), "utf8");
    const documentElement = {lang: "en"};
    const options = [...html.match(/<select id="media" hidden>([\s\S]*?)<\/select>/)[1]
        .matchAll(/<option value="([^"]+)"/g)].map(([,value]) => ({value}));
    const fields = {media: {hidden:true, options}, mediaLabel: {hidden:true}, routine: {hidden:true}, title:{}, titleLabel:{}, caption: {}, hint: {}, status: {hidden: true}, language:{}, languageLabel:{}};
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
    for (const locale of ["en", "es", "de", "fr", "pt_BR", "ru", "ja", "zh_CN"]) {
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

test("cycle seek step is distinct from cycle player in all eight inspector languages", () => {
    const names = {
        en: "Cycle seek step", de: "Sprungweite wechseln", es: "Cambiar intervalo", fr: "Changer de pas",
        ja: "シーク幅を切り替え", pt_BR: "Alternar intervalo", ru: "Сменить шаг перемотки", zh_CN: "切换跳转步长",
    };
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
    const prefix = "123456789012";
    assert.equal(label("switch", {output:{device:prefix + "👩‍💻work"}}), prefix + "👩‍💻");
    assert.equal(label("routine", {}, {routine:prefix + "e\u0301nd"}), prefix + "e\u0301");
});

test("device replacement discards stale queued audio gestures but keeps other endpoints", () => {
    const { socket, children, snapshot } = openPlugin();
    socket.emit("willAppear", "mic", "input", {controller:"Encoder"});
    socket.emit("willAppear", "out", "output");
    socket.emit("willAppear", "both", "deafen");
    snapshot({input:{generation:1,device:"Mic"}, output:{generation:1}});
    socket.emit("keyDown", "out", "output");
    socket.emit("dialRotate", "mic", "input", {ticks:3});
    socket.emit("dialDown", "mic", "input");
    socket.emit("keyDown", "both", "deafen");
    socket.emit("keyDown", "out", "output");
    snapshot({input:{generation:2,device:"Mic"}, output:{generation:1}});
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["mute","sound","toggle","--json"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

for (const [action, endpoint, other, mute] of [
    ["switch", "output", "input", "mic"],
    ["switchinput", "input", "output", "sound"],
]) {
    test(`${action} finishing before watch discards stale controls and keeps the other endpoint`, () => {
        const {socket, children, snapshot} = openPlugin();
        socket.emit("willAppear", "cycle", action);
        socket.emit("willAppear", "dial", endpoint, {controller:"Encoder"});
        socket.emit("willAppear", "other", other);
        socket.emit("willAppear", "both", "deafen");
        const initial = {[endpoint]:{generation:1,device:"Desk"}, [other]:{generation:1}};
        snapshot(initial);
        socket.emit("keyDown", "cycle", action);
        socket.emit("dialDown", "dial", endpoint);
        socket.emit("dialRotate", "dial", endpoint, {ticks:3});
        socket.emit("keyDown", "both", "deafen");
        socket.emit("keyDown", "other", other);
        socket.emit("willDisappear", "cycle", action);
        children[1].child.emit("close", 0);
        assert.deepEqual(children[2].args, ["mute",mute,"toggle","--json"]);
        children[2].child.emit("close", 0);
        snapshot({...initial, [other]:{generation:2}});
        socket.emit("dialDown", "dial", endpoint);
        socket.emit("keyDown", "both", "deafen");
        assert.equal(children.length, 3, "an unrelated watch change cannot release the switched endpoint");
        snapshot({[endpoint]:{generation:2,device:"Desk"}, [other]:{generation:2}});
        socket.emit("keyDown", "both", "deafen");
        assert.deepEqual(children[3].args, ["mute","deafen","toggle","--json"]);
        socket.onclose();
    });

    test(`${action} queued during a switch still waits for its generation after the timeout`, () => {
        const {socket, children, snapshot, advance} = openPlugin();
        socket.emit("willAppear", "cycle", action);
        snapshot({[endpoint]:{generation:1}, [other]:{generation:1}});
        socket.emit("keyDown", "cycle", action);
        children[1].child.emit("close", 0);
        advance(2000);
        socket.emit("keyDown", "cycle", action);
        advance(600);
        snapshot({[endpoint]:{generation:1}, [other]:{generation:2}});
        assert.equal(children.length, 2, "unrelated activity must not replay the queued cycle");
        snapshot({[endpoint]:{generation:2}, [other]:{generation:2}});
        assert.deepEqual(children[2].args, ["switch",endpoint,"--json"]);
        children[2].child.emit("close", 0);
        advance(2500);
        socket.emit("keyDown", "cycle", action);
        assert.deepEqual(children[3].args, ["switch",endpoint,"--json"], "a fresh press works after the timeout");
        socket.onclose();
    });
}

test("a routine changing the microphone guards it until watch catches up, leaving output available", () => {
    const {socket, children, snapshot} = openPlugin();
    const settings = {routine:"Meeting"};
    socket.emit("willAppear", "r", "routine", {settings});
    socket.emit("willAppear", "mic", "input");
    socket.emit("willAppear", "out", "output");
    snapshot({input:{generation:1}, output:{generation:1}});
    socket.emit("keyDown", "r", "routine", {settings});
    socket.emit("keyDown", "mic", "input");
    socket.emit("keyDown", "out", "output");
    children[1].child.stdout.write('{"data":{"routeToApplication":false,');
    children[1].child.stdout.write('"appliedInputDeviceName":"[device]","appliedOutputDeviceName":null}}');
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["mute","sound","toggle","--json"]);
    children[2].child.emit("close", 0);
    socket.emit("keyDown", "mic", "input");
    assert.equal(children.length, 3);
    snapshot({input:{generation:2}, output:{generation:1}});
    socket.emit("keyDown", "mic", "input");
    assert.deepEqual(children[3].args, ["mute","mic","toggle","--json"]);
    socket.onclose();
});

for (const mode of ["watch first", "per-app route", "malformed", "oversized"]) {
    test("routine result guard handles " + mode, () => {
        const {socket, children, snapshot} = openPlugin();
        const settings = {routine:"Setup"};
        socket.emit("willAppear", "r", "routine", {settings});
        socket.emit("willAppear", "out", "output");
        snapshot({output:{generation:1}});
        socket.emit("keyDown", "r", "routine", {settings});
        if (mode === "watch first") snapshot({output:{generation:2}});
        socket.emit("keyDown", "out", "output");
        const reply = JSON.stringify({data:{routeToApplication:mode === "per-app route", appliedOutputDeviceName:"[device]"}});
        children[1].child.stdout.write(mode === "malformed" ? "{" : mode === "oversized" ? " ".repeat(65536) + reply : reply);
        children[1].child.emit("close", 0);
        if (mode === "watch first" || mode === "per-app route") {
            assert.deepEqual(children[2].args, ["mute","sound","toggle","--json"]);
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
    snapshot({output:{generation:1,device:"Desk"}});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("dialDown", "out", "output");
    socket.emit("keyDown", "both", "deafen");
    snapshot({output:{generation:2,device:"Desk"}});
    socket.emit("dialRotate", "out", "output", {ticks:4});
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["volume","adjust","master","+8","--json"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

test("a failed switch clears queued gestures even if its key has disappeared or been reused", () => {
    for (const reused of [false, true]) {
        const {socket, children, requests, snapshot} = openPlugin();
        socket.emit("willAppear", "cycle", "switch");
        socket.emit("willAppear", "out", "output");
        snapshot({output:{generation:1}});
        socket.emit("keyDown", "cycle", "switch");
        socket.emit("keyDown", "out", "output");
        socket.emit("willDisappear", "cycle", "switch");
        if (reused) socket.emit("willAppear", "cycle", "switch");
        children[1].child.emit("close", 1);
        assert.equal(children.length, 2);
        assert.ok(!requests.some(x => x.event === "showAlert"));
        socket.emit("keyDown", "out", "output");
        assert.deepEqual(children[2].args, ["mute","sound","toggle","--json"]);
        socket.onclose();
    }
});

test("an unobserved switch bounds the wait and never replays old presses", () => {
    const {socket, children, snapshot, advance} = openPlugin();
    socket.emit("willAppear", "cycle", "switch");
    socket.emit("willAppear", "out", "output");
    snapshot({output:{generation:1}});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "out", "output");
    children[1].child.emit("close", 0);
    advance(2499);
    socket.emit("keyDown", "out", "output");
    assert.equal(children.length, 2);
    advance(1);
    socket.emit("keyDown", "out", "output");
    assert.deepEqual(children[2].args, ["mute","sound","toggle","--json"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    socket.onclose();
});

test("consecutive cycles wait for distinct generations without stalling the microphone", () => {
    const {socket, children, snapshot} = openPlugin();
    socket.emit("willAppear", "cycle", "switch");
    socket.emit("willAppear", "out", "output");
    socket.emit("willAppear", "mic", "input");
    snapshot({output:{generation:1}, input:{generation:1}});
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "cycle", "switch");
    socket.emit("keyDown", "mic", "input");
    children[1].child.emit("close", 0);
    assert.deepEqual(children[2].args, ["mute","mic","toggle","--json"]);
    children[2].child.emit("close", 0);
    assert.equal(children.length, 3);
    snapshot({output:{generation:2}, input:{generation:1}});
    assert.deepEqual(children[3].args, ["switch","output","--json"]);
    socket.emit("keyDown", "out", "output");
    children[3].child.emit("close", 0);
    assert.equal(children.length, 4);
    snapshot({output:{generation:3}, input:{generation:1}});
    socket.emit("keyDown", "out", "output");
    assert.deepEqual(children[4].args, ["mute","sound","toggle","--json"]);
    socket.onclose();
});

test("a key press can update or clear a routine before the settings notification", () => {
    const {socket, children, requests, snapshot} = openPlugin();
    const old = {settings:{routine:"Old"}}, edited = {settings:{routine:"New"}};
    socket.emit("willAppear", "mic", "input");
    socket.emit("willAppear", "r", "routine", old);
    snapshot({});
    socket.emit("keyDown", "mic", "input");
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

test("inspector recognizes regional Spanish and commits composed text once", () => {
    const inspector = openInspector("es-MX");
    assert.equal(inspector.documentElement.lang, "es");
    inspector.open();
    const input = inspector.fields.routine;
    input.value = "Mu";
    input.oninput({isComposing:true});
    assert.equal(inspector.sent.length, 1);
    input.value = "Música";
    input.oncompositionend();
    input.oninput({isComposing:false});
    assert.equal(inspector.sent.length, 2);
    assert.equal(inspector.sent.at(-1).payload.routine, "Música");
});

test("snapshot deadline recovers a silent startup, then stays idle without polling", () => {
    const plugin = openPlugin();
    plugin.socket.emit("willAppear", "mic", "input");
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
    assert.deepEqual(children[2].args, ["volume","adjust","master","+2","--json"]);
    assert.equal(requests.at(-1).event, "showAlert");
    socket.onclose();
});

test("all eight feedback languages work without letting action settings select a resource path", () => {
    const cases = [
        ["en", "en", "Routine"], ["es", "es", "Rutina"], ["de", "de", "Routine"],
        ["fr", "fr", "Routine"], ["pt_BR", "pt-BR", "Rotina"], ["ru","ru","Сценарий"],
        ["zh_CN","zh-CN","规则"], ["ja","ja","ルーチン"],
    ];
    for (const [code, language, caption] of cases) {
        const inspector = openInspector("en", {feedbackLanguage: code});
        assert.equal(inspector.documentElement.lang, language);
        assert.equal(inspector.fields.caption.textContent, caption);
        if (code === "en") continue;
        const resource = require(path.join(dir, code + ".json"));
        assert.deepEqual(languageForHost(JSON.stringify({application:{language}})), resource.Localization);
        for (const name of Object.keys(require(path.join(dir, "es.json")).Localization)) assert.ok(resource.Localization[name]);
        for (const action of manifest.Actions) {
            assert.ok(resource[action.UUID].Name);
            assert.equal(action.PropertyInspectorPath, "routine.html");
            if (action.Encoder) assert.ok(resource[action.UUID].Encoder.TriggerDescription.Rotate);
        }
    }
    assert.equal(languageForHost("{}", "../../elsewhere"), undefined);
    assert.equal(languageForHost('{"application":{"language":"zh_TW"}}'), undefined);
    assert.equal(languageForHost('{"application":{"language":"zh-Hans"}}').Offline, "未连接");
    const input = openInspector("es", {custom:true}, "input");
    input.open();
    assert.equal(input.fields.routine.hidden, true);
    input.fields.language.value = "pt_BR";
    input.fields.language.onchange();
    assert.equal(input.documentElement.lang, "pt-BR");
    assert.deepEqual(input.sent.at(-1).payload, {custom:true, feedbackLanguage:"pt_BR"});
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
