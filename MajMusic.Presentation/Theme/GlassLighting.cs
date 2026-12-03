#nullable enable

using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.VisualTree;
using MajMusic.Presentation.ViewModels;
using MajMusic.Presentation.Views;
using TKCode.Arc.Motion;
using TKCode.Arc.Primitives;

namespace MajMusic.Presentation.Theme
{
    /// <summary>Keeps a soft upper-left reflection across the glass controls of one music shell.</summary>
    internal sealed class GlassLighting : IDisposable, IObserver<object?>
    {
        private static readonly AttachedProperty<GlassLighting?> ScopeProperty =
            AvaloniaProperty.RegisterAttached<GlassLighting, StyledElement, GlassLighting?>("Scope", inherits: true);
        private static readonly Uri RimSource = new("avares://MajMusic.Presentation/Styles/LiquidGlassRims.axaml");
        private static readonly MotionSpec Drift = MotionSpec.Tween(MusicMotion.SurfaceDuration, MusicMotion.InOut);
        private const double RestOffset = .20;
        private const double MaxOffsetChange = .01;

        private readonly MainView _view;
        private readonly MotionValue<double> _bias;
        private readonly IDisposable _materialSubscription;
        private readonly List<(Control Surface, double Bias)> _menus = [];
        private GradientStops? _ramp;
        private Color _peakColor;
        private MainViewModel? _owner;
        private ResourceInclude? _rims;
        private bool _sheetOpen;

        /// <summary>Mounts independent rim brushes and a single interruptible light on the attached shell.</summary>
        public GlassLighting(MainView view)
        {
            _view = view;
            ObserveOwner();
            _bias = new MotionValue<double>(view, DesiredBias(), MotionVectors.Double);
            _bias.Changed += PaintBias;
            view.SetValue(ScopeProperty, this);
            ArcMotion.SetTracks(view, true);
            view.Classes.CollectionChanged += OnMotionPolicyChanged;
            view.PropertyChanged += OnViewPropertyChanged;
            view.ActualThemeVariantChanged += OnThemeChanged;
            _materialSubscription = view.GetResourceObservable("MusicRefractsArtwork").Subscribe(this);
        }

        /// <summary>Finds the shell through the logical owner, including inside a native popup window.</summary>
        public static GlassLighting? Find(StyledElement? element) => element?.GetValue(ScopeProperty);

        /// <summary>Applies the reflection bias of the exposed mobile inspector.</summary>
        public void SetSheetOpen(bool open)
        {
            _sheetOpen = open;
            Retarget();
        }

        /// <summary>Samples an opening menu's anchor once for a small displacement within the shared highlight.</summary>
        public void OpenMenu(Control surface, Control? anchor)
        {
            if (_menus.Exists(menu => menu.Surface == surface))
            {
                return;
            }
            var bias = .50;
            if (anchor is not null && _view.Bounds is { Width: > 0, Height: > 0 } bounds
                && anchor.TranslatePoint(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), _view) is { } center)
            {
                bias += .24 * (Math.Clamp(center.X / bounds.Width, 0, 1) - .5)
                      + .20 * (Math.Clamp(center.Y / bounds.Height, 0, 1) - .5);
            }
            // Keep even deeply nested submenus close to the reflection on their parent.
            for (var i = _menus.Count - 1; i >= 0; i--)
            {
                if (anchor is not null && _menus[i].Surface is ArcPopup { Surface: { } parent }
                    && (parent == anchor || parent.IsVisualAncestorOf(anchor)))
                {
                    bias = Math.Min(.80, _menus[i].Bias + .10);
                    break;
                }
            }
            _menus.Add((surface, bias));
            Retarget();
        }

        /// <summary>Restores the remaining menu or the current page when a popup closes out of order.</summary>
        public void CloseMenu(Control surface)
        {
            if (_menus.RemoveAll(menu => menu.Surface == surface) > 0)
            {
                Retarget();
            }
        }

