#nullable enable

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using LibVLCSharp.Shared;
using MajMusic.Core.Models;
using MajMusicView;
using NAudio.CoreAudioApi;

namespace MajMusic.Preview
{
    /// <summary>Dispatches short independent feedback voices without blocking the chart clock.</summary>
    internal sealed class DesktopChartEffects : IAsyncDisposable
    {
        private readonly LibVLC _engine;
        private readonly string? _deviceId;
        private readonly Channel<Cue> _queue = Channel.CreateBounded<Cue>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        private readonly Voice?[] _voices = new Voice[Enum.GetValues<ChartPracticeEffect>().Length];
        private readonly DesktopChartEffectMixer? _mixer;
        private readonly Task _worker;
        private int _generation;

        internal DesktopChartEffects(LibVLC engine, string? deviceId)
        {
            _engine = engine;
            _deviceId = deviceId;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    _mixer = new DesktopChartEffectMixer(deviceId);
                }
                catch (Exception exception) when (exception is COMException or NAudio.MmException or NotSupportedException or ArgumentException)
                {
                    Trace.TraceWarning("MajMusic Windows feedback output could not be opened: {0}", exception.Message);
                }
            }
            _worker = Task.Run(RunAsync);
        }

        internal void Play(ChartPracticeEffect effect, double gain)
        {
            if (gain > 0 && _mixer?.TryPlay(effect, gain) != true)
            {
                _queue.Writer.TryWrite(new Cue(effect, (int)Math.Round(Math.Clamp(gain, 0, 1) * 100), Volatile.Read(ref _generation)));
            }
        }

        /// <summary>Applies changed settings to voices already playing on the Windows mixer.</summary>
        /// <param name="options">The current practice channel levels.</param>
        /// <param name="gain">The player's master gain.</param>
        internal void ApplyMix(ChartPracticeOptions options, double gain) => _mixer?.ApplyMix(options, gain);

        internal void StopAll()
        {
            _mixer?.StopAll();
            var generation = Interlocked.Increment(ref _generation);
            _queue.Writer.TryWrite(new Cue(default, 0, generation));
        }

        internal void Stop(ChartPracticeEffect effect)
        {
            _mixer?.Stop(effect);
            _queue.Writer.TryWrite(new Cue(effect, 0, Volatile.Read(ref _generation), Stop: true));
        }

        private async Task RunAsync()
        {
            var playingGeneration = 0;
            var outputDevice = new Lazy<string?>(ResolveFallbackDevice);
            try
            {
                await foreach (var cue in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    if (cue.Generation != Volatile.Read(ref _generation))
                    {
                        continue;
                    }
                    if (cue.Generation != playingGeneration)
                    {
                        foreach (var active in _voices)
                        {
                            active?.Stop();
                        }
                        playingGeneration = cue.Generation;
                    }
                    if (cue.Stop)
                    {
                        _voices[(int)cue.Effect]?.Stop();
                        continue;
                    }
                    if (cue.Volume == 0)
                    {
                        continue;
                    }
                    // MajView retriggers the channel's AudioSource, including while its previous sample is still playing.
                    var voice = _voices[(int)cue.Effect] ??= new Voice(_engine, cue.Effect, outputDevice.Value);
                    voice.Play(cue.Volume);
                }
            }
            catch (VLCException exception)
            {
                Trace.TraceWarning("MajMusic native preview effects stopped: {0}", exception.Message);
            }
            finally
            {
                foreach (var voice in _voices)
                {
                    voice?.Dispose();
                }
            }
        }

        private string? ResolveFallbackDevice()
        {
            if (_deviceId is null || !OperatingSystem.IsWindows())
            {
                return _deviceId;
            }
            // DirectSound identifies the endpoint by its GUID, while the normal output uses the full MMDevice ID.
            try
            {
                using var devices = new MMDeviceEnumerator();
                using var endpoint = devices.GetDevice(_deviceId);
                var properties = endpoint.Properties;
                var key = PropertyKeys.PKEY_AudioEndpoint_GUID;
                if (properties.Contains(key) && Guid.TryParse(properties[key].Value?.ToString(), out var guid))
                {
                    return guid.ToString("B");
                }
            }
            catch (Exception exception) when (exception is COMException or ArgumentException)
            {
                Trace.TraceWarning("MajMusic feedback endpoint is unavailable: {0}", exception.Message);
            }
            return null;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            _mixer?.Dispose();
            _queue.Writer.TryComplete();
            await _worker.ConfigureAwait(false);
        }

        private readonly record struct Cue(ChartPracticeEffect Effect, int Volume, int Generation, bool Stop = false);

        private sealed class Voice : IDisposable
        {
            private readonly ReadOnlyMemory<byte> _pcm;
            private readonly byte[] _wave;
            private readonly MemoryStream _stream;
            private readonly StreamMediaInput _input;
            private readonly Media _media;
            private readonly MediaPlayer _player;
            private int _volume = 100;

            internal Voice(LibVLC engine, ChartPracticeEffect effect, string? deviceId)
            {
                using var original = ChartEffectAudio.OpenWave(effect);
                _pcm = ChartEffectAudio.GetPcm(effect);
                _wave = new byte[checked((int)original.Length)];
                original.ReadExactly(_wave);
                _stream = new MemoryStream(_wave, writable: false);
                _input = new StreamMediaInput(_stream);
                _media = new Media(engine, _input, ":demux=wav", ":no-video", ":file-caching=50");
                _player = new MediaPlayer(_media);
                if (OperatingSystem.IsWindows())
                {
                    // VLC's default Windows output shares its session volume with the soundtrack.
                    _player.SetAudioOutput("directsound");
                    if (deviceId is not null)
                    {
                        _player.SetOutputDevice(deviceId, "directx");
                    }
                }
                else if (deviceId is not null)
                {
                    _player.SetOutputDevice(deviceId);
                }
            }

            internal void Play(int volume)
            {
                Stop();
                // Apply the level before opening the output so even the first attack uses the correct gain.
                if (volume != _volume)
                {
                    var source = MemoryMarshal.Cast<byte, short>(_pcm.Span);
                    var target = MemoryMarshal.Cast<byte, short>(_wave.AsSpan(_wave.Length - _pcm.Length));
                    for (var i = 0; i < source.Length; i++)
                    {
                        target[i] = (short)(source[i] * volume / 100);
                    }
                    _volume = volume;
                }
                _stream.Position = 0;
                _player.Play();
            }

            internal void Stop() => _player.Stop();

            public void Dispose()
            {
                Stop();
                _player.Dispose();
                _media.Dispose();
                _input.Dispose();
                _stream.Dispose();
            }
        }
    }
}
