"use strict";
const vm = require("node:vm");
const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");

test("browser prototype tracks Silero ONNX reference scores and resets", async t => {
    const Detector = vm.runInNewContext(readFileSync(join(__dirname, "detector.js"), "utf8") + "\nLabDetector", {
        crypto, Math, Number, Float32Array
    });
    const model = readFileSync(join(__dirname, "../../../AudioPilot/Services/Speech/silero_vad_16k_op15.onnx"));
    const detector = await Detector.load(model.buffer.slice(model.byteOffset, model.byteOffset + model.byteLength));
    await assert.rejects(Detector.load(new ArrayBuffer(1)));
    // Same harmonic stimulus and CPU reference as SpeechDetectorTests.cs.
    const expected = [.60407269, .39528489, .39674935, .36644888, .68468821,
        .76331645, .49578166, .53177369, .42840785, .71287507];
    const frame = new Float32Array(512);
    const start = performance.now();
    let maxError = 0;
    for (let pass = 0; pass < 10; pass++) {
        let phase = 0;
        for (let f = 0; f < expected.length; f++) {
            for (let i = 0; i < frame.length; i++) {
                const n = f * frame.length + i;
                phase += Math.PI * 2 * (70 + 12 * Math.sin(n * .002)) / 16000;
                frame[i] = (.10 * Math.sin(phase) + .25 * Math.sin(6 * phase) +
                    .10 * Math.sin(14 * phase) + .1 * Math.sin(17 * phase)) * (.6 + .4 * Math.sin(.0025 * n));
            }
            maxError = Math.max(maxError, Math.abs(detector.process(frame) - expected[f]));
        }
        detector.reset();
    }
    t.diagnostic("Max score error " + maxError.toFixed(7) + ", 100 frames in " + (performance.now() - start).toFixed(1) + " ms");
    assert.ok(maxError < .0002);
    assert.ok(detector.process(new Float32Array(512)) < .05);
});

test("audio worklet bounds outstanding frames and reports gaps", () => {
    let Sender;
    const messages = [];
    vm.runInNewContext(readFileSync(join(__dirname, "frames.js"), "utf8"), {
        AudioWorkletProcessor: class { port = { postMessage: msg => messages.push(msg) }; },
        registerProcessor: (_, ctor) => { Sender = ctor; }
    });
    const sender = new Sender();
    const send = n => sender.process([[new Float32Array(128).fill(n)]]);
    for (let i = 0; i < 6; i++) send(1);
    sender.port.onmessage({ data: messages.shift().frame });
    for (let i = 0; i < 200; i++) send(2);
    assert.equal(messages.length, 2);
    assert.equal(messages[0].frame[255], 1);
    assert.equal(messages[0].frame[256], 2);
    sender.port.onmessage({ data: messages.shift().frame });
    for (let i = 0; i < 4; i++) send(3);
    assert.ok(messages[1].gap);
});

async function lab() {
    const elements = { start: {}, stop: {}, info: {} };
    let tab = { id: 7, url: "http://localhost:9000/" };
    const events = {};
    const callbacks = {};
    const listen = type => ({ addListener: callback => { events[type] = callback; } });
    const context = vm.createContext({
        document: { getElementById: id => elements[id] },
        window: { addEventListener() {} },
        chrome: {
            tabs: { query: async () => [tab], onUpdated: listen("updated"), onRemoved: listen("removed"),
                onActivated: listen("activated") },
            tabCapture: { capture(options, callback) { callbacks.capture = callback; } }, runtime: {}
        },
        fetch: async () => ({ arrayBuffer: async () => new ArrayBuffer(0) }),
        LabDetector: { load: async () => ({ reset() {}, process() { throw new Error("Test failure"); } }) },
        setTimeout() {}, clearTimeout() {}
    });
    vm.runInContext(readFileSync(join(__dirname, "lab.js"), "utf8"), context);
    await new Promise(resolve => setImmediate(resolve));
    return { events, callbacks, elements, context, select(next) { tab = next; } };
}

test("lab rechecks the active local tab before capture and rejects an in-flight switch", async () => {
    for (const tab of [
        { id: 8, url: "http://localhost/" },
        { id: 7, url: "http://localhost.example.com/" },
        { id: 7, url: "http://localhost/", pendingUrl: "https://example.com/" },
        { id: 7, url: "http://localhost/", incognito: true }
    ]) {
        const probe = await lab();
        probe.select(tab);
        await probe.elements.start.onclick();
        assert.equal(probe.callbacks.capture, undefined);
    }
    const probe = await lab();
    await probe.elements.start.onclick();
    probe.select({ id: 8, url: "http://localhost/" });
    let stopped = false;
    await probe.callbacks.capture({ getTracks: () => [{ stop() { stopped = true; } }] });
    assert.ok(stopped);
});

test("lab clears frames on detector failure and stops when its tab closes", async () => {
    const probe = await lab();
    const frame = new Float32Array(512).fill(.2);
    probe.context.analyze({ data: { frame } });
    assert.ok(frame.every(sample => sample === 0));
    assert.match(probe.elements.info.textContent, /failed/);
    const next = await lab();
    next.events.removed(7);
    assert.equal(next.elements.start.disabled, true);
});
