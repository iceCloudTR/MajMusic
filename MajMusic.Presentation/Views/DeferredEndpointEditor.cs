#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MajMusic.Presentation.Views
{
    /// <summary>Installs an interactive endpoint editor after its scrolling viewport settles.</summary>
    public sealed class DeferredEndpointEditor : Decorator
    {
        private static readonly TimeSpan ScrollQuietInterval = TimeSpan.FromMilliseconds(90);
        private DispatcherTimer? _settle;
        private Rect _viewport;
        private Control? _editor;
        private Control? _placeholder;

        /// <summary>Gets or sets the editor template for a stable, visible card.</summary>
        public IDataTemplate? EditorTemplate { get; set; }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (_editor is not null && ReferenceEquals(Child, _editor))
            {
                // A recycled container must rejoin the tree with only its lightweight preview.
                Child = _placeholder;
            }
            EffectiveViewportChanged += OnViewportChanged;
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            EffectiveViewportChanged -= OnViewportChanged;
            _settle?.Stop();
            _viewport = default;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
        {
            _viewport = e.EffectiveViewport;
            _settle?.Stop();
            if (IsEditorInViewport())
            {
                _settle ??= new DispatcherTimer(ScrollQuietInterval, DispatcherPriority.Background, ShowEditor);
                _settle.Start();
            }
        }

        private bool IsEditorInViewport() => IsEffectivelyVisible && new Rect(Bounds.Size).Intersects(_viewport);

        private void ShowEditor(object? sender, EventArgs e)
        {
            _settle!.Stop();
            if (!IsEditorInViewport() || DataContext is not { } card)
            {
                return;
            }
            _editor ??= EditorTemplate?.Build(card);
            if (_editor is null)
            {
                return;
            }
            _placeholder = Child;
            _settle = null;
            EffectiveViewportChanged -= OnViewportChanged;
            Child = _editor;
        }
    }
}
