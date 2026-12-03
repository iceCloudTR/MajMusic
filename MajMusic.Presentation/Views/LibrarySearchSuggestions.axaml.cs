#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;
using MajMusic.Presentation.ViewModels;
using TKCode.Arc.Mobile;

namespace MajMusic.Presentation.Views
{
    /// <summary>A non-modal search menu. The editor retains focus while rows are browsed with touch or the keyboard.</summary>
    public partial class LibrarySearchSuggestions : UserControl
    {
        /// <summary>The actual text editor, shared by desktop and Android search entry points.</summary>
        public static readonly StyledProperty<TextBox?> EditorProperty =
            AvaloniaProperty.Register<LibrarySearchSuggestions, TextBox?>(nameof(Editor));

        private TextBox? _editor;
        private TopLevel? _host;
        private CancellationTokenSource? _pending;
        private bool _applying;
        private GlassLighting? _menuLight;

        /// <summary>Creates the suggestion list without starting a catalog read.</summary>
        public LibrarySearchSuggestions() => InitializeComponent();

        /// <summary>Gets or sets the editor that owns this menu.</summary>
        public TextBox? Editor
        {
            get => GetValue(EditorProperty);
            set => SetValue(EditorProperty, value);
        }

        /// <inheritdoc />
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _host = TopLevel.GetTopLevel(this);
            _host?.AddHandler(PointerPressedEvent, OnHostPointerPressed, RoutingStrategies.Tunnel, true);
            ConnectEditor(Editor);
        }

