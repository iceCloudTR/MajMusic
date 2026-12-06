#nullable enable

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Network;
using MajMusic.Core.Playback;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Exposes local music management and explicitly configured optional sources.</summary>
    public sealed partial class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
    {
        /// <summary>Coordinates storage and optional sources.</summary>
        private readonly IMusicWorkspace _workspace;
        /// <summary>Exchanges Maj-compatible files without allowing writes to music sources.</summary>
        private readonly IMajCollectionExchange? _collections;
        /// <summary>Identifies the fixed local favorites collection.</summary>
        private const string FavoritesId = "local:favorites";
        /// <summary>Stores the latest local favorites metadata.</summary>
        private MusicPlaylist? _favorites;
        /// <summary>Publishes the complete local and account playlist catalog in a single collection change.</summary>
        private readonly SnapshotCollection<MusicPlaylist> _playlists = new();
        /// <summary>Indexes portable favorite identities without doing database work in property getters.</summary>
        private readonly HashSet<string> _favoriteHashes = new(StringComparer.Ordinal);
        /// <summary>Coordinates the platform playback adapter.</summary>
        private readonly PlaybackService _playback;
        /// <summary>Marshals audio notifications to the host presentation thread.</summary>
        private readonly Action<Action> _dispatch;
        /// <summary>Protects operation registration against shutdown.</summary>
        private readonly object _operationGate = new();
        /// <summary>Tracks completions that shutdown must await before releasing resources.</summary>
        private readonly HashSet<Task> _operations = new();
        /// <summary>Protects cover cancellation ownership across selection changes and shutdown.</summary>
        private readonly object _coverGate = new();
        /// <summary>Shares one shutdown task across repeated close notifications.</summary>
        private Task? _disposal;
        /// <summary>Rejects newly requested operations after shutdown begins.</summary>
        private bool _isDisposing;
        /// <summary>Stores the last state observed from the actual audio owner.</summary>
        private PlaybackSnapshot _playbackSnapshot;
        /// <summary>Cancels operations when the owning view closes.</summary>
        private readonly CancellationTokenSource _lifetime = new();
        /// <summary>Cancels obsolete cover loads.</summary>
        private CancellationTokenSource? _coverCancellation;
        /// <summary>Identifies the cover request currently shared by selection notifications.</summary>
        private CoverIdentity? _pendingCoverIdentity;
        /// <summary>Completes after the shared cover request and its cleanup have finished.</summary>
        private TaskCompletionSource? _coverCompletion;
        /// <summary>Identifies the bitmap currently displayed without depending on audio metadata.</summary>
        private CoverIdentity? _loadedCoverIdentity;
        /// <summary>Stores preferences not currently edited by the view.</summary>
        private AppSettings _settings = new();
        /// <summary>Stores the selected music entry.</summary>
        private MusicTrack? _selectedTrack;
        /// <summary>Stores the playlist targeted by the add operation.</summary>
        private MusicPlaylist? _selectedPlaylist;
        /// <summary>Stores the explicitly opened playlist independently of the add target.</summary>
        private string? _activePlaylistId;
        /// <summary>Owns the decoded selected cover.</summary>
        private Bitmap? _cover;
        /// <summary>Stores the library search keyword.</summary>
        private string _searchText = string.Empty;
        /// <summary>Stores the proposed local playlist name.</summary>
        private string _newPlaylistName = string.Empty;
        /// <summary>Stores the edited optional source address.</summary>
        private string _endpointUrl = string.Empty;
        /// <summary>Stores the edited optional source name.</summary>
        private string _endpointName = string.Empty;
        /// <summary>Stores the visible operation status.</summary>
        private string _status = "正在打开本地音乐库…";
        /// <summary>Distinguishes consecutive notices, including repeated confirmations with identical text.</summary>
        private long _statusRevision;
        /// <summary>Tracks exclusive application operations.</summary>
        private bool _isBusy;
        /// <summary>Tracks explicit network permission.</summary>
        private bool _onlineEnabled;

        /// <summary>Creates a view model without performing network requests.</summary>
        /// <param name="workspace">The platform-independent application services.</param>
        /// <param name="playback">The playback service owned by this view lifetime.</param>
        /// <param name="dispatcher">An optional host dispatcher; tests may run notifications immediately.</param>
        /// <param name="collections">The optional platform-independent Maj collection exchange.</param>
        /// <param name="metadata">The optional local audio metadata provider owned by this view.</param>
        /// <param name="directories">The optional independent local-directory scanning service.</param>
        /// <param name="releases">The optional public application release source.</param>
        public MainViewModel(IMusicWorkspace workspace, PlaybackService playback, Action<Action>? dispatcher = null,
            IMajCollectionExchange? collections = null, ITrackMetadataProvider? metadata = null, ILocalDirectoryService? directories = null,
            IAppReleaseSource? releases = null)
        {
            ArgumentNullException.ThrowIfNull(workspace);
            ArgumentNullException.ThrowIfNull(playback);
            _workspace = workspace;
            _onlineEnabled = workspace.IsOnline;
            _collections = collections;
            _metadata = metadata;
            _onlineWorkspace = workspace as IOnlineMusicWorkspace;
            _accountPreferences = workspace as IAccountPreferencesWorkspace;
            _directories = directories;
            _playback = playback;
            _dispatch = dispatcher ?? DispatchToUi;
            _playbackSnapshot = playback.Snapshot;
            TimelineCursor = new PlaybackTimelineCursor(value => PositionSeconds = value);
            RefreshTimelineCursor();
            SearchCommand = CreateCommand(ExecuteSearchAsync);
            CreatePlaylistCommand = CreateDiagnosticCommand(DiagnosticArea.Playlist, DiagnosticAction.CreatePlaylist, CreatePlaylistAsync);
            AddToPlaylistCommand = CreateDiagnosticCommand(DiagnosticArea.Playlist, DiagnosticAction.AddToPlaylist, AddToPlaylistAsync,
                () => SelectedTrack is not null && SelectedPlaylist is { } selected && ResolveLocalPlaylist(selected) is not null);
            OpenPlaylistCommand = CreateDiagnosticCommand(DiagnosticArea.Playlist, DiagnosticAction.OpenPlaylist, OpenPlaylistAsync,
                () => SelectedPlaylist is not null);
            ShowAllCommand = CreateCommand(ShowAllAsync);
            SaveSettingsCommand = CreateDiagnosticCommand(DiagnosticArea.Settings, DiagnosticAction.SaveSettings, SaveSettingsAsync);
            CheckAppUpdateCommand = new AsyncCommand(() => RunTrackedAsync(() =>
                    TraceOperationAsync(DiagnosticArea.Application, DiagnosticAction.CheckUpdate, () => CheckAppUpdateAsync(releases!))),
                _ => AppUpdateStatus = "无法检查更新，请稍后重试", () => releases is not null && !_isDisposing);
            SynchronizeCommand = CreateCommand(SynchronizeAsync, () => OnlineEnabled);
            DownloadCommand = CreateDiagnosticCommand(DiagnosticArea.Download, DiagnosticAction.DownloadAudio, DownloadAsync,
                () => ShowSelectedDownload);
            ClearCacheCommand = CreateDiagnosticCommand(DiagnosticArea.Settings, DiagnosticAction.ClearCache, ClearCacheAsync);
            PlayCommand = CreateTransportCommand(PlayAsync, () => CanPlay && (SelectedTrack is not null || CanResume));
            PauseCommand = CreateTransportCommand(() => _playback.PauseAsync(_lifetime.Token), () => CanPlay && _playbackSnapshot.State is PlaybackState.Playing or PlaybackState.Loading);
            NextCommand = CreateTransportCommand(() => SkipFromTransportAsync(false), () => HasSkipContext);
            PreviousCommand = CreateTransportCommand(() => SkipFromTransportAsync(true), () => _chartReady || PendingMusic is not null && CanPlay || HasSkipContext);
            ToggleFavoriteCommand = CreateDiagnosticCommand(DiagnosticArea.Playlist, DiagnosticAction.ToggleFavorite, ToggleFavoriteAsync,
                () => HasFavorites && SelectedTrack is not null);
            OpenFavoritesCommand = CreateDiagnosticCommand(DiagnosticArea.Playlist, DiagnosticAction.OpenPlaylist, OpenFavoritesAsync, () => HasFavorites);
            RescanCommand = CreateDiagnosticCommand(DiagnosticArea.Library, DiagnosticAction.ScanDirectory, RescanAsync,
                () => _settings.LocalDirectorySources.Count > 0);
            InitializeSourceCommands();
            InitializeMetadataCommands();
            InitializeAccountCommands();
            InitializeEndpointCardCommands();
            InitializeDirectoryCommands();
            InitializeSettingsCommands();
            InitializeDiagnostics();
            InitializeAudioDownloadProgress();
            InitializeHomeCommands();
            InitializePanelPagingCommands();
            InitializePlaybackModeCommands();
            InitializePlaylistManagementCommands();
            InitializeLocalMediaCleanupCommands();
            InitializeSongSocialCommands();
            InitializeChartSource();
            _playback.StateChanged += OnPlaybackStateChanged;
        }

        /// <summary>Occurs when a bound property changes.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Gets the visible search results.</summary>
        public ObservableCollection<MusicTrack> Tracks => ActiveBrowsePage.Tracks;
        /// <summary>Gets the local playlists.</summary>
        public ObservableCollection<MusicPlaylist> Playlists => _playlists;
        /// <summary>Gets the search command.</summary>
        public AsyncCommand SearchCommand { get; }
        /// <summary>Gets the playlist creation command.</summary>
        public AsyncCommand CreatePlaylistCommand { get; }
        /// <summary>Gets the selected track's playlist insertion command.</summary>
        public AsyncCommand AddToPlaylistCommand { get; }
        /// <summary>Gets the command explicitly opening the chosen playlist.</summary>
        public AsyncCommand OpenPlaylistCommand { get; }
        /// <summary>Gets the command returning to the entire music library.</summary>
        public AsyncCommand ShowAllCommand { get; }
        /// <summary>Gets the non-secret settings save command.</summary>
        public AsyncCommand SaveSettingsCommand { get; }
        /// <summary>Gets the explicit source synchronization command.</summary>
        public AsyncCommand SynchronizeCommand { get; }
        /// <summary>Gets the selected music's permanent download command.</summary>
        public AsyncCommand DownloadCommand { get; }
        /// <summary>Gets the evictable cache cleanup command.</summary>
        public AsyncCommand ClearCacheCommand { get; }
        /// <summary>Gets the playback command.</summary>
        public AsyncCommand PlayCommand { get; }
        /// <summary>Gets the pause command.</summary>
        public AsyncCommand PauseCommand { get; }
        /// <summary>Gets the next-track command.</summary>
        public AsyncCommand NextCommand { get; }
        /// <summary>Gets the previous-track command.</summary>
        public AsyncCommand PreviousCommand { get; }
        /// <summary>Gets the action that adds or removes the selected music from favorites.</summary>
        public AsyncCommand ToggleFavoriteCommand { get; }
        /// <summary>Gets the action opening the local favorites list.</summary>
        public AsyncCommand OpenFavoritesCommand { get; }
        /// <summary>Gets the action rescanning the saved read-only roots.</summary>
        public AsyncCommand RescanCommand { get; }
        /// <summary>Gets whether the host provides compatible file exchange.</summary>
        public bool CanExchangeCollections => _collections is not null;
        /// <summary>Gets the selected playlist's compatible export filename.</summary>
        public string ExportFileName => SelectedPlaylist?.IsFavorite == true ? "MyFavorites.json" : "MajMusic-playlist.json";
        /// <summary>Gets saved read-only root locations for settings.</summary>
        public string LocalDirectoriesText => _settings.LocalDirectorySources.Count == 0
            ? "尚未添加目录" : string.Join(Environment.NewLine, _settings.LocalDirectorySources.Select(item => item.Path));
        /// <summary>Gets the selected music's favorite action text.</summary>
        public string FavoriteButtonText => IsSelectedFavorite ? "♥ 已喜欢" : "♡ 我喜欢";
        /// <summary>Gets whether the selected entry or its portable Maj identity is favorited.</summary>
        public bool IsSelectedFavorite => SelectedTrack is { } track && IsTrackFavorite(track);
        /// <summary>Gets whether an explicitly created or imported editable favorites collection is available.</summary>
        public bool HasFavorites => _favorites is not null;
        /// <summary>Gets readable properties of the actual loaded audio stream.</summary>
        public string AudioDetails => FormatAudioDetails(_playbackSnapshot.AudioInfo);
        /// <summary>Gets whether actual loaded audio properties are available.</summary>
        public bool HasAudioDetails => _playbackSnapshot.AudioInfo is not null;
        /// <summary>Gets whether the playback owner has an actionable availability message.</summary>
        public bool HasPlaybackHint => !string.IsNullOrEmpty(PlaybackHint);
        /// <summary>Gets whether the latest operation has a visible result.</summary>
        public bool HasStatus => !string.IsNullOrEmpty(Status);
        /// <summary>Gets whether the platform has a working audio adapter.</summary>
        public bool CanPlay => _playback.IsAvailable;
        /// <summary>Gets the application data directory.</summary>
        public string DataDirectory => _workspace.DataDirectory;
        /// <summary>Gets the current number of displayed entries.</summary>
        public string LibrarySummary => Tracks.Count > LibraryPageSize
            ? $"{Tracks.Count} 首 · 第 {_libraryPageIndex + 1}/{Math.Max(1, (Tracks.Count + LibraryPageSize - 1) / LibraryPageSize)} 页"
            : $"{Tracks.Count} 首音乐";
        /// <summary>Gets the selected track title or the empty-selection text.</summary>
        public string SelectedTitle => SelectedTrack?.Title ?? "选择一首音乐";
        /// <summary>Gets the selected artist or the empty-library hint.</summary>
        public string SelectedArtist => SelectedTrack?.Artist ?? string.Empty;
        /// <summary>Gets the loaded music title independently of the browsing selection.</summary>
        public string PlaybackTitle => _playbackSnapshot.Track?.Title ?? "尚未播放";
        /// <summary>Gets the actual playback owner independently of the song currently selected for inspection.</summary>
        public MusicTrack? PlaybackTrack => _playbackSnapshot.Track;
        /// <summary>Gets the loaded music artist independently of the browsing selection.</summary>
        public string PlaybackArtist => _playbackSnapshot.Track?.Artist ?? string.Empty;
        /// <summary>Gets the action label for starting or resuming audio.</summary>
        public string PlayButtonText => CanResume ? "继续" : "播放";
        /// <summary>Gets a truthful playback availability hint.</summary>
        public string PlaybackHint => _playbackSnapshot.Error ?? (CanPlay ? string.Empty : "音频播放组件不可用");
        /// <summary>Gets whether local operations are available.</summary>
        public bool IsIdle => !_isBusy && !Volatile.Read(ref _isDisposing);
        /// <summary>Gets whether an exclusive workspace operation is active.</summary>
        public bool IsBusy => _isBusy;
        /// <summary>Gets whether a prepared paused resource can resume without reopening.</summary>
        private bool CanResume => _playback.Snapshot is { State: PlaybackState.Paused, Track: not null };

        /// <summary>Gets or sets the library keyword or field expression.</summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                var wasSearching = IsSearching;
                if (SetField(ref _searchText, value))
                {
                    OnHomeSearchChanged(wasSearching);
                }
            }
        }
        /// <summary>Gets or sets the proposed local playlist name.</summary>
        public string NewPlaylistName
        {
            get => _newPlaylistName;
            set => SetField(ref _newPlaylistName, value);
        }
        /// <summary>Gets or sets the optional source address.</summary>
        public string EndpointUrl
        {
            get => _endpointUrl;
            set
            {
                if (SetField(ref _endpointUrl, value))
                {
                    LoginCommand?.NotifyCanExecuteChanged();
                    SynchronizeCommand?.NotifyCanExecuteChanged();
                }
            }
        }
        /// <summary>Gets or sets the optional source name.</summary>
        public string EndpointName
        {
            get => _endpointName;
            set => SetField(ref _endpointName, value);
        }
        /// <summary>Gets the current operation status.</summary>
        public string Status
        {
            get => _status;
            private set
            {
                Interlocked.Increment(ref _statusRevision);
                if (SetField(ref _status, value))
                {
                    OnPropertyChanged(nameof(HasStatus));
                }
            }
        }
        /// <summary>Shows a successful synchronization briefly in the application header.</summary>
        /// <param name="message">The confirmation to display.</param>
        private void ShowSyncConfirmation(string message)
        {
            Status = message;
            var revision = Volatile.Read(ref _statusRevision);
            _ = RunTrackedAsync(async () =>
            {
                var token = _lifetime.Token;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }

                _dispatch(() =>
                {
                    if (!token.IsCancellationRequested && revision == Volatile.Read(ref _statusRevision) && Status == message)
                    {
                        Status = string.Empty;
                    }
                });
            });
        }
        /// <summary>Gets the selected cover bitmap.</summary>
        public Bitmap? Cover
        {
            get => _cover;
            private set => SetField(ref _cover, value);
        }

        /// <summary>Gets or sets explicit network permission; disabling it cancels source requests immediately.</summary>
        public bool OnlineEnabled
        {
            get => _onlineEnabled;
            set
            {
                if (Volatile.Read(ref _isDisposing) || _onlineEnabled == value)
                {
                    return;
                }

                ApplyOnlinePermission(value);
                RecordOnlinePreferenceEdit();
                if (value)
                {
                    BeginAutomaticLogin();
                    if (_accountPreferences is null)
                    {
                        RequestCloudCollectionSync();
                    }
                }
                else
                {
                    CancelAutomaticLogin();
                }
            }
        }

        /// <summary>Gets or sets the selected music metadata.</summary>
        public MusicTrack? SelectedTrack
        {
            get => _selectedTrack;
            set
            {
                var previous = _selectedTrack;
                if (SetField(ref _selectedTrack, value))
                {
                    if (!SamePreviewTrack(previous, value))
                    {
                        ResetMajViewTrack(previous);
                    }
                    OnPropertyChanged(nameof(SelectedTitle));
                    OnPropertyChanged(nameof(SelectedArtist));
                    OnPropertyChanged(nameof(SelectedVisibleTrack));
                    OnPropertyChanged(nameof(SelectedBrowseTrack));
                    OnPropertyChanged(nameof(SelectedBrowseCard));
                    OnPropertyChanged(nameof(CanStartChartSource));
                    RefreshCardSelection(previous);
                    OnPropertyChanged(nameof(PlayButtonText));
                    OnPropertyChanged(nameof(FavoriteButtonText));
                    OnPropertyChanged(nameof(IsSelectedFavorite));
                    RefreshCommands();
                }
            }
        }

        /// <summary>Gets or sets the add target without implicitly filtering the library.</summary>
        public MusicPlaylist? SelectedPlaylist
        {
            get => _selectedPlaylist;
            set
            {
                if (!ReferenceEquals(_selectedPlaylist, value))
                {
                    _selectedPlaylist = value;
                    OnPropertyChanged();
                    RefreshCommands();
                    OnPropertyChanged(nameof(ExportFileName));
                    QueueWarmBrowsePreviews();
                }
            }
        }

        /// <summary>Reads local state without synchronizing optional sources.</summary>
        /// <returns>A task representing initialization.</returns>
        public Task InitializeAsync()
        {
            return RunBusyAsync(() => TraceOperationAsync(DiagnosticArea.Application, DiagnosticAction.Initialize, InitializeCoreAsync));
        }

        private async Task InitializeCoreAsync()
        {
            CancelAutomaticLogin();
            _accountSettingsLoaded = false;
            await PrepareOnlinePreferencesAsync();
            await PrepareAppearanceSettingsAsync();
            await PrepareCardLayoutSettingsAsync();
            await PrepareSearchPreferencesAsync();
            _settings = SearchPreferences.Normalize(LocalDirectorySettings.Normalize(await _workspace.LoadSettingsAsync(_lifetime.Token)));
            _lifetime.Token.ThrowIfCancellationRequested();
            RestoreOnlinePreference(_settings.OnlineEnabled);
            CompleteOnlinePreferencesInitialization();
            await PrepareMediaStorageSettingsAsync();
            InitializeMediaStorageSettings();
            _lifetime.Token.ThrowIfCancellationRequested();
            ChartOptions = (_settings.ChartPractice ?? new()).Normalize();
            if (UsesNativeChartPreview)
            {
                _ = GetChartSkinAsync(ChartOptions.Skin);
                Dispatcher.UIThread.Post(global::MajMusicView.MajMusicPlayfield.PrepareCounterGeometry, DispatcherPriority.Background);
            }
            RestoreAppearanceSettings(_settings);
            RestoreCardLayoutSettings(_settings.CardLayout);
            RestoreSearchPreferences(_settings.SearchSourcePriority);
            var endpoint = _settings.Endpoints.FirstOrDefault(item => item.Id == _settings.ActiveEndpointId)
                ?? _settings.Endpoints.FirstOrDefault();
            ReloadEndpointProfiles(endpoint?.Id);
            ReloadDirectorySources();
            OnPropertyChanged(nameof(LocalDirectoriesText));
            await ReloadPlaylistsAsync();
            InitializeHomeState();
            await ReloadLibraryAsync();
            await InitializeAudioSettingsAsync();
            Status = string.Empty;
            _accountSettingsLoaded = true;
            QueueAudioMetadataUpgrade();
            if (OnlineEnabled)
            {
                BeginAutomaticLogin();
            }
        }

        /// <summary>Recursively indexes a selected read-only music root without copying its files.</summary>
        /// <param name="directory">The selected root, including any nested song directories.</param>
        /// <returns>A task representing indexing and optional compatible-list reads.</returns>
        public Task ImportDirectoryAsync(string directory)
        {
            return RunBusyAsync(() => TraceOperationAsync(DiagnosticArea.Library, DiagnosticAction.ImportDirectory,
                () => ImportMusicDirectoryCoreAsync(directory)));
        }

        /// <summary>Reads one Maj-compatible collection chosen through the platform file picker.</summary>
        /// <param name="filePath">The source JSON file, which remains unchanged.</param>
        /// <returns>A task representing local collection import.</returns>
        public Task ImportCollectionAsync(string filePath)
        {
            return RunBusyAsync(async () =>
            {
                var exchange = _collections ?? throw new NotSupportedException("当前宿主没有配置列表文件交换。");
                var playlist = await exchange.ImportFileAsync(filePath, _lifetime.Token);
                await ReloadPlaylistsAsync();
                SelectedPlaylist = Playlists.FirstOrDefault(item => item.Id == playlist.Id);
                var missing = playlist.MajCollection?.Entries.Count(item => item.TrackId is null) ?? 0;
                Status = $"已导入 {playlist.Name} · {playlist.TrackIds.Count} 首" + (missing > 0 ? $" · {missing} 首待匹配" : string.Empty);
            });
        }

        /// <summary>Writes a selected list to a new compatible file outside read-only sources.</summary>
        /// <param name="filePath">The explicitly selected new export destination.</param>
        /// <returns>A task representing the export.</returns>
        public Task ExportCollectionAsync(string filePath)
        {
            return RunBusyAsync(async () =>
            {
                var exchange = _collections ?? throw new NotSupportedException("当前宿主没有配置列表文件交换。");
                var playlist = SelectedPlaylist ?? throw new InvalidOperationException("请先选择要导出的播放列表或我喜欢。");
                await exchange.ExportAsync(filePath, playlist, _lifetime.Token);
                Status = "列表已导出";
            });
        }

        /// <summary>Starts or resumes the selected music through the observed view lifetime.</summary>
        /// <returns>A task representing the playback command.</returns>
        public Task PlaySelectedAsync()
        {
            CancelSeek();
            return RunTransportAsync(StartSelectedTrackAsync);
        }

        /// <summary>Loads only the selected cover and cancels stale selection requests.</summary>
        /// <returns>A task representing the selected cover load.</returns>
        public Task LoadCoverAsync()
        {
            return RunTrackedAsync(LoadCoverCoreAsync);
        }

        /// <summary>Loads a cover while its registered operation keeps the lifetime resources alive.</summary>
        /// <returns>A task representing the observed cover load.</returns>
        private async Task LoadCoverCoreAsync()
        {
            var selected = SelectedTrack;
            var identity = GetCoverIdentity(selected);
            CancellationTokenSource? obsolete = null;
            CancellationTokenSource? cancellation = null;
            TaskCompletionSource? completion = null;
            Task? shared = null;
            Bitmap? previous = null;
            lock (_coverGate)
            {
                if (identity is null)
                {
                    obsolete = _coverCancellation;
                    _coverCancellation = null;
                    _pendingCoverIdentity = null;
                    _coverCompletion = null;
                    _loadedCoverIdentity = null;
                    previous = Cover;
                    Cover = null;
                }
                else if (identity == _loadedCoverIdentity && Cover is not null)
                {
                    if (_pendingCoverIdentity != identity)
                    {
                        obsolete = _coverCancellation;
                        _coverCancellation = null;
                        _pendingCoverIdentity = null;
                        _coverCompletion = null;
                    }
                }
                else if (identity == _pendingCoverIdentity && _coverCompletion is not null)
                {
                    shared = _coverCompletion.Task;
                }
                else
                {
                    obsolete = _coverCancellation;
                    cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _coverCancellation = cancellation;
                    _pendingCoverIdentity = identity;
                    _coverCompletion = completion;
                    if (!IsSameCoverTrack(_loadedCoverIdentity, identity))
                    {
                        _loadedCoverIdentity = null;
                        previous = Cover;
                        Cover = null;
                    }
                }
            }

            CancelCoverRequest(obsolete);
            previous?.Dispose();
            previous = null;
            if (shared is not null)
            {
                await shared;
                return;
            }

            if (selected is null || identity is null || cancellation is null || completion is null)
            {
                return;
            }

            Bitmap? candidate = null;
            try
            {
                var token = cancellation.Token;
                token.ThrowIfCancellationRequested();
                var path = await _workspace.ResolveCoverAsync(selected, token);
                token.ThrowIfCancellationRequested();
                if (path is not null)
                {
                    candidate = await Task.Run(() => CoverThumbnailDecoder.DecodeSelected(path), token);
                }

                lock (_coverGate)
                {
                    if (!Volatile.Read(ref _isDisposing) && ReferenceEquals(_coverCompletion, completion)
                        && identity == GetCoverIdentity(SelectedTrack) && !token.IsCancellationRequested)
                    {
                        previous = Cover;
                        _loadedCoverIdentity = candidate is null ? null : identity;
                        Cover = candidate;
                        candidate = null;
                    }
                }

                previous?.Dispose();
            }
            catch (OperationCanceledException)
            {
                // A newer selection or the view lifetime superseded this cover.
            }
            catch (Exception exception)
            {
                if (!cancellation.IsCancellationRequested && identity == GetCoverIdentity(SelectedTrack))
                {
                    ReportError(exception);
                }
            }
            finally
            {
                lock (_coverGate)
                {
                    if (ReferenceEquals(_coverCompletion, completion))
                    {
                        _coverCancellation = null;
                        _pendingCoverIdentity = null;
                        _coverCompletion = null;
                    }
                }

                candidate?.Dispose();
                cancellation.Dispose();
                completion.TrySetResult();
            }
        }

        /// <summary>Captures only the selected song and cover descriptor, independently of audio properties.</summary>
        /// <param name="track">The selected music entry, or null for an empty inspector.</param>
        /// <returns>The immutable cover identity, or null when no song is selected.</returns>
        private static CoverIdentity? GetCoverIdentity(MusicTrack? track)
        {
            return track is null ? null : new CoverIdentity(track.Id, track.SourceId, track.EndpointId, track.Cover);
        }

        /// <summary>Checks whether a version update still belongs to the song already being inspected.</summary>
        /// <param name="displayed">The currently displayed bitmap's identity.</param>
        /// <param name="requested">The requested cover identity.</param>
        /// <returns>Whether the old bitmap can remain visible until its replacement is ready.</returns>
        private static bool IsSameCoverTrack(CoverIdentity? displayed, CoverIdentity requested)
        {
            return displayed is not null && displayed.TrackId == requested.TrackId
                && displayed.SourceId == requested.SourceId && displayed.EndpointId == requested.EndpointId;
        }

        /// <summary>Cancels obsolete cover work after releasing its state lock.</summary>
        /// <param name="cancellation">The retired request lifetime, or null.</param>
        private static void CancelCoverRequest(CancellationTokenSource? cancellation)
        {
            try
            {
                cancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // A request that completed concurrently has already released its cancellation source.
            }
        }

        /// <summary>Detaches and cancels the current shared cover request during shutdown.</summary>
        private void CancelCoverLoad()
        {
            CancellationTokenSource? cancellation;
            lock (_coverGate)
            {
                cancellation = _coverCancellation;
                _coverCancellation = null;
                _pendingCoverIdentity = null;
                _coverCompletion = null;
            }

            CancelCoverRequest(cancellation);
        }

        /// <summary>Identifies one song's cover without including frequently refreshed audio metadata.</summary>
        /// <param name="TrackId">The stable song identity.</param>
        /// <param name="SourceId">The server or local source identity.</param>
        /// <param name="EndpointId">The owning account slot for remote entries.</param>
        /// <param name="Resource">The cover descriptor and its source version.</param>
        private sealed record CoverIdentity(string TrackId, string SourceId, string? EndpointId, MediaResource? Resource);

        /// <summary>Reports an observed user action failure.</summary>
        /// <param name="exception">The observed failure.</param>
        public void ReportError(Exception exception)
        {
            if (!Volatile.Read(ref _isDisposing))
            {
                Diagnostics?.RecordFailure(exception);
                Status = exception switch
                {
                    LoginRejectedException login => login.UserMessage,
                    BrowserVerificationRequiredException => "接入点需要浏览器验证",
                    SourceRequestTimeoutException => "接入点响应超时，请重试",
                    TimeoutException => "下载超时",
                    HttpRequestException request => request.StatusCode switch
                    {
                        System.Net.HttpStatusCode.Unauthorized => "请重新登录",
                        System.Net.HttpStatusCode.Forbidden => "接入点拒绝访问",
                        System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.NotImplemented => "此接入点未提供这项功能",
                        _ => $"连接未完成：{request.Message}"
                    },
                    _ => $"操作未完成：{exception.Message}"
                };
            }
        }

        /// <summary>Cancels view operations and releases playback and image resources.</summary>
        /// <returns>A task representing completed playback disposal.</returns>
        public ValueTask DisposeAsync()
        {
            lock (_operationGate)
            {
                if (_disposal is null)
                {
                    _isDisposing = true;
                    _playback.StateChanged -= OnPlaybackStateChanged;
                    _disposal = DisposeCoreAsync(_operations.ToArray());
                    OnPropertyChanged(nameof(IsIdle));
                    RefreshCommands();
                }

                return new ValueTask(_disposal);
            }
        }

        /// <summary>Waits for canceled work before releasing resources used by that work.</summary>
        /// <param name="operations">The operations registered before close began.</param>
        /// <returns>A task representing completed resource disposal.</returns>
        private async Task DisposeCoreAsync(Task[] operations)
        {
            _lifetime.Cancel();
            ResetChartLoadDelay();
            var videoRelease = ReleaseDrawerVideoAsync();
            await ReleasePreparedNativePreviewAsync();
            await ReleaseMajViewSessionAsync();
            CancelSongSocialRequests();
            DisposeAudioDownloadProgress();
            foreach (var card in EndpointCards)
            {
                card.Dispose();
            }
            CancelAutomaticLogin();
            CancelMetadataRefresh();
            CancelSeek();
            CancelCoverLoad();
            await DisposeCardsAsync();

            await Task.WhenAll(operations);
            await videoRelease;
            await ReleaseChartSkinsAsync();
            var previous = Cover;
            Cover = null;
            previous?.Dispose();
            try
            {
                await _playback.DisposeAsync();
                if (_metadata is IAsyncDisposable asyncMetadata)
                {
                    await asyncMetadata.DisposeAsync();
                }
                else if (_metadata is IDisposable metadata)
                {
                    metadata.Dispose();
                }
            }
            finally
            {
                _chartSettingsGate.Dispose();
                _lifetime.Dispose();
            }
        }

        /// <summary>Registers asynchronous work before shutdown can snapshot outstanding operations.</summary>
        /// <param name="action">The action to observe.</param>
        /// <returns>A task representing the action, or no work after shutdown begins.</returns>
        private async Task RunTrackedAsync(Func<Task> action)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_operationGate)
            {
                if (_isDisposing)
                {
                    return;
                }

                _operations.Add(completion.Task);
            }

            try
            {
                await action();
            }
            finally
            {
                lock (_operationGate)
                {
                    _operations.Remove(completion.Task);
                }

                completion.TrySetResult();
            }
        }

        /// <summary>Builds a command bound to the view lifetime and busy state.</summary>
        /// <param name="action">The operation to perform.</param>
        /// <param name="canExecute">An optional additional availability check.</param>
        /// <returns>The observed asynchronous command.</returns>
        private AsyncCommand CreateCommand(Func<Task> action, Func<bool>? canExecute = null)
        {
            return new AsyncCommand(() => RunBusyAsync(action), ReportError, () => IsIdle && (canExecute?.Invoke() ?? true));
        }

        /// <summary>Serializes view operations and observes failures.</summary>
        /// <param name="action">The operation to perform.</param>
        /// <returns>A task representing the observed operation.</returns>
        private Task RunBusyAsync(Func<Task> action)
        {
            return RunTrackedAsync(() => RunBusyCoreAsync(action));
        }

        /// <summary>Executes a registered workspace operation and observes its cancellation or failure.</summary>
        /// <param name="action">The exclusive operation to perform.</param>
        /// <returns>A task representing the observed operation.</returns>
        private async Task RunBusyCoreAsync(Func<Task> action)
        {
            if (_isBusy || _lifetime.IsCancellationRequested || Volatile.Read(ref _isDisposing))
            {
                return;
            }

            _isBusy = true;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanSeek));
            RefreshCommands();
            try
            {
                await action();
            }
            catch (OperationCanceledException)
            {
                if (!Volatile.Read(ref _isDisposing))
                {
                    Status = "操作已取消。";
                }
            }
            catch (Exception exception)
            {
                await ReconcileExpiredSessionsAsync();
                ReportError(exception);
            }
            finally
            {
                _isBusy = false;
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanSeek));
                RefreshCommands();
            }
        }

        /// <summary>Refreshes local search results and applies the optional playlist filter.</summary>
        /// <returns>A task representing the local read.</returns>
        private Task ReloadLibraryAsync()
        {
            return ReloadLibraryCoreAsync(_lifetime.Token);
        }

        /// <summary>Reads one versioned home snapshot while preserving the inspected song.</summary>
        /// <param name="cancellationToken">Cancels an obsolete merged search.</param>
        /// <param name="preservePage">Whether a feed append should retain the current page.</param>
        /// <param name="manageLoading">Whether this operation owns its loading presentation.</param>
        /// <param name="automaticRecommendations">Whether this publication can wait for the mobile Home surface.</param>
        /// <returns>A task representing the current visible content snapshot.</returns>
        private async Task ReloadLibraryCoreAsync(CancellationToken cancellationToken, bool preservePage = false, bool manageLoading = true,
            bool automaticRecommendations = false)
        {
            var loadingOwner = manageLoading && !preservePage ? BeginBrowseLoad(false) : 0;
            try
            {
                await TraceOperationAsync(DiagnosticArea.Library, IsSearching ? DiagnosticAction.Search : DiagnosticAction.LoadLibrary,
                    () => ReadLibrarySnapshotAsync(cancellationToken, preservePage, automaticRecommendations));
            }
            finally
            {
                if (loadingOwner != 0)
                {
                    FinishBrowseLoad(loadingOwner);
                }
            }
        }

        /// <summary>Prepares pure catalog data on a worker and publishes only the latest query's lightweight rows.</summary>
        /// <param name="cancellationToken">Cancels an obsolete catalog read.</param>
        /// <param name="preservePage">Whether a recommendation continuation retains its scroll position.</param>
        /// <param name="automaticRecommendations">Whether this publication can wait for the mobile Home surface.</param>
        /// <returns>A task representing publication of the current snapshot.</returns>
        private async Task ReadLibrarySnapshotAsync(CancellationToken cancellationToken, bool preservePage, bool automaticRecommendations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var readVersion = Interlocked.Increment(ref _browseReadVersion);
            var version = _homeVersion;
            var searching = IsSearching;
            if (searching)
            {
                _startedSearchVersion = version;
            }
            var mode = _homeMode;
            var target = searching ? null : PreviewFor(mode);
            var playlistIds = Playlists.FirstOrDefault(item => item.Id == _activePlaylistId)?.TrackIds.ToArray();
            var sourceNames = _settings.Endpoints.ToDictionary(item => item.Id, item => item.Name, StringComparer.Ordinal);
            IReadOnlyList<MusicTrack> found = (searching, mode) switch
            {
                (false, HomeBrowseMode.Recommendations) => CurrentRecommendationPageTracks(),
                (false, HomeBrowseMode.Playlists) when playlistIds is null or { Length: 0 } => [],
                _ => await _workspace.SearchAsync(searching ? SearchText : null, cancellationToken)
            };
            var entries = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerable<MusicTrack> visible = found;
                if (!searching && mode == HomeBrowseMode.Playlists)
                {
                    var byId = found.ToDictionary(item => item.Id, StringComparer.Ordinal);
                    visible = playlistIds is null ? [] : playlistIds.Where(byId.ContainsKey).Select(id => byId[id]);
                }

                return BuildBrowseSnapshot(visible, sourceNames, cancellationToken);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (version != _homeVersion || readVersion != Volatile.Read(ref _browseReadVersion))
            {
                return;
            }

            CoverThumbnailCache.PreloadBatch? covers = null;
            try
            {
                if (_hasBrowseViewport && !preservePage)
                {
                    _cardCovers ??= new CoverThumbnailCache(_workspace, _lifetime.Token);
                    covers = await _cardCovers.PreloadAsync(entries.Tracks, CoverPreparationDeadline, cancellationToken, PreviewTrackLimit);
                }

                await WaitForCurrentBrowseSurfaceAsync(cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                if (version != _homeVersion || readVersion != Volatile.Read(ref _browseReadVersion))
                {
                    return;
                }
                if (automaticRecommendations && mode == HomeBrowseMode.Recommendations && DeferRecommendationPublication())
                {
                    return;
                }

                _presentedBrowseVersion = _homeVersion;
                if (searching && mode == HomeBrowseMode.Library)
                {
                    SaveUnfilteredLibraryPage();
                }
                CommitBrowsePage(ActiveBrowsePage, entries, preservePage, covers, target, artworkPrepared: false);
                PublishActiveBrowsePage(preservePage);
                QueueWarmBrowsePreviews();
            }
            finally
            {
                covers?.Dispose();
            }
        }

        private static BrowseSnapshot BuildBrowseSnapshot(IEnumerable<MusicTrack> tracks, IReadOnlyDictionary<string, string> sourceNames,
            CancellationToken cancellationToken)
        {
            var prepared = tracks.Select(track => track.EndpointId is { } endpointId && sourceNames.TryGetValue(endpointId, out var name)
                && name != track.SourceName ? track with { SourceName = name } : track).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            var indexes = new Dictionary<(string, string, string?), int>(prepared.Length);
            for (var index = 0; index < prepared.Length; index++)
            {
                var track = prepared[index];
                indexes.TryAdd((track.Id, track.SourceId, track.EndpointId), index);
            }

            return new BrowseSnapshot(prepared, indexes);
        }

        private void CommitBrowsePage(HomeBrowsePage page, BrowseSnapshot entries, bool preservePage, CoverThumbnailCache.PreloadBatch? covers,
            PreviewSpecification? target, bool artworkPrepared)
        {
            OverlayDownloadedMetadata(entries);
            page.Target = target;
            page.ArtworkPrepared = artworkPrepared;
            page.Tracks.ReplaceAll(entries.Tracks);
            RefreshCardTracks(page, entries, covers);
            var recommendation = ReferenceEquals(page, GetBrowsePage(HomeBrowseMode.Recommendations));
            page.SetRecommendationFooter(recommendation && entries.Tracks.Length == RecommendationCurrentPageTrackCount
                && RecommendationPageCount > 1);
            page.SetReady(!recommendation || entries.Tracks.Length > 0);
            if (!preservePage)
            {
                page.ResetNavigation();
            }
        }

        private void PublishActiveBrowsePage(bool preservePage, bool residentSwitch = false)
        {
            _presentedBrowseVersion = _homeVersion;
            _cardIndexes = ActiveBrowsePage.Snapshot?.Indexes ?? new();
            if (!residentSwitch && SelectedTrack is { } inspected
                && _cardIndexes.TryGetValue((inspected.Id, inspected.SourceId, inspected.EndpointId), out var index))
            {
                SelectedTrack = Tracks[index];
            }

            _libraryPageIndex = preservePage ? Math.Clamp(_libraryPageIndex, 0, Math.Max(0, (Tracks.Count - 1) / LibraryPageSize)) : 0;
            RefreshVisibleTracks(enrich: !residentSwitch);
            OnPropertyChanged(nameof(Tracks));
            OnPropertyChanged(nameof(BrowseRows));
            OnPropertyChanged(nameof(CardTracks));
            OnPropertyChanged(nameof(BrowseSummary));
            OnPropertyChanged(nameof(SelectedBrowseTrack));
            OnPropertyChanged(nameof(SelectedBrowseCard));
            OnPropertyChanged(nameof(BrowseNavigationVersion));
            OnPropertyChanged(nameof(LibrarySummary));
            OnPropertyChanged(nameof(IsBrowsePlaceholderVisible));
        }

        /// <summary>Refreshes local playlists while preserving the selected identity.</summary>
        /// <param name="synchronizeCloud">Whether this local refresh schedules enabled account uploads.</param>
        /// <returns>A task representing the read.</returns>
        private async Task ReloadPlaylistsAsync(bool synchronizeCloud = true)
        {
            await _playlistReloadGate.WaitAsync(_lifetime.Token);
            try
            {
                await ReloadPlaylistsCoreAsync();
            }
            finally
            {
                _playlistReloadGate.Release();
            }

            if (synchronizeCloud)
            {
                RequestCloudCollectionSync();
            }
        }

        /// <summary>Reads local playlists and merges the currently authorized cloud snapshots immediately before publication.</summary>
        /// <returns>A task representing the serialized local read and current snapshot publication.</returns>
        private async Task ReloadPlaylistsCoreAsync()
        {
            var playlists = (await _workspace.GetPlaylistsAsync(_lifetime.Token)).ToList();
            _favorites = playlists.FirstOrDefault(item => item.IsFavorite || item.Id == FavoritesId);
            _lifetime.Token.ThrowIfCancellationRequested();
            var library = (await _workspace.SearchAsync(null, _lifetime.Token)).ToDictionary(item => item.Id, StringComparer.Ordinal);
            _lifetime.Token.ThrowIfCancellationRequested();
            var selectedId = SelectedPlaylist?.Id;
            var selectedLocalId = selectedId is null ? null : _playlistMirrorBackings.GetValueOrDefault(selectedId) ?? selectedId;
            var activeLocalId = _activePlaylistId is null ? null : _playlistMirrorBackings.GetValueOrDefault(_activePlaylistId) ?? _activePlaylistId;
            var projected = ProjectPlaylistMirrors(playlists, _cloudPlaylists.Values.SelectMany(items => items).ToArray(), library);
            _favorites = _favorites is { } favorite && _localPlaylistSnapshots.TryGetValue(favorite.Id, out var localFavorite) ? localFavorite : null;
            RefreshFavoriteMembership(library);
            var catalog = new List<MusicPlaylist>(projected.Count);
            foreach (var playlist in projected.OrderByDescending(item => item.IsFavorite))
            {
                var summary = PlaylistContentClassifier.GetSummary(playlist, library);
                catalog.Add(playlist with
                {
                    ContentKind = summary.Kind,
                    UnresolvedCount = summary.UnresolvedCount,
                    SourceName = playlist.IsCloud ? EndpointProfiles.FirstOrDefault(item => item.Configuration.Id == playlist.EndpointId)?.DisplayName : null
                });
            }

            if (catalog.Count > 0 || _playlists.Count > 0)
            {
                _playlists.ReplaceAll(catalog);
            }
            SelectedPlaylist = Playlists.FirstOrDefault(item => item.Id == selectedId)
                ?? (selectedLocalId is not null && _localPlaylistSnapshots.TryGetValue(selectedLocalId, out var selectedLocal)
                    ? VisiblePlaylistForLocal(selectedLocal) : _favorites is { } currentFavorite ? VisiblePlaylistForLocal(currentFavorite) : Playlists.FirstOrDefault());
            RefreshPlaylistPages();
            OnPropertyChanged(nameof(SelectedHomePlaylist));
            OnPropertyChanged(nameof(FavoriteButtonText));
            OnPropertyChanged(nameof(IsSelectedFavorite));
            OnPropertyChanged(nameof(HasFavorites));
            ToggleFavoriteCommand.NotifyCanExecuteChanged();
            OpenFavoritesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ExportFileName));
            if (!Playlists.Any(item => item.Id == _activePlaylistId))
            {
                _activePlaylistId = activeLocalId is not null && _localPlaylistSnapshots.TryGetValue(activeLocalId, out var activeLocal)
                    ? VisiblePlaylistForLocal(activeLocal).Id : null;
            }

            OnPropertyChanged(nameof(LibraryViewTitle));

            RefreshPlaylistManagementCommands();
            RefreshEndpointCardCommands();
            RefreshSongSocialCommands();
            UpdatePreviewLibrary(library);
        }

        /// <summary>Toggles a favorite by portable identity when available, otherwise by local entry.</summary>
        /// <returns>A task representing the local favorite update.</returns>
        private Task ToggleFavoriteAsync()
        {
            return SelectedTrack is { } track ? ToggleFavoriteTrackCoreAsync(track) : Task.CompletedTask;
        }

        /// <summary>Changes one captured song's logical favorite membership without changing the inspected song.</summary>
        /// <param name="track">The exact song targeted by the user action.</param>
        /// <returns>A task representing local persistence and any configured mirror synchronization.</returns>
        private async Task ToggleFavoriteTrackCoreAsync(MusicTrack track)
        {
            if (_favorites is not { } favorites)
            {
                return;
            }

            MusicPlaylist updated;
            var removing = IsTrackFavorite(track);
            if (removing)
            {
                var hash = TrackMajHash(track);
                var all = await _workspace.SearchAsync(null, _lifetime.Token);
                var removedIds = all.Where(item => item.Id == track.Id || hash is not null && TrackMajHash(item) == hash)
                    .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                updated = favorites with
                {
                    TrackIds = favorites.TrackIds.Where(id => !removedIds.Contains(id)).ToArray(),
                    MajCollection = favorites.MajCollection is { } definition ? definition with
                    {
                        Entries = definition.Entries.Where(entry => entry.Hash != hash
                            && (entry.TrackId is null || !removedIds.Contains(entry.TrackId))).ToArray()
                    } : null,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
            }
            else
            {
                updated = favorites with
                {
                    TrackIds = favorites.TrackIds.Append(track.Id).Distinct(StringComparer.Ordinal).ToArray(),
                    UpdatedAt = DateTimeOffset.UtcNow
                };
            }

            await _workspace.SavePlaylistAsync(updated, _lifetime.Token);
            if (removing)
            {
                RememberPlaylistMirrorRemoval(favorites, track);
            }
            else
            {
                RestorePlaylistMirrorMember(favorites.Id, track);
            }

            await ReloadPlaylistsAsync();
            if (IsLocalPlaylistOpen(favorites.Id))
            {
                await ReloadLibraryAsync();
            }

            Status = "我喜欢已更新";
        }

        /// <summary>Opens the logical favorites collection through its current source or local presentation.</summary>
        /// <returns>A task representing the local list refresh.</returns>
        private Task OpenFavoritesAsync()
        {
            SelectedPlaylist = _favorites is { } favorites ? VisiblePlaylistForLocal(favorites) : null;
            UseHomeMode(HomeBrowseMode.Playlists);
            return ReloadLibraryAsync();
        }

        /// <summary>Reads a source-compatible favorite identity without replacing the path-based entry identity.</summary>
        /// <param name="track">The music entry.</param>
        /// <returns>The portable source hash, or null when unavailable.</returns>
        private static string? TrackMajHash(MusicTrack track)
        {
            return track.MajChartHash ?? (track.RemoteId is not null ? track.Revision : null);
        }

        /// <summary>Formats actual stream metadata without assigning a subjective quality label.</summary>
        /// <param name="info">The current parsed stream, or null before preparation.</param>
        /// <returns>A readable codec, bitrate, sample rate, channel and size summary.</returns>
        private static string FormatAudioDetails(AudioStreamInfo? info)
        {
            if (info is null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(info.CodecName))
            {
                parts.Add(info.CodecName);
            }

            if (info.BitrateBitsPerSecond is { } bitrate)
            {
                parts.Add($"{(info.IsBitrateEstimated ? "约 " : "")}{bitrate / 1000d:0.#} kbps{(info.IsBitrateEstimated ? "（文件平均估算）" : "")}");
            }

            if (info.SampleRateHz is { } sampleRate)
            {
                parts.Add($"{sampleRate / 1000d:0.##} kHz");
            }

            if (info.Channels is { } channels)
            {
                parts.Add($"{channels} 声道");
            }

            if (info.FileSizeBytes is { } bytes)
            {
                parts.Add($"{bytes / 1048576d:0.##} MiB");
            }

            return parts.Count == 0 ? "音频参数未知" : string.Join(" · ", parts);
        }

        /// <summary>Creates a named local playlist.</summary>
        /// <returns>A task representing persistence.</returns>
        /// <exception cref="ArgumentException">The name is blank.</exception>
        private async Task CreatePlaylistAsync()
        {
            var name = NewPlaylistName.Trim();
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            await _workspace.SavePlaylistAsync(new MusicPlaylist
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                IsFavorite = !HasFavorites && name == "我喜欢"
            }, _lifetime.Token);
            await ReloadPlaylistsAsync();
            NewPlaylistName = string.Empty;
            Status = $"已创建播放列表：{name}";
        }

        /// <summary>Adds the selected music to the selected local playlist.</summary>
        /// <returns>A task representing persistence.</returns>
        private async Task AddToPlaylistAsync()
        {
            if (SelectedTrack is not { } track || SelectedPlaylist is not { } visible || ResolveLocalPlaylist(visible) is not { } playlist)
            {
                return;
            }

            var updated = playlist with
            {
                TrackIds = playlist.TrackIds.Contains(track.Id, StringComparer.Ordinal)
                    ? playlist.TrackIds : playlist.TrackIds.Append(track.Id).ToArray(),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await _workspace.SavePlaylistAsync(updated, _lifetime.Token);
            RestorePlaylistMirrorMember(playlist.Id, track);
            await ReloadPlaylistsAsync();
            if (IsLocalPlaylistOpen(playlist.Id))
            {
                await ReloadLibraryAsync();
            }

            Status = $"已加入：{playlist.Name}";
        }

        /// <summary>Explicitly opens the selected playlist in its saved order.</summary>
        /// <returns>A task representing the local refresh.</returns>
        private Task OpenPlaylistAsync()
        {
            UseHomeMode(HomeBrowseMode.Playlists);
            _activePlaylistId = SelectedPlaylist?.Id;
            return ReloadLibraryAsync();
        }

        /// <summary>Clears the active playlist filter without changing the add target.</summary>
        /// <returns>A task representing the local refresh.</returns>
        private Task ShowAllAsync()
        {
            UseHomeMode(HomeBrowseMode.Library);
            return ReloadLibraryAsync();
        }

        /// <summary>Saves one edited source while preserving additional configured sources.</summary>
        /// <returns>A task representing persistence.</returns>
        /// <exception cref="ArgumentException">The edited source address is invalid.</exception>
        private async Task SaveSettingsAsync()
        {
            _settings = SearchPreferences.Normalize(LocalDirectorySettings.Normalize(await _workspace.LoadSettingsAsync(_lifetime.Token)));
            var endpoints = _settings.Endpoints.ToList();
            var activeId = SelectedEndpointProfile?.Configuration.Id;
            var changedSource = false;
            var addressChanged = false;
            EndpointConfiguration? edit = null;
            if (!string.IsNullOrWhiteSpace(EndpointUrl))
            {
                if (!Uri.TryCreate(EndpointUrl.Trim(), UriKind.Absolute, out var uri))
                {
                    throw new ArgumentException("请输入有效的 HTTPS 接入点地址。");
                }

                var index = endpoints.FindIndex(item => item.Id == activeId);
                var endpoint = new EndpointConfiguration
                {
                    Id = index >= 0 ? endpoints[index].Id : Guid.NewGuid().ToString("N"),
                    Name = string.IsNullOrWhiteSpace(EndpointName) ? "自定义来源" : EndpointName.Trim(),
                    BaseUri = uri,
                    ServerId = index >= 0 && endpoints[index].BaseUri == uri ? endpoints[index].ServerId : null,
                    Accounts = index >= 0 ? endpoints[index].Accounts : Array.Empty<SavedEndpointAccount>(),
                    SelectedAccountId = index >= 0 ? endpoints[index].SelectedAccountId : null
                };
                if (index >= 0)
                {
                    changedSource = endpoints[index].Name != endpoint.Name || endpoints[index].BaseUri != uri;
                    addressChanged = endpoints[index].BaseUri != uri;

                    endpoints[index] = endpoint;
                }
                else
                {
                    endpoints.Add(endpoint);
                }

                activeId = endpoint.Id;
                edit = endpoint;
            }

            if (_workspace is IEndpointPreferencesWorkspace preferences)
            {
                _settings = await preferences.SaveEndpointSelectionAsync(activeId, edit, _lifetime.Token);
            }
            else
            {
                var settings = _settings with { OnlineEnabled = OnlineEnabled, ActiveEndpointId = activeId, Endpoints = endpoints };
                await _workspace.SaveSettingsAsync(settings, _lifetime.Token);
                _settings = SearchPreferences.Normalize(LocalDirectorySettings.Normalize(await _workspace.LoadSettingsAsync(_lifetime.Token)));
            }
            if (addressChanged && edit is not null)
            {
                ClearAccountSnapshots(edit.Id);
            }
            ReloadEndpointProfiles(activeId);
            if (changedSource)
            {
                await ReloadPlaylistsAsync();
                await ReloadLibraryAsync();
            }

            Status = "设置已保存";
        }

        /// <summary>Synchronizes metadata only after an explicit user action.</summary>
        /// <returns>A task representing synchronization.</returns>
        /// <exception cref="InvalidOperationException">No source is configured.</exception>
        private async Task SynchronizeAsync()
        {
            await SaveSettingsAsync();
            var endpoint = _settings.Endpoints.FirstOrDefault(item => item.Id == _settings.ActiveEndpointId)
                ?? throw new InvalidOperationException("请先填写接入点地址。");
            var count = await TraceOperationAsync(DiagnosticArea.Library, DiagnosticAction.Synchronize,
                () => _workspace.SynchronizeAsync(endpoint, _lifetime.Token), static tracks => tracks);
            _remoteMetadataChecked.Clear();
            _settings = await _workspace.LoadSettingsAsync(_lifetime.Token);
            ReloadEndpointProfiles(endpoint.Id);
            await ReloadLibraryAsync();
            ShowSyncConfirmation($"已同步 {count} 首音乐");
        }

        /// <summary>Protects a complete audio download from cache cleanup.</summary>
        /// <returns>A task representing the download.</returns>
        private async Task DownloadAsync()
        {
            if (SelectedTrack is { } track)
            {
                await _workspace.ResolveAudioAsync(track, true, _lifetime.Token);
                var page = _libraryPageIndex;
                await ReloadLibraryAsync();
                if (page > 0)
                {
                    _libraryPageIndex = Math.Min(page, Math.Max(0, (Tracks.Count - 1) / LibraryPageSize));
                    RefreshVisibleTracks();
                }

                Status = $"已在本地：{track.Title}";
            }
        }

        /// <summary>Explicitly removes managed local music without changing imported source directories.</summary>
        /// <returns>A task representing cleanup.</returns>
        private async Task ClearCacheAsync()
        {
            if (_workspace is ITrackMediaRemovalWorkspace)
            {
                await CleanupLocalMediaCoreAsync(null);
                return;
            }

            await _workspace.ClearCacheAsync(_lifetime.Token);
            await ResetCardDownloadProgress();
            Status = "本地音乐已清理";
        }

        /// <summary>Resumes the loaded resource or starts the selected track when nothing is paused.</summary>
        /// <returns>A task representing resumed or newly started playback.</returns>
        private async Task PlayAsync()
        {
            if (CanResume)
            {
                await _playback.ResumeAsync(_lifetime.Token);
                return;
            }

            await StartSelectedTrackAsync();
        }

        /// <summary>Explicitly starts the browsing selection independently of a paused queue entry.</summary>
        /// <returns>A task representing selected-track playback.</returns>
        private Task StartSelectedTrackAsync()
        {
            if (SelectedTrack is not { } track ||
                _playback.Snapshot is { State: PlaybackState.Playing } current && SamePreviewTrack(current.Track, track))
            {
                return Task.CompletedTask;
            }

            return StartBrowseTrackAsync(track);
        }

        /// <summary>Observes the audio owner independently of the browsing selection.</summary>
        /// <param name="sender">The notifying playback owner.</param>
        /// <param name="eventArgs">The state notification.</param>
        private void OnPlaybackStateChanged(object? sender, EventArgs eventArgs)
        {
            if (Volatile.Read(ref _isDisposing))
            {
                return;
            }

            var snapshot = _playback.Snapshot;
            InvalidateSeekForMediaChange(snapshot);

            _dispatch(() =>
            {
                if (!Volatile.Read(ref _isDisposing))
                {
                    var current = WithDownloadedPlaybackMetadata(_playback.Snapshot);
                    var previous = _playbackSnapshot;
                    var playbackChanged = previous.State != current.State || !SamePreviewTrack(previous.Track, current.Track);
                    var changed = playbackChanged || previous.Error != current.Error;
                    var timelineChanged = playbackChanged || previous.Duration != current.Duration
                        || (_pendingSongDragging && current.Track is not null);
                    var audioChanged = !ReferenceEquals(_playbackSnapshot.AudioInfo, current.AudioInfo);
                    _playbackSnapshot = current;
                    if (current.Track is not null)
                    {
                        _pendingSong = null;
                        _pendingSongDragging = false;
                    }
                    if (playbackChanged)
                    {
                        RecordDiagnostic(DiagnosticArea.Playback, DiagnosticAction.PlaybackState,
                            current.State == PlaybackState.Failed ? DiagnosticResult.Failed : DiagnosticResult.Changed,
                            value: (int)current.State);
                        RefreshCardPlayback(previous.Track, current);
                        OnPropertyChanged(nameof(PlaybackTrack));
                        OnPropertyChanged(nameof(MusicTransportTrack));
                        OnPropertyChanged(nameof(TransportTrack));
                    }
                    if (changed && (_majViewSession is not null || _majViewOpening is not null) && current.State is (PlaybackState.Loading or PlaybackState.Playing))
                    {
                        CloseMajView();
                    }
                    SyncAudioOutputState();
                    PublishPlaybackMetadata(current);
                    if (_seekInvalidated && (_musicDragging || _committedSeek is not null))
                    {
                        CancelSeek();
                    }
                    else if (timelineChanged)
                    {
                        NotifyTimeline();
                    }
                    else if (!IsSongChartPreviewSelected && previous.Position != current.Position)
                    {
                        NotifyPositionChanged();
                    }
                    if (audioChanged || changed)
                    {
                        OnPropertyChanged(nameof(AudioDetails));
                        OnPropertyChanged(nameof(HasAudioDetails));
                    }
                    if (changed)
                    {
                        OnPropertyChanged(nameof(TransportTitle));
                        OnPropertyChanged(nameof(PlaybackTitle));
                        OnPropertyChanged(nameof(PlaybackArtist));
                        OnPropertyChanged(nameof(PlayButtonText));
                        OnPropertyChanged(nameof(TransportButtonText));
                        OnPropertyChanged(nameof(IsPlaying));
                        OnPropertyChanged(nameof(PlaybackHint));
                        OnPropertyChanged(nameof(HasPlaybackHint));
                        RefreshCommands();
                    }
                }
            });
        }

        /// <summary>Refreshes all command availability checks.</summary>
        private void RefreshCommands()
        {
            OnPropertyChanged(nameof(ShowSelectedDownload));
            foreach (var command in new[] { SearchCommand, CreatePlaylistCommand, AddToPlaylistCommand, OpenPlaylistCommand, ShowAllCommand, SaveSettingsCommand,
                SynchronizeCommand, DownloadCommand, ClearCacheCommand, CleanupLocalMediaCommand, PlayCommand, PauseCommand, NextCommand, PreviousCommand,
                ToggleFavoriteCommand, OpenFavoritesCommand, RescanCommand, NewEndpointCommand, RemoveEndpointCommand,
                LoginCommand, GuestCommand, SynchronizeAllCommand, RefreshCloudPlaylistsCommand, RecommendationsCommand,
                MoreRecommendationsCommand, PreviousRecommendationPageCommand, NextRecommendationPageCommand,
                PreviousLibraryPageCommand, NextLibraryPageCommand, NewAccountCommand,
                SaveAccountCommand, RemoveAccountCommand, NewDirectoryCommand, SaveDirectoryCommand, ScanDirectoryCommand, RemoveDirectoryCommand,
                RefreshOutputDevicesCommand, SaveAudioSettingsCommand, SaveMediaStorageCommand, RequestFileAccessCommand, CheckAppUpdateCommand, TogglePlayPauseCommand,
                ToggleShuffleCommand, CycleRepeatModeCommand,
                PreviousPlaylistPageCommand, NextPlaylistPageCommand, PreviousDirectoryPageCommand, NextDirectoryPageCommand,
                ShowRecommendationsModeCommand, ShowPlaylistsModeCommand, ShowLibraryModeCommand, BeginSearchCommand, CancelSearchCommand })
            {
                command?.NotifyCanExecuteChanged();
            }

            RefreshPlaylistManagementCommands();
            RefreshEndpointCardCommands();
            RefreshSongSocialCommands();
        }

        /// <summary>Updates a property and notifies the view.</summary>
        /// <typeparam name="T">The property value type.</typeparam>
        /// <param name="field">The backing field.</param>
        /// <param name="value">The new value.</param>
        /// <param name="name">The property name.</param>
        /// <returns>Whether the value changed.</returns>
        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(name);
            return true;
        }

        /// <summary>Notifies bindings of a changed property.</summary>
        /// <param name="name">The property name.</param>
        private void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>Marshals audio notifications to Avalonia's presentation thread.</summary>
        /// <param name="action">The notification to execute.</param>
        private static void DispatchToUi(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
        }
    }
}
