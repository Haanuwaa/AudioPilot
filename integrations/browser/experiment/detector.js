"use strict";

// Developer-only translation of AudioPilot/Services/Speech/SpeechDetector.cs.
// Byte offsets and tensor shapes apply exclusively to the pinned Silero v6.3 graph.
class LabDetector {
    static async load(bytes) {
        const digest = await crypto.subtle.digest("SHA-256", bytes);
        const hex = Array.from(new Uint8Array(digest), b => b.toString(16).padStart(2, "0")).join("");
        if (hex !== "59892301a48e373121ff29ef512598b4e5ff7ebba1a461e05d490fb3c21b354b") throw Error("Model mismatch");
        return new LabDetector(bytes);
    }

    constructor(bytes) {
        const tensor = (offset, length) => {
            // ONNX initializers are not necessarily aligned to float boundaries.
            const values = new Float32Array(length);
            const view = new DataView(bytes, offset, length * 4);
            for (let i = 0; i < length; i++) values[i] = view.getFloat32(i * 4, true);
            return values;
        };
        this.basis = tensor(11593, 258 * 256);
        this.layers = [
            [4, 129, 128, 1, 275840, 474030],
            [4, 128, 64, 2, 474596, 572945],
            [2, 64, 64, 2, 573254, 622451],
            [1, 64, 128, 1, 622761, 721111]
        ].map(([frames, channels, filters, stride, w, b]) => ({
            frames, channels, filters, stride,
            weights: tensor(w, 3 * channels * filters), bias: tensor(b, filters)
        }));
        this.inputWeights = tensor(721668, 512 * 128);
        this.stateWeights = tensor(983857, 512 * 128);
        this.inputBias = tensor(1246039, 512);
        this.stateBias = tensor(1248125, 512);
        this.decoder = tensor(1250220, 128);
        this.bias = tensor(1250770, 1)[0];
    }

    input = new Float32Array(640);
    a = new Float32Array(4 * 129);
    b = new Float32Array(4 * 128);
    patch = new Float32Array(3 * 129);
    hidden = new Float32Array(128);
    cell = new Float32Array(128);

    reset() {
        for (const data of [this.input, this.a, this.b, this.patch, this.hidden, this.cell]) data.fill(0);
    }

    process(frame) {
        if (frame.length !== 512) throw Error("Expected 512 samples");
        const { input, basis, a, b, patch, hidden, cell } = this;
        input.copyWithin(0, 512, 576);
        for (let i = 0; i < 512; i++) input[i + 64] = Number.isFinite(frame[i]) ? Math.max(-1, Math.min(1, frame[i])) : 0;
        for (let i = 0; i < 64; i++) input[576 + i] = input[574 - i];
        for (let f = 0; f < 4; f++) {
            for (let i = 0; i < 129; i++) {
                const re = dot(input, f * 128, basis, i * 256, 256);
                const im = dot(input, f * 128, basis, (129 + i) * 256, 256);
                a[f * 129 + i] = Math.sqrt(re * re + im * im);
            }
        }

        let source = a, output = b;
        for (const layer of this.layers) {
            const { channels, frames, weights, bias, stride, filters } = layer;
            const size = channels * 3;
            let next = 0;
            for (let f = 0; f < frames; f += stride) {
                for (let c = 0; c < channels; c++) {
                    const p = f * channels + c;
                    patch[c * 3] = f ? source[p - channels] : 0;
                    patch[c * 3 + 1] = source[p];
                    patch[c * 3 + 2] = f + 1 < frames ? source[p + channels] : 0;
                }
                for (let i = 0; i < filters; i++) output[next++] = Math.max(0,
                    bias[i] + dot(patch, 0, weights, i * size, size));
            }
            const temp = source;
            source = output;
            output = temp;
        }
        for (let i = 0; i < 512; i++) {
            b[i] = dot(a, 0, this.inputWeights, i * 128, 128) + this.inputBias[i]
                + dot(hidden, 0, this.stateWeights, i * 128, 128) + this.stateBias[i];
        }
        for (let i = 0; i < 128; i++) {
            cell[i] = sigmoid(b[i + 128]) * cell[i] + sigmoid(b[i]) * Math.tanh(b[i + 256]);
            hidden[i] = sigmoid(b[i + 384]) * Math.tanh(cell[i]);
            a[i] = Math.max(0, hidden[i]);
        }
        return sigmoid(dot(a, 0, this.decoder, 0, 128) + this.bias);
    }
}

function sigmoid(value) { return 1 / (1 + Math.exp(-value)); }

function dot(x, offset, y, start, length) {
    let sum = 0;
    for (let i = 0; i < length; i++) sum += x[offset + i] * y[start + i];
    return sum;
}
