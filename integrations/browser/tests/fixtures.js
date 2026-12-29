"use strict";

const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");

const source = file => readFileSync(join(__dirname, "..", file), "utf8");
const grant = "https://music.example.com/*";
const pause = () => new Promise(resolve => setImmediate(resolve));

class Signal {
    listeners = [];
    addListener(callback) { this.listeners.push(callback); }
    fire(...args) { for (const callback of this.listeners) callback(...args); }
}

function channel() {
    return {
        onMessage: new Signal(), onDisconnect: new Signal(), sent: [],
        postMessage(message) {
            assert.equal(this.closed, undefined);
            this.sent.push(JSON.parse(JSON.stringify(message)));
        },
        disconnect() { this.closed = true; }
    };
}

module.exports = { source, grant, pause, Signal, channel };