        /// <summary>Detaches the frame writer and all workspace, palette and popup references.</summary>
        public void Dispose()
        {
            _materialSubscription.Dispose();
            _view.ActualThemeVariantChanged -= OnThemeChanged;
            _view.PropertyChanged -= OnViewPropertyChanged;
            _view.Classes.CollectionChanged -= OnMotionPolicyChanged;
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerPropertyChanged;
            }
            _view.ClearValue(ScopeProperty);
            _bias.Changed -= PaintBias;
            _bias.Dispose();
            UnmountRims();
            _menus.Clear();
        }

        void IObserver<object?>.OnNext(object? value)
        {
            if (value is true && _rims is null)
            {
                _rims = new ResourceInclude(RimSource) { Source = RimSource };
                SelectRamp();
                _view.Resources.MergedDictionaries.Add(_rims);
                Retarget();
            }
            else if (value is not true && _rims is not null)
            {
                _bias.Stop();
                UnmountRims();
            }
        }

        void IObserver<object?>.OnCompleted() { }
        void IObserver<object?>.OnError(Exception error) { }

        private void UnmountRims()
        {
            if (_rims is { } rims)
            {
                _rims = null;
                _ramp = null;
                _view.Resources.MergedDictionaries.Remove(rims);
            }
        }

        private void SelectRamp()
        {
            _ramp = null;
            if (_rims is { } rims && rims.TryGetResource("MusicRimStops", _view.ActualThemeVariant, out var ramp)
                && ramp is GradientStops { Count: >= 3 } stops
                && rims.TryGetResource("MusicRimPeakColor", _view.ActualThemeVariant, out var peak) && peak is Color color)
            {
                _ramp = stops;
                _peakColor = color;
                PaintBias(_bias.Value);
            }
        }

        private void OnThemeChanged(object? sender, EventArgs e)
        {
            SelectRamp();
            Retarget();
        }

        private void OnMotionPolicyChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_bias.IsAnimating && ArcMotion.GetEffectiveLevel(_view) != ArcMotionLevel.Full)
            {
                _bias.Jump(_bias.Target);
            }
        }

        private void ObserveOwner()
        {
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerPropertyChanged;
            }
            _owner = _view.DataContext as MainViewModel;
            if (_owner is not null)
            {
                _owner.PropertyChanged += OnOwnerPropertyChanged;
            }
        }

        private void OnViewPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == StyledElement.DataContextProperty)
            {
                ObserveOwner();
            }
            else if (change.Property != MainView.SelectedSectionIndexProperty && change.Property != MainView.IsMobileLayoutProperty)
            {
                return;
            }
            Retarget();
        }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.HomeMode) or nameof(MainViewModel.IsSearchExpanded)
                or nameof(MainViewModel.IsSongDetailsExpanded) or nameof(MainViewModel.IsSongChartPreviewSelected)
                or nameof(MainViewModel.IsChartFullscreen) or nameof(MainViewModel.ShowPreviewVideo) or nameof(MainViewModel.IsMuted))
            {
                Retarget();
            }
        }

        private double PageBias() => _owner switch
        {
            { IsChartFullscreen: true } => .24,
            { IsSongDetailsExpanded: true, IsSongChartPreviewSelected: true } => -.28,
            { IsSongDetailsExpanded: true } => .18,
            _ when _sheetOpen && _view.IsMobileLayout => -.48,
            _ => _view.SelectedSectionIndex switch
            {
                1 => -.32, // Playlists
                2 => .40,  // Local directories
                3 => .16,  // Accounts
                4 => -.20 + (_owner?.ShowPreviewVideo == true ? .12 : -.12) + (_owner?.IsMuted == true ? .12 : 0),
                _ when _owner?.IsSearchExpanded == true => .44,
                _ when _owner?.HomeMode == HomeBrowseMode.Playlists => -.42,
                _ when _owner?.HomeMode == HomeBrowseMode.Library => .30,
                _ => 0     // Recommendations
            }
        };

        private double DesiredBias() => Math.Clamp(PageBias() + (_menus.Count == 0 ? 0 : _menus[^1].Bias), -1, 1);

        private void Retarget()
        {
            if (_rims is null)
            {
                return;
            }
            var target = DesiredBias();
            if (Math.Abs(target - _bias.Target) < .0001)
            {
                return;
            }
            if (_view.IsEffectivelyVisible && ArcMotion.GetEffectiveLevel(_view) == ArcMotionLevel.Full)
            {
                _ = _bias.AnimateTo(target, Drift);
            }
            else
            {
                _bias.Jump(target);
            }
        }

        private void PaintBias(double bias)
        {
            if (_ramp is not { } stops)
            {
                return;
            }
            // All bevels share this crest. Their axes and three ambient stops stay fixed during navigation.
            var crest = stops[1];
            crest.Offset = RestOffset + MaxOffsetChange * bias;
            var ambient = stops[2].Color;
            var strength = .66 + .24 * bias;
            byte Blend(byte from, byte to) => (byte)Math.Round(from + (to - from) * strength);
            crest.Color = Color.FromArgb(Blend(ambient.A, _peakColor.A), Blend(ambient.R, _peakColor.R),
                Blend(ambient.G, _peakColor.G), Blend(ambient.B, _peakColor.B));
        }
    }
}
