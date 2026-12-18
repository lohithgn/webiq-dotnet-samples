export const wireRate = 24000;

const maxLeadSeconds = 120;
const maxSegments = 8192;
const maxChunkChars = 512000;
const stallMilliseconds = 4500;

export class Playback {
    constructor(context) {
        this.context = context;
        this.reset();
    }

    reset() {
        this.segments = [];
        this.items = new Map();
        this.bufferEnd = null;
        this.lastClock = -1;
        this.lastProgress = performance.now();
        this.lastNodeEnded = null;
    }

    enqueue(data, itemId, index) {
        if (typeof data !== "string" || data.length === 0 || data.length > maxChunkChars ||
            typeof itemId !== "string" || itemId.length === 0 || itemId.length > 128 ||
            !Number.isSafeInteger(index) || index < 0 || index > 127)
            throw new Error("Invalid voice audio packet.");
        const binary = atob(data);
        if (!binary.length || binary.length % 2) throw new Error("Invalid PCM sample length.");
        const count = binary.length / 2;
        const now = this.context.currentTime;
        const start = this.bufferEnd !== null && this.bufferEnd > now ? this.bufferEnd : now + 0.035;
        const end = start + count / wireRate;
        const played = this.outputTime();
        this.compact(played);
        if (end - (played ?? now) > maxLeadSeconds || this.segments.length >= maxSegments)
            throw new Error("The audio queue exceeded its playback limit.");

        const key = JSON.stringify([itemId, index]);
        let item = this.items.get(key);
        if (!item) {
            if (this.items.size >= 128) throw new Error("Too many parts in this audio response.");
            item = { itemId, index, received: 0, played: 0 };
            this.items.set(key, item);
        }
        const buffer = this.context.createBuffer(1, count, wireRate);
        const samples = buffer.getChannelData(0);
        for (let i = 0; i < count; i++) {
            const bits = binary.charCodeAt(2 * i) | (binary.charCodeAt(2 * i + 1) << 8);
            samples[i] = ((bits << 16) >> 16) / 32768;
        }
        const source = this.context.createBufferSource();
        source.buffer = buffer;
        source.connect(this.context.destination);
        const segment = { item, start, end, count, offset: item.received, source };
        source.onended = () => {
            source.disconnect();
            segment.source = null;
            if (this.bufferEnd === end) this.lastNodeEnded = performance.now();
        };
        try {
            source.start(start);
        } catch (error) {
            source.onended = null;
            source.disconnect();
            throw error;
        }
        if (this.bufferEnd === null || this.bufferEnd <= now) this.lastProgress = performance.now();
        this.segments.push(segment);
        item.received += count;
        this.bufferEnd = end;
        this.lastNodeEnded = null;
    }

    outputTime() {
        if (this.context.state !== "running" || typeof this.context.getOutputTimestamp !== "function") return null;
        const stamp = this.context.getOutputTimestamp();
        if (!stamp || !Number.isFinite(stamp.contextTime) || !Number.isFinite(stamp.performanceTime) ||
            stamp.contextTime < 0 || stamp.performanceTime <= 0 || stamp.contextTime > this.context.currentTime) return null;
        return stamp.contextTime;
    }

    compact(output) {
        if (output === null) return;
        let consumed = 0;
        for (const segment of this.segments) {
            const frames = output >= segment.end ? segment.count : Math.floor((output - segment.start) * wireRate);
            if (frames <= 0) break;
            segment.item.played = Math.max(segment.item.played, segment.offset + frames);
            if (frames < segment.count) break;
            consumed++;
        }
        if (consumed) this.segments.splice(0, consumed);
    }

    check(endReceived) {
        if (this.bufferEnd === null) return endReceived ? "unavailable" : null;
        const output = this.outputTime();
        this.compact(output);
        if (endReceived && output !== null && output >= this.bufferEnd) return "played";
        const now = performance.now();
        const clock = output ?? this.context.currentTime;
        if (clock > this.lastClock && this.context.state === "running") {
            this.lastClock = clock;
            this.lastProgress = now;
        }
        if (now - this.lastProgress >= stallMilliseconds ||
            (endReceived && this.lastNodeEnded !== null && now - this.lastNodeEnded >= stallMilliseconds))
            return "unavailable";
        return null;
    }

    clear() {
        this.compact(this.outputTime());
        const positions = [];
        for (const { itemId, index, played } of this.items.values()) {
            const ms = Math.min(90000, Math.floor(played * 1000 / wireRate));
            positions.push({ item_id: itemId, content_index: index, audio_end_ms: ms });
        }
        for (const segment of this.segments) {
            if (!segment.source) continue;
            segment.source.onended = null;
            segment.source.stop();
            segment.source.disconnect();
        }
        this.reset();
        return positions;
    }
}
