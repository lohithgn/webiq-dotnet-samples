const wireRate = 24000;
const packetSamples = 480;

class VoiceCapture extends AudioWorkletProcessor {
    epoch = 0;
    enabled = false;
    phase = 0;
    weightedSample = 0;
    packet = new ArrayBuffer(packetSamples * 2);
    samples = new DataView(this.packet);
    count = 0;

    constructor() {
        super();
        this.port.onmessage = ({ data }) => {
            this.epoch = data.epoch;
            this.enabled = data.enabled;
            this.phase = this.weightedSample = this.count = 0;
        };
    }

    process(inputs) {
        const mono = inputs[0]?.[0];
        if (!this.enabled || !mono) return true;
        for (const sample of mono) {
            let remaining = wireRate;
            while (remaining > 0) {
                const weight = Math.min(remaining, sampleRate - this.phase);
                this.phase += weight;
                remaining -= weight;
                this.weightedSample += sample * weight;
                if (this.phase !== sampleRate) continue;

                const value = Math.max(-1, Math.min(1, this.weightedSample / sampleRate));
                this.samples.setInt16(this.count++ * 2, Math.round(value * (value < 0 ? 32768 : 32767)), true);
                this.phase = this.weightedSample = 0;
                if (this.count === packetSamples) {
                    this.port.postMessage({ epoch: this.epoch, pcm: this.packet }, [this.packet]);
                    this.packet = new ArrayBuffer(packetSamples * 2);
                    this.samples = new DataView(this.packet);
                    this.count = 0;
                }
            }
        }
        return true;
    }
}

registerProcessor("voice-capture", VoiceCapture);
