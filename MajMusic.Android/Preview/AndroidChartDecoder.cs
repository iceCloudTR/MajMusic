#nullable enable

using Android.Content;
using Android.Media;

namespace MajMusic.Android.Preview;

/// <summary>Drives a single local file or document track with a synchronous codec on its own worker.</summary>
internal sealed class AndroidChartDecoder : IDisposable
{
    private readonly MediaExtractor _extractor = new();
    private readonly MediaCodec.BufferInfo _info = new();
    private MediaCodec? _codec;
    private bool _inputEnded;
    private bool _ended;
    internal int Rotation { get; private set; }
    internal long HalfFrameUs { get; private set; } = 16_667;
    internal long DurationUs { get; private set; } = long.MaxValue;
    internal bool Ended => _ended;
    internal event Action<MediaFormat>? OutputFormatChanged;

    internal AndroidChartDecoder(Context context, string path, bool video)
    {
        try
        {
            if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                using var uri = global::Android.Net.Uri.Parse(path)!;
                _extractor.SetDataSource(context, uri, null);
            }
            else
            {
                using var file = new Java.IO.FileInputStream(path);
                _extractor.SetDataSource(file.FD!);
            }
            for (var i = 0; i < _extractor.TrackCount; i++)
            {
                using var format = _extractor.GetTrackFormat(i);
                var mime = format.GetString(MediaFormat.KeyMime);
                if (mime?.StartsWith(video ? "video/" : "audio/", StringComparison.Ordinal) != true) continue;
                _extractor.SelectTrack(i);
                if (video)
                {
                    Rotation = format.ContainsKey("rotation-degrees") ? format.GetInteger("rotation-degrees") : 0;
                    if (format.ContainsKey(MediaFormat.KeyFrameRate) && format.GetInteger(MediaFormat.KeyFrameRate) is > 0 and var fps)
                        HalfFrameUs = 500_000 / fps;
                    if (format.ContainsKey(MediaFormat.KeyDuration) && format.GetLong(MediaFormat.KeyDuration) is > 0 and var duration)
                        DurationUs = duration;
                    format.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatyuv420flexible);
                }
                _codec = MediaCodec.CreateDecoderByType(mime)!;
                _codec.Configure(format, null, null, MediaCodecConfigFlags.None);
                _codec.Start();
                return;
            }
            throw new InvalidDataException("The requested track is missing.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Seek(long microseconds)
    {
        _extractor.SeekTo(microseconds, MediaExtractorSeekTo.PreviousSync);
        _codec!.Flush();
        _ended = _inputEnded = false;
    }

    /// <summary>Consumes at most one decoded output; its native buffer belongs to the callback until return.</summary>
    internal void Read(Action<MediaCodec, int, MediaCodec.BufferInfo> consume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_ended) return;
        var codec = _codec!;
        var input = _inputEnded ? -1 : codec.DequeueInputBuffer(0);
        if (input >= 0)
        {
            using var buffer = codec.GetInputBuffer(input)!;
            buffer.Clear();
            var size = _extractor.ReadSampleData(buffer, 0);
            _inputEnded = size < 0;
            codec.QueueInputBuffer(input, 0, Math.Max(0, size), _inputEnded ? 0 : _extractor.SampleTime,
                _inputEnded ? MediaCodecBufferFlags.EndOfStream : MediaCodecBufferFlags.None);
            if (!_inputEnded) _extractor.Advance();
        }
        var output = codec.DequeueOutputBuffer(_info, 1000);
        if (output == (int)MediaCodecInfoState.OutputFormatChanged)
        {
            using var format = codec.OutputFormat;
            OutputFormatChanged?.Invoke(format);
        }
        if (output < 0) return;
        try
        {
            if (_info.Size > 0 && (_info.Flags & MediaCodecBufferFlags.CodecConfig) == 0) consume(codec, output, _info);
            _ended = (_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
        }
        finally
        {
            codec.ReleaseOutputBuffer(output, false);
        }
    }

    public void Dispose()
    {
        _codec?.Release();
        _codec?.Dispose();
        _extractor.Release();
        _extractor.Dispose();
        _info.Dispose();
    }
}
