#nullable enable

using System.Runtime.InteropServices;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.DesignTokens;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Paints a faint reflection of the playing cover inside the transport's frame.</summary>
    public sealed class PlaybackGlass : InsetOutlineBorder
    {
        private static readonly IBrush GraphiteTrack = new SolidColorBrush(Color.Parse("#8997A9")).ToImmutable();
        private static readonly IBrush GraphiteProgress = new SolidColorBrush(Color.Parse("#EEF3F7")).ToImmutable();

        /// <summary>Identifies the active music or chart independently of the song being inspected.</summary>
        public static readonly StyledProperty<MusicTrack?> TrackProperty = AvaloniaProperty.Register<PlaybackGlass, MusicTrack?>(nameof(Track));
        /// <summary>Identifies the neutral pane color used when there is no artwork.</summary>
        public static readonly StyledProperty<ISolidColorBrush?> BodyProperty = AvaloniaProperty.Register<PlaybackGlass, ISolidColorBrush?>(nameof(Body));
        /// <summary>Identifies the current optical treatment.</summary>
        public static readonly StyledProperty<SurfaceStyle> MaterialProperty = AvaloniaProperty.Register<PlaybackGlass, SurfaceStyle>(nameof(Material));
        /// <summary>Shares the leased cover with the caption's miniature artwork.</summary>
        public static readonly DirectProperty<PlaybackGlass, Bitmap?> ArtworkProperty =
            AvaloniaProperty.RegisterDirect<PlaybackGlass, Bitmap?>(nameof(Artwork), glass => glass.Artwork);

        /// <summary>Owns the thumbnail cache for the attached player.</summary>
        private MainViewModel? _owner;
        /// <summary>Identifies the requested artwork while the cache resolves it.</summary>
        private CoverThumbnailCache.CoverIdentity? _identity;
        /// <summary>Pins the image displayed by the caption.</summary>
        private CoverThumbnailCache.Lease? _lease;
        /// <summary>Cancels this surface independently of other consumers of the same cover.</summary>
        private CancellationTokenSource? _pending;
        /// <summary>Backs the observable artwork property.</summary>
        private Bitmap? _artwork;
        /// <summary>Keeps the two samples across theme changes.</summary>
        private (Color Near, Color Far)? _colors;
        private Bitmap? _faceTexture;
        /// <summary>Limits resource ownership to the attached player.</summary>
        private bool _attached;

        /// <summary>Gets or sets the current owner of the timeline.</summary>
        public MusicTrack? Track
        {
            get => GetValue(TrackProperty);
            set => SetValue(TrackProperty, value);
        }

        /// <summary>Gets or sets the neutral glass color from the current palette.</summary>
        public ISolidColorBrush? Body
        {
            get => GetValue(BodyProperty);
            set => SetValue(BodyProperty, value);
        }

        /// <summary>Gets or sets the material independently of the theme palette.</summary>
        public SurfaceStyle Material
        {
            get => GetValue(MaterialProperty);
            set => SetValue(MaterialProperty, value);
        }

        /// <summary>Gets the existing decoded artwork while this player is visible.</summary>
        public Bitmap? Artwork => _artwork;

        /// <inheritdoc />
        protected override Type StyleKeyOverride => typeof(PlaybackGlass);

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _attached = true;
            RefreshOwner();
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _attached = false;
            RefreshOwner();
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == MaterialProperty)
            {
                var graphite = Material == SurfaceStyle.Maji;
                Classes.Set("graphiteTransport", graphite);
                if (graphite)
                {
                    Resources[ArcDesignTokenKind.ControlTrack] = GraphiteTrack;
                    Resources[ArcDesignTokenKind.ControlFill] = GraphiteProgress;
                }
                else
                {
                    Resources.Remove(ArcDesignTokenKind.ControlTrack);
                    Resources.Remove(ArcDesignTokenKind.ControlFill);
                }
            }
            if (change.Property == BodyProperty || change.Property == MaterialProperty)
            {
                UpdateFace();
            }
            if (change.Property == TrackProperty)
            {
                RefreshOwner(change.GetOldValue<MusicTrack?>());
            }
            else if (change.Property == DataContextProperty || change.Property == IsVisibleProperty)
            {
                RefreshOwner();
            }
        }

        /// <summary>Rebinds only when the displayed cover or its workspace changes.</summary>
        /// <param name="previousTrack">The previous transport descriptor when the music or chart takes over the player.</param>
        private void RefreshOwner(MusicTrack? previousTrack = null)
        {
            var owner = _attached && IsVisible ? DataContext as MainViewModel : null;
            var track = owner is null ? null : Track;
            CoverThumbnailCache.CoverIdentity? identity = track is null ? null : CoverThumbnailCache.Identity(track);
            var sameOwner = ReferenceEquals(owner, _owner);
            var sameSong = track is not null && MainViewModel.SamePreviewTrack(previousTrack, track);
            if (sameOwner && _identity == identity && (previousTrack is null || sameSong))
            {
                return;
            }

            if (!sameOwner)
            {
                if (_owner is not null)
                {
                    _owner.PropertyChanged -= OnOwnerCoverChanged;
                }
                if (owner is not null)
                {
                    owner.PropertyChanged += OnOwnerCoverChanged;
                }
            }
            _owner = owner;
            _identity = identity;
            _pending?.Cancel();
            _pending = null;
            if (track is not null && owner?.AcquireReadyPlayerArtwork(track) is { } ready)
            {
                SetArtwork(ready);
                return;
            }
            if (_lease is not null && (!sameOwner || !sameSong))
            {
                SetArtwork(null);
            }
            if (owner is not null && track is not null)
            {
                var request = new CancellationTokenSource();
                _pending = request;
                _ = LoadAsync(owner, track, request);
            }
        }

        private void OnOwnerCoverChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.Cover) && Artwork is null && Track is { } track
                && _owner?.AcquireReadyPlayerArtwork(track) is { } ready)
            {
                _pending?.Cancel();
                _pending = null;
                SetArtwork(ready);
            }
        }

        /// <summary>Adopts the shared image only if its surface still owns this request.</summary>
        /// <param name="owner">The view model providing artwork.</param>
        /// <param name="track">The current timeline owner.</param>
        /// <param name="request">This surface's cancellation source.</param>
        /// <returns>A task completed after releasing or displaying the acquired lease.</returns>
        private async Task LoadAsync(MainViewModel owner, MusicTrack track, CancellationTokenSource request)
        {
            try
            {
                var cover = await owner.AcquirePlayerCoverAsync(track, request.Token);
                if (ReferenceEquals(request, _pending))
                {
                    // A missing copy of this song's declared cover can still be visible through the music lease.
                    if (cover is not null || track.Cover is null)
                    {
                        SetArtwork(cover);
                    }
                }
                else
                {
                    cover?.Dispose();
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                // A detached surface or newer track owns the player now.
            }
            catch (ObjectDisposedException)
            {
                // The workspace and its cache may finish shutting down before the view detaches.
            }
            finally
            {
                if (ReferenceEquals(_pending, request))
                {
                    _pending = null;
                }
                request.Dispose();
            }
        }

        /// <summary>Publishes a new thumbnail before releasing the old image.</summary>
        /// <param name="next">The replacement lease, or null to clear the optical layer.</param>
        private void SetArtwork(CoverThumbnailCache.Lease? next)
        {
            var previous = _lease;
            _lease = next;
            SetAndRaise(ArtworkProperty, ref _artwork, next?.Bitmap);
            _colors = null;
            UpdateFace();
            previous?.Dispose();
        }

        private void EnsureGlassSamples()
        {
            if (_colors is null && _artwork is not null)
            {
                try
                {
                    _colors = SampleCover(_artwork);
                }
                catch (Exception exception) when (exception is NotSupportedException or NotImplementedException)
                {
                    // Hosts without bitmap readback can still display the artwork and neutral material.
                }
            }
        }

        /// <summary>Samples two regions of the cached cover once per song, outside the frame loop.</summary>
        /// <param name="cover">The existing thumbnail bitmap.</param>
        /// <returns>The average premultiplied samples, restored to straight colors for blending.</returns>
        private static (Color Near, Color Far) SampleCover(Bitmap cover)
        {
            var size = new PixelSize(4, 2);
            using var sample = cover.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality);
            using var pixels = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var buffer = pixels.Lock();
            sample.CopyPixels(buffer);

            Color Average(int column)
            {
                var red = 0;
                var green = 0;
                var blue = 0;
                var alpha = 0;
                for (var y = 0; y < size.Height; y++)
                {
                    for (var x = column; x < column + 2; x++)
                    {
                        var value = Marshal.ReadInt32(buffer.Address, y * buffer.RowBytes + x * 4);
                        red += (value >> 16) & 255;
                        green += (value >> 8) & 255;
                        blue += value & 255;
                        alpha += (value >> 24) & 255;
                    }
                }
                if (alpha == 0)
                {
                    return Colors.Transparent;
                }
                return Color.FromArgb((byte)(alpha / 4), (byte)Math.Min(255, red * 255 / alpha),
                    (byte)Math.Min(255, green * 255 / alpha), (byte)Math.Min(255, blue * 255 / alpha));
            }

            return (Average(0), Average(2));
        }

        /// <summary>Composes the optical tint into the face once, letting the normal border paint it in a single draw.</summary>
        private void UpdateFace()
        {
            var oldFace = _faceTexture;
            _faceTexture = null;
            if (Material == SurfaceStyle.Maji)
            {
                Background = Body;
                oldFace?.Dispose();
                return;
            }
            if (Material == SurfaceStyle.GaussianBlur && Body is { } frost && Artwork is { } cover)
            {
                _faceTexture = FrostedArtwork.CreateImage(cover, frost.Color);
                Background = _faceTexture is null ? frost : new ImageBrush(_faceTexture) { Stretch = Stretch.Fill };
                oldFace?.Dispose();
                return;
            }
            EnsureGlassSamples();
            if (_colors is not { } colors || Body is not { } body)
            {
                Background = Body;
                oldFace?.Dispose();
                return;
            }

            var baseline = body.Color;
            // Only the ambient hue reaches the chrome. The identifiable image belongs in the caption.
            var strength = baseline.R < 128 ? .16 : .07;
            Color Mix(Color source, double weight)
            {
                var amount = strength * weight * source.A / 255;
                byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
                return Color.FromArgb(baseline.A, Blend(baseline.R, source.R), Blend(baseline.G, source.G), Blend(baseline.B, source.B));
            }

            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
                GradientStops = { new(Mix(colors.Near, 1), 0), new(Mix(colors.Far, .48), .31), new(baseline, .77) }
            };
            oldFace?.Dispose();
        }
    }
}
