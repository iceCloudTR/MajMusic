#nullable enable

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using MajMusic.Core.Models;
using MajMusic.Presentation.ViewModels;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays and edits the complete maidata document next to MajView.</summary>
    public partial class ChartSourcePane : UserControl
    {
        internal Task DifficultyUpdate => IsEffectivelyVisible
            ? ReaderDifficultyMotion.TransitionUpdate : Task.CompletedTask;

        private readonly ChartSourceColorizer _colorizer = new();
        private readonly ChartSourceCursor _cursor = new();
        private TextEditor? _editor;
        private MainViewModel? _owner;
        private MusicTrack? _followTrack;
        private bool _applyingText;
        private bool _isEditing;
        private bool _matchesSource;
        private bool _following = true;
        private bool _pickingAudio;

        /// <summary>Creates the playback reader. Editing initializes its own document on demand.</summary>
        public ChartSourcePane()
        {
            InitializeComponent();
            SourceReader.ManualBrowseStarted += (_, _) => SetFollowing(false);
            SourceReader.NoteInvoked += (note, additive) => _owner?.SelectChartSourceNote(note, additive);
            ActualThemeVariantChanged += (_, _) => ApplyPalette();
        }

        private TextEditor GetOrCreateEditor()
        {
            if (_editor is not null)
            {
                return _editor;
            }
            var template = (IDataTemplate)Resources["SourceEditorTemplate"]!;
            var editor = (TextEditor)template.Build(_owner)!;
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            editor.Options.HighlightCurrentLine = false;
            editor.TextArea.TextView.LineTransformers.Add(_colorizer);
            editor.TextArea.TextView.BackgroundRenderers.Add(_cursor);
            editor.TextChanged += OnEditorTextChanged;
            editor.TextArea.Caret.PositionChanged += (_, _) =>
            {
                if (!_applyingText && IsEffectivelyVisible && _owner is { IsChartSourceEditing: true } owner)
                {
                    owner.ChartSourceCaretOffset = editor.CaretOffset;
                }
            };
            editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
            _editor = editor;
            SourceEditorHost.Child = editor;
            ApplyPalette();
            return editor;
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ObserveOwner(DataContext as MainViewModel);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ObserveOwner(null);
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (this.IsAttachedToVisualTree())
            {
                ObserveOwner(DataContext as MainViewModel);
            }
        }

        private void ObserveOwner(MainViewModel? owner)
        {
            if (ReferenceEquals(_owner, owner))
            {
                return;
            }
            if (_owner is not null)
            {
                _owner.PropertyChanged -= OnOwnerChanged;
                _owner.ChartDifficultyChanging -= OnDifficultyChanging;
            }
            _owner = owner;
            if (_owner is not null)
            {
                _owner.PropertyChanged += OnOwnerChanged;
                _owner.ChartDifficultyChanging += OnDifficultyChanging;
            }
            _followTrack = owner?.SelectedTrack;
            SetFollowing(true);
            ReaderDifficultyMotion.Settle();
            SourceModeMotion.Settle();
            ApplyDocument(animateModeChange: false);
        }

        private void OnDifficultyChanging(bool forward)
        {
            if (!_isEditing)
            {
                ReaderDifficultyMotion.Start(forward);
            }
        }

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.SelectedTrack):
                    var selected = _owner?.SelectedTrack;
                    if (!MainViewModel.SamePreviewTrack(_followTrack, selected))
                    {
                        _followTrack = selected;
                        SetFollowing(true);
                    }
                    break;
                case nameof(MainViewModel.ChartSourceDocument):
                case nameof(MainViewModel.ChartSourceDraftText):
                case nameof(MainViewModel.IsChartSourceEditing):
                    ApplyDocument();
                    break;
                case nameof(MainViewModel.ChartSourceActiveLine):
                case nameof(MainViewModel.ChartSourceActiveNote):
                    ApplyCursor();
                    break;
                case nameof(MainViewModel.SelectedMajViewDifficulty):
                    SourceReader.SetDifficulty(_owner?.SelectedMajViewDifficulty ?? 0);
                    break;
                case nameof(MainViewModel.SelectedChartSourceNotes):
                    SourceReader.SetSelectedNotes(_owner?.SelectedChartSourceNotes);
                    break;
                case nameof(MainViewModel.IsChartSourceFocused):
                    UpdateFocusButton();
                    break;
                case nameof(MainViewModel.ChartSourceCaretOffset):
                    if (_isEditing && _editor is { } editor && _owner?.ChartSourceCaretOffset is { } offset)
                    {
                        editor.CaretOffset = Math.Clamp(offset, 0, editor.Document.TextLength);
                        editor.ScrollToLine(editor.TextArea.Caret.Line);
                    }
                    break;
            }
        }

        private void ApplyDocument(bool animateModeChange = true)
        {
            var document = _owner?.ChartSourceDocument;
            var editing = _owner?.IsChartSourceEditing == true;
            var startedEditing = editing && !_isEditing;
            if (_isEditing != editing)
            {
                if (animateModeChange)
                {
                    SourceModeMotion.Start(editing);
                }
                ReaderDifficultyMotion.Settle();
                _isEditing = editing;
                ReaderPage.IsVisible = !editing;
                EditorPage.IsVisible = editing;
            }
            if (!editing)
            {
                SourceReader.SetDocument(document);
                SourceReader.SetDifficulty(_owner?.SelectedMajViewDifficulty ?? 0);
                SourceReader.SetSelectedNotes(_owner?.SelectedChartSourceNotes);
                UpdateFocusButton();
                ApplyCursor();
                return;
            }
            var editor = GetOrCreateEditor();
            var text = _owner?.ChartSourceDraftText ?? string.Empty;
            _matchesSource = document is not null && string.Equals(document.Text, text, StringComparison.Ordinal);
            var syntaxChanged = _colorizer.Update(document, _matchesSource);
            if (!string.Equals(editor.Text, text, StringComparison.Ordinal))
            {
                _applyingText = true;
                try
                {
                    editor.Text = text;
                }
                finally
                {
                    _applyingText = false;
                }
            }
            if (syntaxChanged)
            {
                editor.TextArea.TextView.Redraw();
            }
            ApplyCursor();
            if (startedEditing)
            {
                if (_owner?.ChartSourceCaretOffset is { } offset)
                {
                    editor.CaretOffset = Math.Clamp(offset, 0, editor.Document.TextLength);
                }
                else if (_owner?.ChartSourceActiveLine is { } index && index < editor.Document.LineCount)
                {
                    var line = editor.Document.GetLineByNumber(index + 1);
                    var column = _owner.ChartSourceActiveNote?.Start ?? 0;
                    editor.CaretOffset = line.Offset + Math.Min(column, line.Length);
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isEditing && IsEffectivelyVisible)
                    {
                        editor.ScrollToLine(editor.TextArea.Caret.Line);
                        editor.TextArea.Focus();
                    }
                }, DispatcherPriority.Loaded);
            }
        }

        private void UpdateFocusButton()
        {
            var focused = _owner?.IsChartSourceFocused == true;
            AutomationProperties.SetName(FocusSelection, focused ? "退出谱面聚焦" : "聚焦所选音符");
            ToolTip.SetTip(FocusSelection, focused ? "退出谱面聚焦" : "聚焦所选音符，Shift 点击或长按可多选");
        }

        private void OnEditorTextChanged(object? sender, EventArgs e)
        {
            if (!_applyingText && _owner is { IsChartSourceEditing: true } owner && sender is TextEditor editor)
            {
                owner.ChartSourceDraftText = editor.Text;
            }
        }

        private async void OnLocateCaretClicked(object? sender, RoutedEventArgs e) => await LocateCaretAsync();

        private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
        {
            var shortcut = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.Enter && e.KeyModifiers == shortcut)
            {
                e.Handled = true;
                await LocateCaretAsync();
            }
        }

        private Task LocateCaretAsync()
        {
            if (_editor is null || _owner is not { IsChartSourceEditing: true } owner)
            {
                return Task.CompletedTask;
            }
            var location = _editor.Document.GetLocation(_editor.CaretOffset);
            return owner.LocateChartSourceCaretAsync(location.Line - 1, location.Column - 1);
        }

        private void ApplyCursor()
        {
            if (!_isEditing)
            {
                SourceReader.SetCursor(_owner?.ChartSourceActiveLine, _owner?.ChartSourceActiveNote);
                return;
            }
            var line = _matchesSource ? _owner?.ChartSourceActiveLine : null;
            var note = _matchesSource ? _owner?.ChartSourceActiveNote : null;
            if (_cursor.Update(line, note))
            {
                _editor?.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            }
        }

        private void ApplyPalette()
        {
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            _colorizer.SetTheme(dark);
            _cursor.SetTheme(dark);
            _editor?.TextArea.TextView.Redraw();
        }

        private void OnFollowClicked(object? sender, RoutedEventArgs e) => SetFollowing(!_following);

        private void SetFollowing(bool value)
        {
            _following = value;
            SourceReader.SetFollowing(value);
            FollowPlayback.Classes.Set("following", value);
            var label = value ? "暂停跟随" : "跟随播放";
            ToolTip.SetTip(FollowPlayback, label);
            AutomationProperties.SetName(FollowPlayback, label);
        }

        private async void OnCreateChartClicked(object? sender, RoutedEventArgs e)
        {
            if (_pickingAudio || _owner is not { } owner || TopLevel.GetTopLevel(this) is not { } topLevel)
            {
                return;
            }
            _pickingAudio = true;
            try
            {
                if (await owner.ResumeNewChartSourceAsync())
                {
                    return;
                }
                await PickChartAudioAsync(topLevel, path =>
                    ReferenceEquals(owner, _owner) && IsEffectivelyVisible ? owner.CreateBlankChartAsync(path) : Task.CompletedTask);
            }
            catch (Exception exception)
            {
                owner.ReportError(exception);
            }
            finally
            {
                _pickingAudio = false;
            }
        }

        internal static async Task PickChartAudioAsync(TopLevel topLevel, Func<string, Task> open)
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择谱面音频",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("音频")
                    {
                        Patterns = ["*.mp3", "*.ogg", "*.opus", "*.wav", "*.aac", "*.flac", "*.m4a"],
                        MimeTypes = ["audio/*"]
                    }
                ]
            });
            if (files.FirstOrDefault() is { } file)
            {
                using (file)
                {
                    await open(file.TryGetLocalPath() ?? file.Path.AbsoluteUri);
                }
            }
        }
    }
}
