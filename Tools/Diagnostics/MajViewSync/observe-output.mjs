// Runs inside the browser. The steady tone measures pitch and level. The rising tone encodes
// absolute song time in the PCM itself, even after a seek. Neither needs the transport clock.
export function observeOutput() {
    let video, mix, song, right, forward;
    const samples = [], hits = [];
    const create = document.createElement.bind(document);
    document.createElement = function (name, ...args) {
        const element = create(name, ...args);
        if (name === "video") video = element;
        return element;
    };

    const connect = AudioNode.prototype.connect;
    function tap(source, existing, output = 0) {
        const analyser = existing?.analyser ?? source.context.createAnalyser();
        analyser.fftSize = 4096;
        analyser.smoothingTimeConstant = 0;
        connect.call(source, analyser, output, 0);
        return existing ?? { analyser, bins: new Float32Array(analyser.frequencyBinCount) };
    }
    AudioNode.prototype.connect = function (destination, ...args) {
        if (destination === this.context.destination) mix = tap(this, mix);
        if (this instanceof AudioWorkletNode) {
            song = tap(this, song);
            const splitter = this.context.createChannelSplitter(2);
            connect.call(this, splitter);
            right = tap(splitter, right, 1);
        }
        return connect.call(this, destination, ...args);
    };

    function peak(meter, low, high) {
        const { analyser, bins } = meter;
        analyser.getFloatFrequencyData(bins);
        const binHz = analyser.context.sampleRate / analyser.fftSize;
        let best = Math.ceil(low / binHz);
        for (let i = best + 1; i <= Math.floor(high / binHz); i++) {
            if (bins[i] > bins[best]) best = i;
        }
        const db = bins[best];
        if (!(db > -85)) return { hz: null, db: -Infinity };
        // Parabolic interpolation around the blackman-windowed spectral peak (log magnitude).
        const left = bins[best - 1], right = bins[best + 1];
        const fraction = 0.5 * (left - right) / (left - 2 * db + right);
        return { hz: (best + fraction) * binHz, db };
    }

    function songTime() {
        if (!song) return null;
        const hz = peak(song, 600, 2250).hz;
        return hz === null ? null : (hz - 650) / 75;
    }
    const windowDelay = () => song.analyser.fftSize / (2 * song.analyser.context.sampleRate);
    const start = AudioBufferSourceNode.prototype.start;
    AudioBufferSourceNode.prototype.start = function (when = 0, ...args) {
        const time = songTime();
        if (time !== null) hits.push(time + windowDelay() + Math.max(0, when - this.context.currentTime));
        return start.call(this, when, ...args);
    };
    Object.defineProperty(window, "majPosition", {
        get: () => forward,
        set: callback => { forward = (t, length, playing) => {
            if (song && mix) {
                samples.push({ t, playing, audio: songTime(), windowDelay: windowDelay(), contextTime: song.analyser.context.currentTime,
                    tone: peak(mix, 55, 550), rightHz: peak(right, 55, 550).hz, video: video?.currentTime, muted: video?.muted || video?.volume === 0 });
            }
            callback(t, length, playing);
        }; }
    });
    window.readOutput = () => ({ samples: samples.splice(0), hits: hits.splice(0), video: video?.currentTime,
        paused: video?.paused, tone: mix ? peak(mix, 55, 550) : null });
}
