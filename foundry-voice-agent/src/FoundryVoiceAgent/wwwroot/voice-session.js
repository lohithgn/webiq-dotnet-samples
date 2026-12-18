import { Playback, wireRate } from "./voice-playback.js";

const websocketBacklog = 256 * 1024;
const connectTimeout = 30_000;
const maxSessionSeconds = 600;
const themes = ["light", "dark"];
const encoder = new TextEncoder();
const deliveryBudget = 22000;

function eventSize(event) {
    return encoder.encode(JSON.stringify(JSON.stringify(event))).length + 4;
}

function publicSource(source) {
    const string = (property, max = 120) => typeof source?.[property] === "string" ? source[property].slice(0, max) : null;
    return {
        id: string("id"), title: string("title", 400), url: string("url", 2048), publisher: string("publisher", 160),
        published_at: string("published_at"), updated_at: string("updated_at"), crawled_at: string("crawled_at")
    };
}

function closeContext(context) {
    if (context && context.state !== "closed") void context.close().catch(() => {});
}

function stopTracks(stream) {
    stream?.getTracks().forEach(track => track.stop());
}

export function createClient(root, transcript, component) {
    let active = null;
    let primed = null;
    let generation = 0;
    let disposed = false;
    let delivery = [];
    let flushing = false;
    let flushTimer;
    let scrollNext = false;
    const lifetime = new AbortController();
    const theme = new URLSearchParams(location.search).get("scoutTheme");
    if (themes.includes(theme)) document.documentElement.dataset.theme = theme;

    function emit(session, event) {
        if (disposed || session.generation !== generation) return;
        if (event.type === "transcript") {
            const entry = delivery.at(-1);
            const previous = entry?.event;
            if (previous?.type === "transcript" && previous.turn === event.turn &&
                previous.id === event.id && previous.role === event.role && !previous.final) {
                const combined = { ...event, text: event.final ? event.text : (previous.text + event.text).slice(0, 16000) };
                const size = eventSize(combined);
                if (size <= deliveryBudget) {
                    entry.event = combined;
                    entry.size = size;
                    return;
                }
            }
        }
        if (delivery.length >= 256) {
            delivery = [];
            fail(session, "The transcript connection could not keep up with this session.");
            return;
        }
        let size = eventSize(event);
        while (size > deliveryBudget && event.type === "transcript" && event.text.length > 1) {
            event.text = event.text.slice(0, Math.ceil(event.text.length / 2));
            size = eventSize(event);
        }
        while (size > deliveryBudget && event.sources?.length) {
            event.sources.pop();
            size = eventSize(event);
        }
        if (size > deliveryBudget) return;
        delivery.push({ generation: session.generation, event, size });
        if (!flushing && flushTimer === undefined) flushTimer = setTimeout(flush, 35);
    }

    async function flush() {
        flushTimer = undefined;
        if (disposed || flushing || delivery.length === 0) return;
        let bytes = 0;
        let count = 0;
        while (count < Math.min(delivery.length, 32) && bytes + delivery[count].size <= deliveryBudget)
            bytes += delivery[count++].size;
        const batch = delivery.splice(0, count);
        const current = generation;
        const events = batch.filter(entry => entry.generation === current).map(entry => entry.event);
        if (events.some(event => ["transcript", "answer", "citations"].includes(event.type)))
            scrollNext = transcript.scrollHeight - transcript.scrollTop - transcript.clientHeight < 92;
        flushing = true;
        try {
            if (events.length) await component.invokeMethodAsync("ReceiveVoiceEvents", current, events);
        } catch {
            dispose();
        } finally {
            flushing = false;
            if (delivery.length && !disposed) flushTimer = setTimeout(flush, 35);
        }
    }

    function prime(event) {
        if (disposed || active || primed || !event.target.closest("[data-audio-gesture]")) return;
        if (event.type === "click" && !event.target.closest("button")) return;
        try {
            const context = new AudioContext({ latencyHint: "interactive" });
            const resumed = context.resume().then(() => true, () => false);
            primed = { context, resumed, timeout: setTimeout(() => {
                if (primed?.context === context) primed = null;
                closeContext(context);
            }, 8000) };
        } catch { /* start() reports unavailable audio support. */ }
    }

    function send(session, event) {
        const ws = session.ws;
        if (ws?.readyState !== WebSocket.OPEN) return false;
        if (ws.bufferedAmount > websocketBacklog) {
            fail(session, "The voice connection is too slow. Start a new session to try again.");
            return false;
        }
        try {
            ws.send(JSON.stringify(event));
            return true;
        } catch {
            fail(session, "The voice connection could not send a message.");
            return false;
        }
    }

    function state(session, next) {
        if (session.state === next) return;
        session.state = next;
        emit(session, { type: "state", state: next });
    }

    function setCapture(session) {
        session.epoch++;
        const enabled = session.ready && !session.muted;
        session.capture?.port.postMessage({ epoch: session.epoch, enabled });
        session.stream?.getAudioTracks().forEach(track => { track.enabled = enabled; });
    }

    function stop(session, reason, notifyServer = true) {
        if (session !== active) return;
        active = null;
        clearTimeout(session.timeout);
        clearInterval(session.tick);
        session.player?.clear();
        if (session.capture) {
            session.capture.port.onmessage = null;
            session.capture.port.close();
            session.capture.disconnect();
        }
        session.input?.disconnect();
        stopTracks(session.stream);
        closeContext(session.context);
        if (session.ws) {
            if (notifyServer && session.ws.readyState === WebSocket.OPEN && session.ws.bufferedAmount < websocketBacklog) {
                try { session.ws.send('{"type":"end"}'); } catch { /* The socket is already closing. */ }
            }
            session.ws.onmessage = session.ws.onerror = session.ws.onclose = null;
            session.ws.close();
        }
        emit(session, { type: "closed", failed: Boolean(reason) });
    }

    function fail(session, message) {
        if (session !== active) return;
        emit(session, { type: "error", message });
        stop(session, message);
    }

    async function prepareMicrophone(session) {
        if (!navigator.mediaDevices?.getUserMedia || !session.context.audioWorklet)
            throw new Error("Microphone capture requires a secure browser context (HTTPS or localhost).");
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: { channelCount: 1, autoGainControl: true, echoCancellation: true, noiseSuppression: true }
        });
        if (active !== session) {
            stopTracks(stream);
            return false;
        }
        session.stream = stream;
        setCapture(session);
        await session.context.audioWorklet.addModule(new URL("./voice-capture.js", import.meta.url));
        if (active !== session) return false;
        const worklet = new AudioWorkletNode(session.context, "voice-capture", { numberOfOutputs: 0 });
        const input = session.context.createMediaStreamSource(stream);
        session.capture = worklet;
        session.input = input;
        worklet.onprocessorerror = () => fail(session, "The microphone audio processor stopped.");
        worklet.port.onmessage = ({ data }) => {
            if (active !== session || !session.ready || session.muted || data.epoch !== session.epoch ||
                session.ws?.readyState !== WebSocket.OPEN) return;
            if (session.ws.bufferedAmount > websocketBacklog) {
                fail(session, "The connection could not keep up with microphone audio.");
                return;
            }
            try { session.ws.send(data.pcm); }
            catch { fail(session, "The voice connection could not send microphone audio."); }
        };
        input.connect(worklet);
        for (const track of stream.getAudioTracks()) track.addEventListener("ended", () => fail(session, "The microphone disconnected."));
        return true;
    }

    function start(speech, question) {
        if (disposed || active) return;
        delivery = [];
        const session = {
            generation: ++generation,
            speech, question, turn: 0, epoch: 0, muted: false, state: "connecting",
            ready: false, response: null, interrupted: null
        };
        active = session;
        session.timeout = setTimeout(() => fail(session, "Connecting took too long. Check microphone permissions or try again."), connectTimeout);
        void connect(session);
    }

    async function connect(session) {
        try {
            const prepared = primed;
            primed = null;
            if (prepared) clearTimeout(prepared.timeout);
            try {
                const context = prepared?.context ?? new AudioContext({ latencyHint: "interactive" });
                session.context = context;
                session.player = new Playback(context);
                const resumed = prepared?.resumed ?? context.resume().then(() => true, () => false);
                if (session.speech) {
                    if (!await prepareMicrophone(session)) return;
                    if (!await resumed || context.state !== "running")
                        throw new Error("The browser did not allow audio playback.");
                }
            } catch (error) {
                if (session.speech) throw error;
                closeContext(session.context);
                session.context = session.player = null;
                emit(session, { type: "error", message: "Audio is unavailable in this browser. You can still read the transcript." });
            }
            if (active !== session) return;

            const url = new URL("/ws", location.href);
            url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
            const ws = new WebSocket(url);
            session.ws = ws;
            ws.onmessage = ({ data }) => {
                if (session !== active) return;
                try {
                    if (typeof data !== "string" || data.length > 700000) throw new Error("Invalid message size.");
                    const event = JSON.parse(data);
                    if (!event || typeof event.type !== "string") throw new Error("Invalid event.");
                    onEvent(session, event);
                } catch {
                    fail(session, "The server sent an invalid voice event.");
                }
            };
            ws.onerror = () => fail(session, "The WebSocket connection failed.");
            ws.onclose = event => {
                if (session !== active) return;
                if (event.wasClean && event.code === 1000 && session.ready) stop(session, null, false);
                else fail(session, "The voice server disconnected.");
            };
        } catch (error) {
            if (session !== active) return;
            const message = error.name === "NotAllowedError" ? "Microphone permission was denied. You can still type a question."
                : error.name === "NotFoundError" ? "No microphone was found. You can still use text mode."
                : error instanceof Error ? error.message : "The browser could not start audio.";
            fail(session, message);
        }
    }

    function tick(session) {
        if (active !== session) return;
        const elapsed = Math.floor((performance.now() - session.started) / 1000);
        if (elapsed !== session.elapsed) {
            session.elapsed = elapsed;
            if (elapsed >= maxSessionSeconds) {
                stop(session);
                return;
            }
            emit(session, { type: "clock", seconds: elapsed });
        }
        const response = session.response;
        if (!response || response.reported) return;
        const outcome = response.failed ? "unavailable" : session.player?.check(response.ended);
        if (outcome === "unavailable" && !response.failed) {
            response.failed = true;
            response.positions = session.player.clear();
            if (response.hadAudio)
                emit(session, { type: "error", message: "Audio playback could not be verified. You can still read the transcript." });
        }
        if (outcome && response.ended) {
            response.reported = true;
            send(session, { type: "playback_complete", turn: response.turn, response_id: response.id, outcome });
            if (session.state === "speaking" || !response.hadAudio) state(session, "listening");
        }
    }

    function stopPlayback(session) {
        const response = session.response;
        return {
            items: response?.positions ?? session.player?.clear() ?? [],
            hadAudio: Boolean(response && !response.reported && response.hadAudio)
        };
    }

    function onEvent(session, event) {
        const { type, turn } = event;
        if (type === "error") {
            if (event.fatal || !session.ready) fail(session, typeof event.message === "string" ? event.message.slice(0, 500) : "The voice server returned an error.");
            else emit(session, { type, message: typeof event.message === "string" ? event.message.slice(0, 500) : null });
            return;
        }
        if (type === "ready") {
            if (session.ready) return;
            if (event.sample_rate !== wireRate) throw new Error("Unsupported server sample rate.");
            clearTimeout(session.timeout);
            session.ready = true;
            session.started = performance.now();
            session.tick = setInterval(() => tick(session), 60);
            session.state = "listening";
            setCapture(session);
            emit(session, { type, model: typeof event.model === "string" ? event.model.slice(0, 100) : null,
                performance_logging: event.performance_logging === true });
            if (session.question) {
                ask(session.question);
                session.question = null;
            }
            return;
        }
        if (!session.ready) return;
        if (type === "interrupt") {
            if (!Number.isSafeInteger(turn) || turn <= session.turn) return;
            const heard = session.interrupted ?? stopPlayback(session);
            session.turn = turn;
            session.interrupted = null;
            session.response = null;
            send(session, { type: "playback", turn, items: heard.items });
            emit(session, { type, turn, had_audio: heard.hadAudio });
            state(session, "listening");
            return;
        }
        const finalUserTranscript = type === "transcript" && event.role === "user" && event.final === true;
        if (Number.isSafeInteger(turn) && turn < session.turn && !finalUserTranscript) return;
        if (type === "audio" || type === "playback_end") {
            if (session.interrupted || turn !== session.turn || typeof event.id !== "string" || event.id.length > 200) return;
            if (session.response && session.response.id !== event.id) {
                if (!session.response.reported) return;
                session.player?.clear();
                session.response = null;
            }
            const response = session.response ??= { id: event.id, turn, failed: !session.player };
            if (response.ended) return;
            if (type === "playback_end") {
                response.ended = true;
                tick(session);
            } else if (!response.failed) {
                try {
                    session.player.enqueue(event.data, event.item_id, event.content_index);
                    response.hadAudio = true;
                    state(session, "speaking");
                } catch {
                    response.failed = true;
                    response.positions = session.player.clear();
                    emit(session, { type: "error", message: "The browser could not play the streamed audio." });
                }
            }
        } else if (type === "state") {
            if (session.state === "speaking" && (session.interrupted || (session.response?.hadAudio && !session.response.reported)))
                return;
            if (["listening", "thinking", "searching", "speaking"].includes(event.state)) state(session, event.state);
        } else if (type === "muted") {
            const muted = event.muted === true;
            if (session.muted !== muted) {
                session.muted = muted;
                setCapture(session);
            }
            emit(session, { type: "muted", muted });
        } else if (["transcript", "answer", "citations", "tool_activity", "search", "evidence"].includes(type)) {
            if (session.interrupted && (type === "answer" || type === "citations" || (type === "transcript" && event.role === "assistant"))) return;
            const field = (name, max = 100) => typeof event[name] === "string" ? event[name].slice(0, max) : null;
            const result = { type, turn: Number.isSafeInteger(turn) ? turn : session.turn };
            if (type === "transcript") {
                if (typeof event.text !== "string") throw new Error("Invalid transcript.");
                Object.assign(result, { id: field("id", 200), role: field("role"), final: event.final === true, text: event.text.slice(0, 16000) });
            } else if (type === "tool_activity") {
                Object.assign(result, {
                    call_id: field("call_id", 200), tool: field("tool"), state: field("state"), query: field("query", 350),
                    duration_ms: typeof event.duration_ms === "number" ? event.duration_ms : null,
                    source_count: Number.isSafeInteger(event.source_count) ? event.source_count : null,
                    timing_kind: field("timing_kind")
                });
            } else {
                Object.assign(result, {
                    id: field("id", 200), citation_state: field("citation_state"), state: field("state"),
                    sources: Array.isArray(event.sources) ? event.sources.slice(0, 5).map(publicSource) : []
                });
            }
            emit(session, result);
        }
    }

    function ask(question) {
        const session = active;
        if (!session?.ready || typeof question !== "string") return;
        const text = question.trim().slice(0, 1000);
        if (text && send(session, { type: "text", text })) state(session, "thinking");
    }

    function mute() {
        const session = active;
        if (!session?.ready || !session.speech) return;
        session.muted = !session.muted;
        setCapture(session);
        emit(session, { type: "muted", muted: session.muted });
        send(session, { type: "mute", muted: session.muted });
    }

    function interrupt() {
        const session = active;
        if (!session?.ready || session.interrupted) return;
        session.interrupted = stopPlayback(session);
        session.response = null;
        if (send(session, { type: "interrupt" })) state(session, "listening");
    }

    function dispose() {
        if (disposed) return;
        disposed = true;
        lifetime.abort();
        observer.disconnect();
        clearTimeout(flushTimer);
        delivery = [];
        if (active) stop(active);
        if (primed) {
            clearTimeout(primed.timeout);
            closeContext(primed.context);
            primed = null;
        }
    }

    root.addEventListener("click", prime, { capture: true, signal: lifetime.signal });
    root.addEventListener("submit", prime, { capture: true, signal: lifetime.signal });
    window.addEventListener("pagehide", event => {
        if (event.persisted) {
            if (active) stop(active);
        } else dispose();
    }, { signal: lifetime.signal });
    const observer = new MutationObserver(() => { if (!root.isConnected) dispose(); });
    observer.observe(document.body, { childList: true, subtree: true });

    return {
        start, ask, mute, interrupt, dispose,
        end: () => { if (active) stop(active); },
        scroll: () => {
            if (scrollNext) transcript.scrollTop = transcript.scrollHeight;
            scrollNext = false;
        },
        async health() {
            try {
                const response = await fetch("/health", { cache: "no-store", signal: lifetime.signal });
                return await response.json();
            } catch {
                return { configured: false, error: "Could not check the sample configuration. Refresh the page to try again." };
            }
        }
    };
}
