import assert from "node:assert/strict";
import { observeOutput } from "./observe-output.mjs";
import { createReadStream, statSync } from "node:fs";
import { createServer } from "node:http";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { setTimeout as delay } from "node:timers/promises";

// Invoked from the repository root. The renderer and media are real; only the native transport is driven here.
const [fixture, build = ".work/majview-runtime-custom"] = process.argv.slice(2);
assert.ok(fixture, "Pass the generated 20-second sync fixture directory");
const { chromium } = await import(process.env.PLAYWRIGHT_MODULE
    ? pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)).href : "playwright-core");
const files = new Map();
function file(route, directory, name, type) {
    const path = resolve(directory, name);
    files.set(route, { path, length: statSync(path).size, type });
}
file("/", "Tools/Diagnostics/MajViewSync/Reference/Web", "index.html", "text/html");
file("/preview.js", "Tools/Diagnostics/MajViewSync/Reference/Web", "preview.js", "application/javascript");
file("/track-audio.js", "Tools/Diagnostics/MajViewSync/Reference/Web", "track-audio.js", "application/javascript");
file("/tempo-worklet.js", "ThirdParty/SignalsmithStretch", "SignalsmithStretch.js", "application/javascript");
file("/cover", fixture, "bg.png", "image/png");
file("/chart", fixture, "maidata.txt", "text/plain");
file("/video.mp4", fixture, "pv.mp4", "video/mp4");
for (const [name, type] of [["Build.loader.js", "application/javascript"], ["Build.framework.js", "application/javascript"],
    ["Build.wasm", "application/wasm"], ["Build.data", "application/octet-stream"]]) {
    file("/runtime/" + name, build, name, type);
}

let intent, report, failure;
const server = createServer((req, res) => {
    res.setHeader("Content-Security-Policy", "frame-ancestors 'none'; base-uri 'none'; connect-src 'self' blob:");
    res.setHeader("X-Content-Type-Options", "nosniff");
    const { pathname, searchParams } = new URL(req.url, "http://localhost");
    if (pathname === "/failed") failure = new Error("The preview reported an audio or renderer failure");
    if (pathname === "/transport") {
        report = Object.fromEntries(searchParams);
        if (+report.ack !== intent.revision) return res.end(JSON.stringify(intent));
        return setTimeout(() => res.writeHead(204).end(), 80);
    }
    if (pathname === "/song.json") return res.end(JSON.stringify({ hasVideo: true, embeddedViewport: true, difficulties: [{ number: 7 }] }));
    if (req.method === "POST") { req.resume(); return res.writeHead(204).end(); }
    const asset = files.get(pathname);
    if (!asset) return res.writeHead(404).end();
    // Match the real loopback host: without byte ranges Chromium may return to the first PV frame on every seek.
    const range = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || "");
    const start = Number(range?.[1] || 0), end = range?.[2] ? Number(range[2]) : asset.length - 1;
    if (start > end || end >= asset.length) return res.writeHead(416).end();
    res.setHeader("Accept-Ranges", "bytes");
    res.setHeader("Content-Length", end - start + 1);
    res.setHeader("Content-Type", asset.type);
    if (range) { res.statusCode = 206; res.setHeader("Content-Range", `bytes ${start}-${end}/${asset.length}`); }
    createReadStream(asset.path, { start, end }).pipe(res);
});

async function until(predicate, timeout = 10000) {
    const deadline = Date.now() + timeout;
    while (!predicate() && Date.now() < deadline) {
        if (failure) throw failure;
        await delay(20);
    }
    assert.ok(predicate(), `Timed out. Last report: ${JSON.stringify(report)}`);
}
async function change(patch) {
    intent = { ...intent, ...patch, revision: intent.revision + 1 };
    await until(() => +report?.ack === intent.revision);
}
const seek = (position, patch) => change({ position, seekRevision: intent.seekRevision + 1, ...patch });

