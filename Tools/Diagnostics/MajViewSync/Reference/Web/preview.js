"use strict";

const viewer = document.querySelector("#viewer");
const stage = document.querySelector("#stage");
const status = document.querySelector("#status");
const query = new URL(location.href).searchParams;
document.documentElement.dataset.theme = query.get("theme") === "light" ? "light" : "dark";
let instance;
let stopped = false;
let watchdog;
let clock = null;
let noteTimes = [];
let waveformStarted = false;
let focusEnd = null;
let focusStopQueued = false;
const generation = query.get("g");
const draft = query.get("draft");
const chartResource = name => draft === null ? name : "draft/" + encodeURIComponent(draft) + "/" + name;
const controller = new AbortController();
const wire = (name, args = {}) => name + "?" + new URLSearchParams({ g: generation, ...args });
const send = (method, value) => instance.SendMessage("HandleJSMessages", method, value);
const post = (name, data, args) => fetch(wire(name, args), { method:"POST", body:JSON.stringify(data), signal:controller.signal });
window.majPosition = (time, duration, playing) => {
    clock = { time, duration, playing };
    if (focusEnd === null || !playing || time < focusEnd || focusStopQueued) return;
    focusStopQueued = true;
    // Wait for Unity's callback to return before sending native player commands back to it.
    queueMicrotask(() => {
        focusStopQueued = false;
        if (stopped || focusEnd === null || !clock.playing || clock.time < focusEnd) return;
        send("SetPreviewPlaying", 0);
        send("SeekPreview", Math.min(focusEnd, clock.duration));
    });
};
window.majNoteTimes = (kind, times) => { noteTimes[kind] = times; };

async function runTransport() {
    let revision = -1, seekRevision = -1, settingsKey = "";
    while (!stopped) {
        if (noteTimes) {
            await post("notes", noteTimes, { len: clock.duration });
            noteTimes = null;
        }
        const response = await fetch(wire("transport", { ack:revision, time:clock.time, len:clock.duration, play:clock.playing ? 1 : 0 }),
            {cache:"no-store", signal:controller.signal});
        if (response.status === 204) continue;
        if (!response.ok) { await closePreview(); return; }
        const intent = await response.json();
        if (stopped) return;
        focusEnd = intent.focusEnd ?? null;
        if (intent.lightTheme != null) document.documentElement.dataset.theme = intent.lightTheme ? "light" : "dark";
        const options = JSON.stringify({...intent.options, gain:intent.gain});
        if (options !== settingsKey) {
            window.majTrack?.setVolume(intent.gain * (intent.options.bgmVolume ?? 1));
            send("ConfigurePreview", options);
            settingsKey = options;
        }
        if (!intent.playing && clock.playing) send("SetPreviewPlaying", 0);
        if (seekRevision !== intent.seekRevision) {
            send("SeekPreview", Math.min(intent.position, clock.duration));
            seekRevision = intent.seekRevision;
        }
        if (intent.playing !== clock.playing) send("SetPreviewPlaying", intent.playing ? 1 : 0);
        if (intent.needWaveform && !waveformStarted && window.majTrack) {
            waveformStarted = true;
            await post("waveform", window.majTrack.peaks);
        }
        revision = intent.revision;
    }
}

function loadLevel(song, level) {
    const resource = name => new URL(name, document.baseURI).href;
    const request = [
        resource(chartResource("chart")),
        resource("track"),
        resource("cover"),
        song.hasVideo ? resource("video.mp4") : "",
        "lv" + (level - 1)
    ].join("\n");
    instance.SendMessage("HandleJSMessages", "ReceiveMessage", request);
}

async function closePreview(message = "预览已关闭") {
    if (stopped) return;
    stopped = true;
    controller.abort();
    window.majTrack?.dispose();
    clearTimeout(watchdog);
    stage.hidden = true;
    status.textContent = message;
    if (instance) {
        try { await instance.Quit(); } catch { }
    }
}

window.addEventListener("pagehide", () => void closePreview());

async function start() {
    const response = await fetch(chartResource("song.json"), { signal: controller.signal });
    if (!response.ok) throw new Error("谱面已关闭");
    const song = await response.json();
    stage.classList.toggle("embedded", song.embeddedViewport === true);
    const requested = Number(query.get("level"));
    const level = song.difficulties.some(item => item.number === requested)
        ? requested : song.difficulties.at(-1).number;
    let engineReady;
    const ready = new Promise(resolve => { window.onUnityLoaded = engineReady = resolve; });
    instance = await createUnityInstance(viewer, {
        dataUrl: "runtime/Build.data",
        frameworkUrl: "runtime/Build.framework.js",
        codeUrl: "runtime/Build.wasm",
        streamingAssetsUrl: "runtime/StreamingAssets",
        companyName: "TeamMajdata",
        productName: "MajdataView",
        productVersion: "1",
        webglContextAttributes: { alpha: true, premultipliedAlpha: true, preserveDrawingBuffer: false, powerPreference: 2 }
    }, progress => {
        if (!stopped) status.textContent = "正在加载 MajView · " + Math.floor(progress * 100) + "%";
    });
    if (stopped) { await instance.Quit(); return; }
    const audioContext = await ready;
    if (song.embeddedViewport && !stopped) {
        window.majTrack = await MajTrackAudio.prepare(audioContext, controller.signal, failPreview);
    }
    if (!song.embeddedViewport) {
        // The upstream renderer signals ready in Awake, before playback components initialize.
        await new Promise(resolve => setTimeout(resolve, 500));
    }
    if (window.onUnityLoaded === engineReady) delete window.onUnityLoaded;
    if (stopped) return;
    loadLevel(song, level);
    stage.classList.toggle("reverse", query.get("direction") === "-1");
    stage.classList.toggle("no-motion", query.get("motion") === "off");
    stage.classList.add("entered");
    status.textContent = "正在准备谱面";
    const deadline = Date.now() + 60000;
    while (!clock && !stopped && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 50));
    if (stopped) return;
    if (!clock) throw new Error("谱面未就绪");
    status.textContent = "";
    clearTimeout(watchdog);
    await runTransport();
}

async function failPreview(error) {
    if (stopped) return;
    console.error(error);
    try { await post("failed", null); } catch { }
    await closePreview("MajView 加载失败");
}

watchdog = setTimeout(() => void failPreview(new Error("谱面加载超时")), 90000);
start().catch(failPreview);
