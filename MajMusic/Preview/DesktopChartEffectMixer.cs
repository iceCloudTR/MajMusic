#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MajMusic.Core.Models;
using MajMusicView;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MajMusic.Preview
{
    /// <summary>Mixes preloaded one-shots on a continuous Windows output stream.</summary>
    internal sealed class DesktopChartEffectMixer : IWaveProvider, IDisposable
    {
        private const int OutputRate = 48_000;
        private const int Channels = 2;
        private const double PitchStep = (double)ChartEffectAudio.SampleRate / OutputRate;
        private readonly object _gate = new();
        private readonly WasapiOut _output;
        private readonly MMDevice _endpoint;
        private readonly Voice[] _voices = new Voice[Enum.GetValues<ChartPracticeEffect>().Length];
        private bool _stopped;

        [SupportedOSPlatform("windows")]
        internal DesktopChartEffectMixer(string? deviceId)
        {
            using var devices = new MMDeviceEnumerator();
            _endpoint = deviceId is null
                ? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : devices.GetDevice(deviceId);
            try
            {
                _output = new WasapiOut(_endpoint, AudioClientShareMode.Shared, useEventSync: true, latency: 20);
                _output.PlaybackStopped += OnOutputStopped;
                _output.Init(this);
                _output.Play();
            }
            catch
            {
                _output?.Dispose();
                _endpoint.Dispose();
                throw;
            }
        }

        /// <inheritdoc />
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(OutputRate, Channels);

        internal bool TryPlay(ChartPracticeEffect effect, double gain)
        {
            var pcm = ChartEffectAudio.GetPcm(effect);
            lock (_gate)
            {
                if (_stopped)
                {
                    return false;
                }
                _voices[(int)effect] = new Voice(pcm, (float)Math.Clamp(gain, 0, 1));
                return true;
            }
        }

        /// <summary>Updates active gains without restarting or moving the audio sample positions.</summary>
        /// <param name="options">The current practice channel levels.</param>
        /// <param name="gain">The player's master gain.</param>
        internal void ApplyMix(ChartPracticeOptions options, double gain)
        {
            lock (_gate)
            {
                for (var index = 0; index < _voices.Length; index++)
                {
                    ref var voice = ref _voices[index];
                    if (!voice.Pcm.IsEmpty)
                    {
                        var channel = ChartEffectAudio.ChannelGain((ChartPracticeEffect)index, options);
                        voice.Gain = (float)Math.Clamp(gain * options.Effects * channel, 0, 1);
                    }
                }
            }
        }

        internal void StopAll()
        {
            lock (_gate)
            {
                Array.Clear(_voices);
            }
        }

        internal void Stop(ChartPracticeEffect effect)
        {
            lock (_gate)
            {
                _voices[(int)effect] = default;
            }
        }

        /// <inheritdoc />
        public int Read(byte[] buffer, int offset, int count)
        {
            var output = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
            output.Clear();
            var hasVoices = false;
            lock (_gate)
            {
                for (var index = 0; index < _voices.Length; index++)
                {
                    ref var voice = ref _voices[index];
                    if (voice.Pcm.IsEmpty)
                    {
                        continue;
                    }
                    hasVoices = true;
                    var samples = MemoryMarshal.Cast<byte, short>(voice.Pcm.Span);
                    var gain = voice.Gain / 32768f;
                    for (var target = 0; target + 1 < output.Length; target += Channels)
                    {
                        var source = (int)voice.Position;
                        if (source >= samples.Length)
                        {
                            break;
                        }
                        var next = source + 1 < samples.Length ? samples[source + 1] : 0;
                        var value = (samples[source] + (next - samples[source]) * (float)(voice.Position - source)) * gain;
                        output[target] += value;
                        output[target + 1] += value;
                        voice.Position += PitchStep;
                    }
                    if (voice.Position >= samples.Length)
                    {
                        voice = default;
                    }
                }
            }
            if (!hasVoices)
            {
                return count;
            }
            var peak = 1f;
            foreach (var sample in output)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }
            if (peak > 1)
            {
                // Lower only an overfull mix block so a dense chord keeps its attack shape.
                var gain = 1 / peak;
                for (var index = 0; index < output.Length; index++)
                {
                    output[index] *= gain;
                }
            }
            return count;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _output.PlaybackStopped -= OnOutputStopped;
            _output.Dispose();
            _endpoint.Dispose();
        }

        private void OnOutputStopped(object? sender, StoppedEventArgs e)
        {
            lock (_gate)
            {
                _stopped = true;
                Array.Clear(_voices);
            }
            if (e.Exception is { } exception)
            {
                Trace.TraceWarning("MajMusic Windows feedback playback stopped: {0}", exception.Message);
            }
        }

        private struct Voice(ReadOnlyMemory<byte> pcm, float gain)
        {
            internal readonly ReadOnlyMemory<byte> Pcm = pcm;
            internal float Gain = gain;
            internal double Position;
        }
    }
}