async function verify(browser, mobile) {
    file("/track", fixture, mobile ? "track-stereo.mp3" : "track.mp3", "audio/mpeg");
    const page = await browser.newPage({ viewport: mobile ? { width: 390, height: 844 } : { width: 930, height: 930 }, isMobile: mobile, hasTouch: mobile });
    const read = () => page.evaluate(() => window.readOutput());
    report = null;
    failure = null;
    page.on("pageerror", error => { failure = error; });
    intent = { generation: 1, revision: 1, seekRevision: 1, position: 0, playing: false, gain: 1,
        options: { noteSpeed: 7, touchSpeed: 7, offsetMs: 0, shade: 0.6, effects: 0, bgmVolume: 1, speed: 1 } };
    await page.addInitScript(observeOutput);
    await page.goto(`http://127.0.0.1:${server.address().port}/?g=1&level=7`);
    await until(() => +report?.ack === 1, 65000);

    function checkPlaying(samples, speed) {
        assert.ok(samples.length >= 4 && samples.every(s => s.muted), "Expected chart samples and muted PV audio");
        const frequencies = samples.map(s => s.tone.hz);
        assert.ok(frequencies.every(hz => hz !== null && Math.abs(hz - 220) < 1), `At ${speed}×: audible tone ${frequencies} Hz`);
        const rightHz = mobile ? 440 : 220;
        assert.ok(samples.every(s => s.rightHz !== null && Math.abs(s.rightHz - rightHz) < 1.6), `At ${speed}×: expected ${rightHz} Hz on the right channel, got ${samples.map(s => s.rightHz)}`);
        assert.ok(samples.every(s => s.audio !== null), "The audible timecode disappeared");
        const audioError = Math.max(...samples.map(s => Math.abs(s.t - s.audio - speed * s.windowDelay)));
        const pvError = Math.max(...samples.map(s => Math.abs(s.t - s.video)));
        const first = samples[0], last = samples.at(-1);
        const measuredRate = (last.audio - first.audio) / (last.contextTime - first.contextTime);
        console.log(`${mobile ? "touch" : "desktop"} ${speed}×: ${Math.min(...frequencies).toFixed(2)}–${Math.max(...frequencies).toFixed(2)} Hz, tempo ${measuredRate.toFixed(3)}, chart/audio ${(audioError*1000).toFixed(0)}ms, chart/PV ${(pvError*1000).toFixed(0)}ms`);
        assert.ok(Math.abs(measuredRate - speed) < .06, `Heard ${measuredRate}× instead of ${speed}×`);
        assert.ok(audioError < .10 && pvError < .18, `At ${speed}×: chart/audio ${audioError}s, chart/PV ${pvError}s`);
    }

    // Start once, then change speeds on a sustained note without seeking or pausing.
    await seek(1.1, { playing: true });
    for (const speed of [0.1, 0.25, 0.5, 0.75, 0.9, 1, 1.1, 1.35, 1.5, 2]) {
        const before = +report.time;
        await change({ options: { ...intent.options, speed } });
        await delay(320);
        assert.ok(+report.time >= before - .02 && +report.time <= before + speed * .8 + .4, "Speed change jumped in the song");
        await read();
        await delay(1150);
        checkPlaying((await read()).samples.filter(s => s.playing), speed);
    }
    for (const [position, speed] of [[7.3, .5], [2.3, 2]]) {
        await seek(position, { options: { ...intent.options, speed } });
        await delay(400);
        await read();
        await delay(900);
        checkPlaying((await read()).samples.filter(s => s.playing), speed);
    }

    await seek(0, { playing: false, options: { ...intent.options, speed: 1, effects: .55 } });
    await read();
    await change({ playing: true });
    await until(() => +report.time >= 2.25);
    const { hits } = await read();
    for (const beat of [.25, .75, 1.25, 1.75]) {
        assert.ok(hits.some(t => t >= beat - .035 && t < beat + .09), `Expected a hit near audible beat ${beat}s, got ${hits}`);
    }

    await seek(10, { options: { ...intent.options, effects: 0 } });
    await delay(450);
    const full = (await read()).tone.db;
    for (const [gain, bgmVolume] of [[.5, 1], [1, .25], [0, 1], [1, 0], [1, 1]]) {
        await change({ gain, options: { ...intent.options, bgmVolume } });
        await delay(260);
        const tone = (await read()).tone;
        const level = gain * bgmVolume;
        if (!level) assert.equal(tone.hz, null, "Muted song is still audible");
        else assert.ok(Math.abs(tone.db - full - 20 * Math.log10(level)) < 1.8, `Incorrect gain ${level}: ${tone.db} dB, full ${full} dB`);
    }
    // Pause while a playing seek is in flight, then move both backwards and forwards while parked.
    await seek(10, { playing: true });
    await change({ playing: false });
    const parked = +report.time;
    if (mobile) await page.setViewportSize({ width: 844, height: 390 });
    await delay(1200);
    let output = await read();
    assert.ok(output.paused && Math.abs(output.video - parked) < .1 && Math.abs(+report.time - parked) < .005, "PV resumed after pause");
    assert.equal(output.tone.hz, null, "The paused song is still audible");
    for (const t of [2.75, 12.5]) {
        await seek(t, { playing: false });
        await delay(250);
        output = await read();
        assert.ok(output.paused && Math.abs(output.video - t) < .075 && Math.abs(+report.time - t) < .01, "Paused seek missed its target");
    }
    await seek(19.3, { playing: true });
    await until(() => report.play === "0" && +report.time >= 19.99);
    await page.close();
}

await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
let browser;
try {
    browser = await chromium.launch({ executablePath: process.env.CHROMIUM, headless: true,
        args: ["--enable-unsafe-swiftshader", "--autoplay-policy=no-user-gesture-required"] });
    await verify(browser, false);
    await verify(browser, true);
} finally {
    await browser?.close();
    server.closeAllConnections();
    server.close();
}
