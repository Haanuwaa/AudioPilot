"use strict";

const vm = require("node:vm");
const { source, pause, channel } = require("./fixtures");

function player(title = "\u0001Track" + "x".repeat(400), origin = "https://a.test", setup) {
    const port = channel();
    class Media extends EventTarget {
        currentSrc = "test";
        isConnected = true;
        duration = 30;
        position = 4;
        get currentTime() { return this.position; }
        set currentTime(value) {
            this.position = value;
            this.dispatchEvent(new Event("seeked"));
        }
        paused = false;
        volume = 1;
        closest() { return null; }
        seekable = { length: 2, start: i => i ? 15 : 0, end: i => i ? 30 : 9 };
        pause() { this.paused = true; }
        async play() { this.paused = false; }
    }
    const elements = [new Media()];
    const window = { addEventListener() {} };
    window.top = window;
    const events = {};
    const context = {
        window, document: { title, querySelectorAll: () => elements, addEventListener(name, handler) { events[name] = handler; } },
        HTMLMediaElement: Media, location: { origin, pathname: "/" },
        chrome: { runtime: { connect: () => port } }, performance, AbortController,
        setTimeout() {}, clearTimeout() {}
    };
    setup?.(context);
    vm.runInNewContext(source("media.js") + "\nmonitorDocument(location.origin, 'id')", context);
    return { elements, port, events, context, send: async (action, value) => {
        port.onMessage.fire({ request: "test", action, value, expiresAt: Date.now() + 2000 });
        await pause();
        return port.sent.at(-1);
    } };
}

module.exports = { player };
