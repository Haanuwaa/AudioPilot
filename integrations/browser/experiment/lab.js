"use strict";
const info = document.getElementById("info");
const start = document.getElementById("start");
const stop = document.getElementById("stop");
let tabId, stream, output, analysis, source, player, frames, timer, detector;
let count = 0, positive = 0, gaps = 0, done = false;

function finish(reason) {
    if (done) return;
    done = true;
    clearTimeout(timer);
    for (const track of stream?.getTracks() || []) track.stop();
    frames?.port.close();
    source?.disconnect();
    player?.disconnect();
    void analysis?.close();
    void output?.close();
    detector?.reset();
    start.disabled = stop.disabled = true;
    info.textContent = reason + (count ? " Frames ≥ 0.5: " + positive + "/" + count + ". Gaps: " + gaps + "." : "");
}

function analyze({ data: { frame, gap } }) {
    if (done) { frame.fill(0); return; }
    let score;
    try {
        if (gap) { detector.reset(); gaps++; }
        score = detector.process(frame);
    } catch {
        finish("Analysis failed.");
        return;
    } finally { frame.fill(0); }
    frames.port.postMessage(frame, [frame.buffer]);
    if (score >= .5) positive++;
    if (++count % 6 === 0) info.textContent = "Analyzing tab • " + Math.round(score * 100) + "% speech score";
}

async function localTab() {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    return !tab?.incognito && !tab?.pendingUrl &&
        /^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?\//.test(tab?.url) ? tab.id : undefined;
}

async function captured(audio) {
    if (!audio || chrome.runtime.lastError) return finish("Capture unavailable.");
    if (done) {
        for (const track of audio.getTracks()) track.stop();
        return;
    }
    stream = audio;
    try {
        for (const track of audio.getTracks()) track.onended = () => finish("Capture ended.");
        if (await localTab() !== tabId || done) return finish("Tab changed.");
        output = new AudioContext();
        player = output.createMediaStreamSource(audio);
        player.connect(output.destination);
        await output.resume();
        if (done) return;
        analysis = new AudioContext({ sampleRate: 16000 });
        await analysis.audioWorklet.addModule("frames.js");
        if (done) return;
        source = analysis.createMediaStreamSource(audio);
        frames = new AudioWorkletNode(analysis, "frames", {
            channelCountMode: "explicit", channelCount: 1, numberOfOutputs: 0
        });
        frames.port.onmessage = analyze;
        frames.onprocessorerror = () => finish("Analysis failed.");
        source.connect(frames);
        await analysis.resume();
    } catch { finish("Audio processing unavailable."); }
}

async function prepare() {
    tabId = await localTab();
    if (tabId === undefined) return finish("Open a local HTTP test page first.");
    chrome.tabs.onRemoved.addListener(id => {
        if (id === tabId) finish("Tab closed.");
    });
    chrome.tabs.onUpdated.addListener((id, change) => {
        if (id === tabId && (change.url || change.status === "loading")) finish("Navigation detected.");
    });
    chrome.tabs.onActivated.addListener(({ tabId: active }) => {
        if (active !== tabId) finish("Tab changed.");
    });
    const model = await fetch("silero_vad_16k_op15.onnx");
    detector = await LabDetector.load(await model.arrayBuffer());
    if (done) return;
    info.textContent = "Ready.";
    start.disabled = false;
    start.onclick = async () => {
        start.disabled = true;
        stop.disabled = false;
        info.textContent = "Starting tab analysis…";
        timer = setTimeout(() => finish("Test ended."), 15000);
        try {
            if (await localTab() !== tabId || done) return finish("Tab changed.");
            chrome.tabCapture.capture({ audio: true, video: false }, captured);
        } catch { finish("Capture unavailable."); }
    };
}

window.addEventListener("pagehide", () => finish("Popup closed."));
stop.onclick = () => finish("Stopped.");
prepare().catch(() => finish("Local model unavailable."));