        /// <inheritdoc />
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _host?.RemoveHandler(PointerPressedEvent, OnHostPointerPressed);
            _host = null;
            ConnectEditor(null);
            base.OnDetachedFromVisualTree(e);
        }

        /// <inheritdoc />
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == EditorProperty && _host is not null)
            {
                ConnectEditor(Editor);
            }
            else if (change.Property == DataContextProperty && _editor is not null)
            {
                Refresh();
            }
        }

        private void ConnectEditor(TextBox? editor)
        {
            Dismiss();
            if (_editor is { } old)
            {
                old.PropertyChanged -= OnEditorPropertyChanged;
                old.GotFocus -= OnEditorFocused;
                old.LostFocus -= OnEditorBlurred;
                old.RemoveHandler(KeyDownEvent, OnEditorKey);
                if (old is Searchbar mobile)
                {
                    mobile.Submitted -= OnMobileSubmit;
                }
            }
            _editor = editor;
            if (editor is not null)
            {
                editor.PropertyChanged += OnEditorPropertyChanged;
                editor.GotFocus += OnEditorFocused;
                editor.LostFocus += OnEditorBlurred;
                editor.AddHandler(KeyDownEvent, OnEditorKey, RoutingStrategies.Tunnel);
                if (editor is Searchbar mobile)
                {
                    mobile.Submitted += OnMobileSubmit;
                }
                if (editor.IsKeyboardFocusWithin)
                {
                    Refresh();
                }
            }
        }

        private void OnEditorFocused(object? sender, RoutedEventArgs e) => Refresh();
        private void OnEditorBlurred(object? sender, RoutedEventArgs e) => Dismiss();

        private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextBox.TextProperty && !_applying)
            {
                Refresh();
            }
        }

        private void OnHostPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is not Visual source || _editor is null)
            {
                return;
            }
            if (source == _editor || _editor.IsVisualAncestorOf(source))
            {
                if (!MenuPresence.IsPresent && _editor.IsKeyboardFocusWithin)
                {
                    Refresh();
                }
            }
            else if (source != this && !this.IsVisualAncestorOf(source))
            {
                Dismiss();
            }
        }

        private void Refresh()
        {
            _pending?.Cancel();
            if (_editor is not { IsKeyboardFocusWithin: true, IsEffectivelyVisible: true } || DataContext is not MainViewModel { IsSearchExpanded: true } owner)
            {
                Dismiss();
                return;
            }
            var input = LibrarySearchQuery.Parse(_editor.Text);
            ShowRows(input, [], preserveSelection: false);
            if (input.Value.Length != 0 || input.Field is not (null or LibrarySearchField.Id or LibrarySearchField.Hash))
            {
                var cancellation = new CancellationTokenSource();
                _pending = cancellation;
                _ = CompleteAsync(owner, input, cancellation);
            }
        }

        private async Task CompleteAsync(MainViewModel owner, LibrarySearchQuery input, CancellationTokenSource cancellation)
        {
            try
            {
                await Task.Delay(120, cancellation.Token);
                var matches = await owner.SuggestSearchAsync(input, cancellation.Token);
                if (!cancellation.IsCancellationRequested && ReferenceEquals(DataContext, owner) && owner.IsSearchExpanded && _editor?.IsKeyboardFocusWithin == true)
                {
                    ShowRows(input, matches, preserveSelection: true);
                }
            }
            catch (OperationCanceledException)
            {
                // Editing, dismissing or navigating away supersedes this read.
            }
            finally
            {
                if (ReferenceEquals(_pending, cancellation))
                {
                    _pending = null;
                }
                cancellation.Dispose();
            }
        }

        private void ShowRows(LibrarySearchQuery input, IReadOnlyList<LibrarySearchQuery> matches, bool preserveSelection)
        {
            var previous = preserveSelection ? SuggestionsList.SelectedItem as SearchSuggestionRow : null;
            var rows = SearchSuggestionRow.Build(input, matches);
            SuggestionsList.ItemsSource = rows;
            SuggestionsList.SelectedItem = previous is null ? null : rows.FirstOrDefault(row => row.Query.MatchesFilter(previous.Query));
            IsHitTestVisible = rows.Count != 0;
            SetMenuPresent(rows.Count != 0);
        }

        /// <summary>Dismisses the visible suggestions and cancels their lookup while retaining the search draft and caret.</summary>
        internal bool TryDismissSuggestions()
        {
            if (!MenuPresence.IsPresent)
            {
                return false;
            }
            Dismiss();
            return true;
        }

        private void Dismiss()
        {
            _pending?.Cancel();
            SetMenuPresent(false);
            IsHitTestVisible = false;
            SuggestionsList.SelectedIndex = -1;
        }

        private void SetMenuPresent(bool present)
        {
            if (MenuPresence.IsPresent == present)
            {
                return;
            }
            MenuPresence.IsPresent = present;
            if (present)
            {
                _menuLight = GlassLighting.Find(this);
                _menuLight?.OpenMenu(this, _editor);
            }
            else
            {
                _menuLight?.CloseMenu(this);
                _menuLight = null;
            }
        }

        private void OnEditorKey(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Down or Key.Up or Key.Enter or Key.Escape) ||
                DataContext is not MainViewModel { IsSearchExpanded: true } owner || _editor is null ||
                _editor.GetVisualDescendants().OfType<TextPresenter>().Any(p => !string.IsNullOrEmpty(p.PreeditText)))
            {
                return;
            }
            if (e.Key is Key.Down or Key.Up)
            {
                if (!MenuPresence.IsPresent)
                {
                    Refresh();
                }
                var count = SuggestionsList.ItemCount;
                if (!MenuPresence.IsPresent || count == 0)
                {
                    return;
                }
                var index = SuggestionsList.SelectedIndex;
                SuggestionsList.SelectedIndex = e.Key == Key.Down ? (index + 1) % count : (index <= 0 ? count - 1 : index - 1);
                SuggestionsList.ScrollIntoView(SuggestionsList.SelectedIndex);
            }
            else if (e.Key == Key.Enter)
            {
                Submit(MenuPresence.IsPresent ? SuggestionsList.SelectedItem as SearchSuggestionRow : null);
            }
            else if (string.IsNullOrWhiteSpace(_editor.Text) || !TryDismissSuggestions())
            {
                owner.CancelSearchCommand.Execute(null);
            }
            e.Handled = true;
        }

        private void OnMobileSubmit(object? sender, RoutedEventArgs e)
        {
            Submit(MenuPresence.IsPresent ? SuggestionsList.SelectedItem as SearchSuggestionRow : null);
            e.Handled = true;
        }

        private void OnSuggestionTapped(object? sender, TappedEventArgs e)
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SearchSuggestionRow row)
            {
                Submit(row);
                e.Handled = true;
            }
        }

        private void Submit(SearchSuggestionRow? row)
        {
            if (_editor is not { } editor || DataContext is not MainViewModel owner)
            {
                return;
            }
            Dismiss();
            if (row is not null)
            {
                _applying = true;
                try
                {
                    var expression = row.Query.ToString();
                    editor.SetCurrentValue(TextBox.TextProperty, expression);
                    owner.SearchText = expression;
                    editor.CaretIndex = expression.Length;
                }
                finally
                {
                    _applying = false;
                }
                if (row.Query.Value.Length == 0)
                {
                    editor.Focus();
                    Refresh();
                    return;
                }
            }
            else
            {
                owner.SearchText = editor.Text ?? string.Empty;
            }
            owner.SubmitHomeSearch();
            if (editor is Searchbar)
            {
                _host?.FocusManager?.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
            }
        }
    }
}
