"use strict";

// Keep scoring off the realtime audio thread. The worklet never queues more than
// two frames, even when the extension popup's main thread is temporarily busy.
class FrameSender extends AudioWorkletProcessor {
    constructor() {
        super();
        this.free = [new Float32Array(512), new Float32Array(512)];
        this.index = 0;
        this.gap = false;
        this.port.onmessage = event => this.free.unshift(event.data);
    }

    process(inputs) {
        const samples = inputs[0][0];
        if (!samples || !this.free.length) {
            this.gap = true;
            this.index = 0;
            return true;
        }
        for (let i = 0; i < samples.length; i++) {
            const frame = this.free[this.free.length - 1];
            if (!frame) { this.gap = true; break; }
            frame[this.index++] = samples[i];
            if (this.index === 512) {
                this.free.pop();
                this.port.postMessage({ frame, gap: this.gap }, [frame.buffer]);
                this.gap = false;
                this.index = 0;
            }
        }
        return true;
    }
}

registerProcessor("frames", FrameSender);
