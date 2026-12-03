#nullable enable

using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using SkiaSharp;

namespace MajMusic.Presentation.Views
{
    /// <summary>Shared model coordinates, texture and authored motion samples for the List companion.</summary>
    internal sealed class XxlbRig : IDisposable
    {
        internal enum EyeRole : byte { None, Gaze, Expression }
        internal readonly record struct Part(int FirstVertex, int VertexCount, EyeRole Eye);
        internal sealed record Clip(double Duration, int Samples, short[] Coordinates, byte[] Opacities)
        {
            internal (int Frame, float Fraction) Sample(double seconds)
            {
                var time = Math.Clamp(seconds / Duration, 0, 1) * (Samples - 1);
                var frame = Math.Min((int)time, Samples - 2);
                return (frame, (float)(time - frame));
            }
        }

        internal Part[] Parts { get; }
        internal Part[] EyeParts { get; }
        internal Part[] GazeParts { get; }
        internal Clip[] Clips { get; }
        internal SKPoint[] UV { get; }
        internal ushort[] Indices { get; }
        internal Rect Bounds { get; }
        internal SKBitmap Texture { get; }
        internal SKPaint Paint { get; }

        private XxlbRig(BinaryReader reader, CancellationToken token)
        {
            if (reader.ReadUInt32() != 0x31424C58) // XLB1, exported by Tools/Companion/export_motion.py
            {
                throw new InvalidDataException("Unknown companion motion format.");
            }
            var vertices = reader.ReadUInt16();
            Indices = new ushort[reader.ReadUInt16()];
            Parts = new Part[reader.ReadUInt16()];
            Clips = new Clip[reader.ReadUInt16()];
            Bounds = new Rect(new Point(reader.ReadSingle(), reader.ReadSingle()), new Point(reader.ReadSingle(), reader.ReadSingle()));
            var first = 0;
            for (var i = 0; i < Parts.Length; i++)
            {
                var count = reader.ReadUInt16();
                Parts[i] = new Part(first, count, (EyeRole)reader.ReadByte());
                first += count;
            }
            EyeParts = Parts.Where(p => p.Eye != EyeRole.None).ToArray();
            GazeParts = EyeParts.Where(p => p.Eye == EyeRole.Gaze).ToArray();
            UV = new SKPoint[vertices];
            for (var i = 0; i < vertices; i++)
            {
                UV[i] = new SKPoint(reader.ReadSingle(), reader.ReadSingle());
            }
            for (var i = 0; i < Indices.Length; i++)
            {
                Indices[i] = reader.ReadUInt16();
            }
            for (var i = 0; i < Clips.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var duration = reader.ReadSingle();
                var samples = reader.ReadUInt16();
                var stride = vertices * 2;
                var coordinates = new short[checked(samples * stride)];
                reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(coordinates.AsSpan()));
                if (!BitConverter.IsLittleEndian)
                {
                    System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(coordinates, coordinates);
                }
                // Positions after frame zero are stored as signed deltas for compression.
                for (var n = stride; n < coordinates.Length; n++)
                {
                    coordinates[n] += coordinates[n - stride];
                }
                var opacity = new byte[samples * Parts.Length];
                reader.BaseStream.ReadExactly(opacity);
                Clips[i] = new Clip(duration, samples, coordinates, opacity);
            }
            token.ThrowIfCancellationRequested();
            using var stream = AssetLoader.Open(XxlbArtwork.Asset("list-texture.webp"));
            Texture = SKBitmap.Decode(stream) ?? throw new InvalidDataException("Invalid companion texture.");
            Texture.SetImmutable();
            using var image = SKImage.FromBitmap(Texture);
            using var shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear));
            Paint = new SKPaint { Shader = shader };
        }

        internal static XxlbRig Load(CancellationToken token)
        {
            using var asset = AssetLoader.Open(XxlbArtwork.Asset("list-motion.gz"));
            using var unpack = new GZipStream(asset, CompressionMode.Decompress);
            using var reader = new BinaryReader(unpack);
            return new XxlbRig(reader, token);
        }

        public void Dispose()
        {
            Paint.Dispose();
            Texture.Dispose();
        }
    }
}
