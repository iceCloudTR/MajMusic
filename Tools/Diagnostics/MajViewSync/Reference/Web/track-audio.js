"use strict";

// The WebGL renderer reads this clock in source-song seconds. Unity owns the hit sounds.
class MajTrackAudio {
    static async prepare(context, signal, onError) {
        if (!context?.audioWorklet) throw new Error("当前谱面组件无法加载保调音轨");
        const response = await fetch("track", { signal });
        if (!response.ok) throw new Error("无法读取谱面音轨");
        const audio = await context.decodeAudioData(await response.arrayBuffer());
        signal.throwIfAborted();

        SignalsmithStretch.moduleUrl = new URL("tempo-worklet.js", document.baseURI).href;
        // One unconnected input selects buffered playback. The stereo output also accepts mono songs.
        const node = await SignalsmithStretch(context, { numberOfInputs: 1, numberOfOutputs: 1,
            outputChannelCount: [Math.max(2, audio.numberOfChannels)] });
        const track = new MajTrackAudio(context, node, audio.duration);
        const processorError = () => new Error("谱面音轨处理失败");
        let cancel;
        const interrupted = new Promise((_, reject) => {
            cancel = () => reject(signal.reason);
            signal.addEventListener("abort", cancel, { once: true });
            node.onprocessorerror = () => reject(processorError());
        });
        try {
            signal.throwIfAborted();
            const channels = Array.from({ length: audio.numberOfChannels }, (_, i) => audio.getChannelData(i));
            track.peaks = MajTrackAudio.waveform(channels, audio.length);
            // Hand ownership of the complete PCM planes to the worklet. Arbitrary seeks then use one buffer.
            await Promise.race([node.addBuffers(channels, channels.map(channel => channel.buffer)), interrupted]);
            signal.throwIfAborted();
            node.onprocessorerror = () => onError(processorError());
            return track;
        } catch (error) {
            track.dispose();
            throw error;
        } finally {
            signal.removeEventListener("abort", cancel);
        }
    }

    static waveform(channels, length) {
        const peaks = Array(128);
        for (let bin = 0; bin < peaks.length; bin++) {
            const first = Math.floor(bin * length / peaks.length);
            const end = Math.floor((bin + 1) * length / peaks.length);
            let peak = 0;
            for (const channel of channels) {
                for (let i = first; i < end; i++) peak = Math.max(peak, Math.abs(channel[i]));
            }
            peaks[bin] = Math.min(255, Math.round(peak * 255));
        }
        return peaks;
    }

    constructor(context, node, duration) {
        this.context = context;
        this.node = node;
        this.duration = duration;
        this.offset = 0;
        this.rate = 0;
        this.started = 0;
        this.gate = context.createGain();
        this.gate.gain.value = 0;
        this.volume = context.createGain();
        node.connect(this.gate).connect(this.volume).connect(context.destination);
    }

    setVolume(gain) {
        this.volume.gain.value = Math.max(0, Math.min(1, gain));
    }

    position() {
        const elapsed = Math.max(0, this.context.currentTime - this.started);
        return Math.min(this.duration, this.offset + elapsed * this.rate);
    }

    start(position, rate) {
        const now = this.context.currentTime;
        if (this.context.state === "suspended") void this.context.resume().catch(() => {});
        // Allow a short preroll on a cold start or seek. Gate out the previous note's tail.
        this.started = now + .035;
        this.offset = Math.max(0, Math.min(this.duration, position));
        this.gate.gain.cancelScheduledValues(now);
        this.gate.gain.setValueAtTime(0, now);
        this.gate.gain.setValueAtTime(0, this.started);
        this.gate.gain.linearRampToValueAtTime(1, this.started + .004);
        this.schedule(rate);
    }

    setRate(rate) {
        if (!this.rate) return;
        // Preserve phase and level when turning the speed dial during a sustained note.
        this.offset = this.position();
        this.started = Math.max(this.started, this.context.currentTime);
        this.schedule(rate);
    }

    schedule(rate) {
        this.rate = Math.max(.1, Math.min(2, rate));
        void this.node.schedule({ active: true, input: this.offset, output: this.started, rate: this.rate, semitones: 0 });
    }

    pause() {
        this.offset = this.position();
        this.rate = 0;
        const now = this.context.currentTime;
        this.gate.gain.cancelScheduledValues(now);
        this.gate.gain.setValueAtTime(0, now);
        void this.node.stop(now);
    }

    dispose() {
        this.node.onprocessorerror = null;
        this.node.disconnect();
        this.gate.disconnect();
        this.volume.disconnect();
        void this.node.dropBuffers();
        this.node.port.close();
    }
}
