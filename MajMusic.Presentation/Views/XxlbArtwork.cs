#nullable enable

using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace MajMusic.Presentation.Views
{
    /// <summary>Bundled companion art and input masks for the fixed poster and three Game poses.</summary>
    internal static class XxlbArtwork
    {
        internal const int Side = 160;
        private const int MaskSide = 48;
        private static readonly Lazy<byte[]> Silhouettes = new(LoadSilhouettes);
        private static readonly Lazy<Bitmap> Still = new(() => LoadBitmap("list-still.png"));
        internal static Bitmap Poster => Still.Value;

        internal sealed record Reaction(int Clip, string FirstLine, string SecondLine);
        internal static readonly Reaction[] Reactions =
        [
            new(1, "嘿，被你发现啦。", "再戳就要害羞啦。"),
            new(2, "今天也要玩得开心呀！", "祝你下一把 AP！"),
            new(3, "轻一点嘛……", "呜，先让我缓一缓。")
        ];

        internal static Uri Asset(string name) => new($"avares://MajMusic.Presentation/Assets/Xxlb/{name}");

        internal static Bitmap LoadBitmap(string name)
        {
            using var stream = AssetLoader.Open(Asset(name));
            return new Bitmap(stream);
        }

        internal static bool Contains(int mask, Rect destination, Point point)
        {
            if (point.X < destination.X || point.Y < destination.Y || point.X >= destination.Right || point.Y >= destination.Bottom)
            {
                return false;
            }
            var x = (int)((point.X - destination.X) * MaskSide / destination.Width);
            var y = (int)((point.Y - destination.Y) * MaskSide / destination.Height);
            var bit = (mask * MaskSide + y) * MaskSide + x;
            return (Silhouettes.Value[bit >> 3] & (1 << (bit & 7))) != 0;
        }

        private static byte[] LoadSilhouettes()
        {
            using var stream = AssetLoader.Open(Asset("sprite-masks.bin"));
            var data = new byte[4 * MaskSide * MaskSide / 8];
            stream.ReadExactly(data);
            return data;
        }
    }
}
