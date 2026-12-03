#nullable enable

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>A piece of the app UI to expose through a native chart surface, relative to its full bounds.</summary>
    /// <param name="Bounds">Rectangle in fractions of the surface width and height.</param>
    /// <param name="Radius">Corner radius as a fraction of the surface's shorter side.</param>
    public readonly record struct PracticeCutout(Rect Bounds, double Radius)
    {
        /// <summary>Rounds outwards using the native client size, which can settle after app layout during rotation.</summary>
        public PixelRect GetPixelBounds(int width, int height)
        {
            var left = (int)Math.Floor(Bounds.X * width);
            var top = (int)Math.Floor(Bounds.Y * height);
            return new PixelRect(left, top, (int)Math.Ceiling(Bounds.Right * width) - left,
                (int)Math.Ceiling(Bounds.Bottom * height) - top);
        }

        /// <summary>Scales the app button's corner radius to the native surface.</summary>
        public int GetPixelRadius(int width, int height) => (int)Math.Round(Radius * Math.Min(width, height));
    }

    public sealed partial class PracticeStage
    {
        private readonly List<PracticeCutout> _pendingCutouts = new(12);
        private PracticeCutout[] _cutouts = [];
        private IPracticeDisc? _nativeDisc;

        internal void SetNativeDisc(IPracticeDisc? disc)
        {
            _nativeDisc = disc;
            if (disc is not null)
            {
                disc.SetOverlayCutouts(_cutouts);
                InvalidateArrange();
            }
        }

        // A native WebView paints above this panel. Expose only individual visible controls where they touch the disc,
        // including hit testing. The empty cells between speed buttons must still show the chart.
        private void UpdateOverlayCutouts(Rect disc)
        {
            if (_nativeDisc is null)
            {
                return;
            }
            _pendingCutouts.Clear();
            if (disc.Width > 0 && disc.Height > 0)
            {
                foreach (var child in Children)
                {
                    if (!child.IsVisible || GetSlot(child) is PracticeSlot.Disc or PracticeSlot.Timeline)
                    {
                        continue;
                    }
                    if (child is Panel group)
                    {
                        foreach (var button in group.Children)
                        {
                            AddCutout(button, group.Bounds.Position, disc);
                        }
                    }
                    else
                    {
                        AddCutout(child, default, disc);
                    }
                }
            }
            if (!CollectionsMarshal.AsSpan(_pendingCutouts).SequenceEqual(_cutouts))
            {
                _cutouts = _pendingCutouts.ToArray();
                _nativeDisc.SetOverlayCutouts(_cutouts);
            }
        }

        private void AddCutout(Control control, Point parentOrigin, Rect disc)
        {
            var bounds = control.Bounds;
            if (!control.IsVisible || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }
            var origin = new Point(parentOrigin.X + bounds.X, parentOrigin.Y + bounds.Y);
            if (control is TextBlock label)
            {
                // Native chart surfaces paint in a separate layer. Expose only the occupied lines where the disc
                // intersects a counter, including when a compact window cannot fit all three rows in its corner.
                var y = origin.Y + label.Padding.Top;
                foreach (var line in label.TextLayout.TextLines)
                {
                    var lineBounds = new Rect(origin.X + label.Padding.Left + line.Start, y, line.Width, line.Height);
                    AddCutout(lineBounds, disc, 1);
                    y += line.Height;
                }
                return;
            }
            AddCutout(new Rect(origin, bounds.Size), disc, control is Button button ? button.CornerRadius.TopLeft : 0);
        }

        private void AddCutout(Rect bounds, Rect disc, double cornerRadius)
        {
            var left = bounds.X - disc.X;
            var top = bounds.Y - disc.Y;
            var radius = Math.Min(disc.Width, disc.Height) / 2;
            var centerX = disc.Width / 2;
            var centerY = disc.Height / 2;
            var dx = Math.Clamp(centerX, left, left + bounds.Width) - centerX;
            var dy = Math.Clamp(centerY, top, top + bounds.Height) - centerY;
            if (dx * dx + dy * dy >= radius * radius)
            {
                return;
            }
            var unitBounds = new Rect(left / disc.Width, top / disc.Height, bounds.Width / disc.Width, bounds.Height / disc.Height);
            _pendingCutouts.Add(new PracticeCutout(unitBounds, cornerRadius / (2 * radius)));
        }
    }
}
