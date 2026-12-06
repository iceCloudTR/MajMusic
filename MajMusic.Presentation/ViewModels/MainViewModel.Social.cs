#nullable enable

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using MajMusic.Core.Abstractions;
using MajMusic.Core.Models;
using MajMusic.Core.Network;
using MajMusic.Presentation.Commands;
using MajMusic.Presentation.Diagnostics;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Owns expanded song details and source-scoped interaction requests independently of playback.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Stores whether the inspected song uses the expanded details presentation.</summary>
        private bool _isSongDetailsExpanded;
        /// <summary>Retains the explicitly requested chart pane independently of discussion loading.</summary>
        private bool _isSongChartPreviewSelected;
        /// <summary>Identifies the exact selected song, endpoint and account displayed by interaction controls.</summary>
        private SongSocialScope? _songSocialScope;
        /// <summary>Cancels requests when the inspected chart or its account changes.</summary>
        private CancellationTokenSource? _songSocialCancellation;
        /// <summary>Rejects late reads and writes from a previous details selection.</summary>
        private long _songSocialVersion;
        /// <summary>Retains the last source-confirmed interaction summary for this selection.</summary>
        private TrackSocialState? _songSocialState;
        /// <summary>Retains the last finite comment page and its continuation.</summary>
        private TrackCommentPage? _songCommentPage;
        /// <summary>Retains loaded top-level comment threads before flattening them for virtualization.</summary>
        private readonly List<TrackComment> _songCommentThreads = new();
        /// <summary>Stores the unsent text for the currently displayed chart and account.</summary>
        private string _songCommentDraft = string.Empty;
        /// <summary>Stores the explicit reply target in the current chart.</summary>
        private SongCommentItemViewModel? _songReplyTarget;
        /// <summary>Stores a details-local request failure or action result.</summary>
        private string _songSocialStatus = string.Empty;
        /// <summary>Indicates that an interaction summary or comment page is loading.</summary>
        private bool _isSongSocialLoading;
        /// <summary>Prevents overlapping mutations within the currently displayed source scope.</summary>
        private bool _isSongSocialMutating;
        /// <summary>Indicates that the current composer is submitting its captured text.</summary>
        private bool _isSongCommentSending;
        /// <summary>Retains an observed automatic read for deterministic shutdown and regression checks.</summary>
        private Task _songSocialUpdate = Task.CompletedTask;

        /// <summary>Gets or sets whether the selected song fills the details presentation.</summary>
        public bool IsSongDetailsExpanded
        {
            get => _isSongDetailsExpanded;
            set
            {
                if (SetField(ref _isSongDetailsExpanded, value))
                {
                    RefreshSongSocialCommands();
                    if (value)
                    {
                        if (!IsSongChartPreviewSelected)
                        {
                            QueueSongSocialRefresh();
                            _ = EnsureMajViewDifficultiesAsync();
                        }
                    }
                    else
                    {
                        _ = ReleaseDrawerVideoAsync();
                        CancelPreparedNativePreview();
                        if (IsChartSourceEditing)
                        {
                            ParkChartSourceEdit(SelectedTrack);
                            EndChartSourceEdit();
                        }
                        IsSongChartPreviewSelected = false;
                        ResetChartLoadDelay();
                        CancelDifficultyLookup();
                        CancelSongSocialRequests();
                        NotifySongSocialBindings();
                    }
                    NotifyChartSourceCommands();
                }
            }
        }

        /// <summary>Gets the action opening the selected song's expanded details.</summary>
        public AsyncCommand OpenExpandedSongDetailsCommand { get; private set; } = null!;
        /// <summary>Gets the action returning to the compact details presentation.</summary>
        public AsyncCommand CloseExpandedSongDetailsCommand { get; private set; } = null!;
        /// <summary>Gets the action returning the expanded center pane to source comments.</summary>
        public AsyncCommand ShowSongCommentsCommand { get; private set; } = null!;
        /// <summary>Lets an attached details view capture the outgoing pane before its bindings and preview session change.</summary>
        internal event Action<bool>? ChartTabChanging;
        /// <summary>Gets or sets whether expanded details display the chart viewport.</summary>
        public bool IsSongChartPreviewSelected
        {
            get => _isSongChartPreviewSelected;
            set
            {
                if (_isSongChartPreviewSelected == value)
                {
                    return;
                }
                if (IsSongDetailsExpanded && !IsChartFullscreen && !_isDisposing)
                {
                    ChartTabChanging?.Invoke(value);
                }
                CancelSeek();
                if (value && SelectedTrack is { } track)
                {
                    ResetChartLoadDelay();
                    CancelDifficultyLookup();
                    PrimeChartClock(track);
                }
                SetField(ref _isSongChartPreviewSelected, value);
                if (!value)
                {
                    CancelMajView();
                    QueueSongSocialRefresh();
                }
                NotifyChartOwner();
                OnPropertyChanged(nameof(IsSongSocialPaneVisible));
                NotifyChartSourceCommands();
                UpdateChartSourceCursor();
            }
        }
        /// <summary>Gets the independent chart upvote action, separate from favorites.</summary>
        public AsyncCommand ToggleSongLikeCommand { get; private set; } = null!;
        /// <summary>Gets the action reloading a finite source summary and first comment page.</summary>
        public AsyncCommand RefreshSongSocialCommand { get; private set; } = null!;
        /// <summary>Gets the next finite comment page action.</summary>
        public AsyncCommand LoadMoreSongCommentsCommand { get; private set; } = null!;
        /// <summary>Gets the action posting the captured composer text to its original chart.</summary>
        public AsyncCommand PostSongCommentCommand { get; private set; } = null!;
        /// <summary>Gets the action clearing the explicit reply target.</summary>
        public AsyncCommand CancelSongReplyCommand { get; private set; } = null!;
        /// <summary>Gets the flat source-confirmed comment rows used by virtualized views.</summary>
        public ObservableCollection<SongCommentItemViewModel> SongComments { get; } = new();
        /// <summary>Gets completion of the current automatically requested details read.</summary>
        public Task SongSocialUpdate => _songSocialUpdate;
        /// <summary>Gets whether the inspected chart retains a MajNet identity, including cached songs.</summary>
        internal bool HasMajNetSelection => HasOnlineTrackIdentity(SelectedTrack);
        /// <summary>Gets whether the inspected song can expose live source interactions.</summary>
        public bool IsSongSocialVisible => OnlineEnabled && HasMajNetSelection && _workspace is ITrackSocialWorkspace;
        /// <summary>Gets whether the expanded center pane has either social content or a chart preview.</summary>
        public bool IsSongSocialPaneVisible => IsSongSocialVisible || IsSongChartPreviewSelected;
        /// <summary>Gets whether this source session can change chart or comment votes.</summary>
        public bool CanLikeSong => IsSongSocialVisible && !_isSongSocialLoading && !_isSongSocialMutating && !_isDisposing
            && _songSocialState is { CanInteract: true } && CurrentSongSocialSession()?.IsLoggedIn == true;
        /// <summary>Gets whether the current source account has upvoted this chart.</summary>
        public bool IsSongLiked => IsSongSocialVisible && _songSocialState?.MyVote == 1;
        /// <summary>Gets the positive vote label without fabricating a count before the first successful read.</summary>
        public string SongLikeText => IsSongSocialVisible && _songSocialState is { } state ? state.Upvotes.ToString(CultureInfo.CurrentCulture) : "—";
        /// <summary>Gets the source comment-count label.</summary>
        public string SongCommentCountText => (IsSongSocialVisible ? _songSocialState?.CommentCount.ToString(CultureInfo.CurrentCulture) : null) is { } count
            ? count + " 条评论" : "— 条评论";
        /// <summary>Gets the account used by this chart's source, independently of the library source picker.</summary>
        public string SongSocialAccountText => IsSongSocialVisible ? CurrentSongSocialSession()?.DisplayName ?? "Guest" : string.Empty;
        /// <summary>Gets whether source comments or summary are currently loading.</summary>
        public bool IsSongSocialLoading => _isSongSocialLoading;
        /// <summary>Gets whether the composer is currently submitting its captured comment.</summary>
        public bool IsSongCommentSending => _isSongCommentSending;
        /// <summary>Gets whether the server reports another finite page after the displayed one.</summary>
        public bool HasMoreSongComments => IsSongSocialVisible && _songCommentPage?.HasMore == true;
        /// <summary>Gets or sets the current chart's unsent plain text.</summary>
        public string SongCommentDraft
        {
            get => _songCommentDraft;
            set
            {
                if (SetField(ref _songCommentDraft, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(CanPostSongComment));
                    PostSongCommentCommand.NotifyCanExecuteChanged();
                }
            }
        }
        /// <summary>Gets whether the current composer can publish within the source's Unicode text limit.</summary>
        public bool CanPostSongComment => CanLikeSong && !string.IsNullOrWhiteSpace(SongCommentDraft)
            && SongCommentDraft.Trim().EnumerateRunes().Count() <= 10000;
        /// <summary>Gets stable composer visibility independently of draft text and transient request activity.</summary>
        public bool CanComposeSongComment => IsSongSocialVisible && !_isDisposing
            && _songSocialState is { CanInteract: true } && CurrentSongSocialSession()?.IsLoggedIn == true;
        /// <summary>Gets the current reply-target label.</summary>
        public string ReplyingToText => _songReplyTarget is { } target ? "回复 " + target.Author : string.Empty;
        /// <summary>Gets whether the composer targets a specific comment.</summary>
        public bool HasSongReplyTarget => _songReplyTarget is not null;
        /// <summary>Gets a brief result or error local to song details.</summary>
        public string SongSocialStatus => _songSocialStatus;
        /// <summary>Gets whether details have a brief source result to display.</summary>
        public bool HasSongSocialStatus => !string.IsNullOrWhiteSpace(_songSocialStatus);

        /// <summary>Creates details commands without occupying the application's playback or navigation busy state.</summary>
        private void InitializeSongSocialCommands()
        {
            OpenExpandedSongDetailsCommand = CreateSongSocialCommand(OpenDefaultMajViewAsync, () => SelectedTrack is not null);
            CloseExpandedSongDetailsCommand = CreateSongSocialCommand(() =>
            {
                IsSongDetailsExpanded = false;
                return Task.CompletedTask;
            });
            ShowSongCommentsCommand = CreateSongSocialCommand(() =>
            {
                IsSongChartPreviewSelected = false;
                return Task.CompletedTask;
            }, () => SelectedTrack is not null);
            ToggleSongLikeCommand = CreateSongSocialCommand(ToggleSongLikeAsync, () => CanLikeSong);
            RefreshSongSocialCommand = CreateSongSocialCommand(() => LoadSongSocialAsync(false), () => IsSongSocialVisible && !_isSongSocialLoading && !_isSongSocialMutating);
            LoadMoreSongCommentsCommand = CreateSongSocialCommand(() => LoadSongSocialAsync(true), () => HasMoreSongComments && !_isSongSocialLoading && !_isSongSocialMutating);
            PostSongCommentCommand = CreateSongSocialCommand(PostSongCommentAsync, () => CanPostSongComment);
            CancelSongReplyCommand = CreateSongSocialCommand(() =>
            {
                _songReplyTarget = null;
                NotifySongSocialBindings();
                return Task.CompletedTask;
            }, () => HasSongReplyTarget && !_isSongCommentSending);
        }

        /// <summary>Builds a source-scoped operation observed by the owning view lifetime.</summary>
        /// <param name="action">The action to register and await.</param>
        /// <param name="canExecute">An optional source availability check.</param>
        /// <returns>The observed asynchronous command.</returns>
        internal AsyncCommand CreateSongSocialCommand(Func<Task> action, Func<bool>? canExecute = null)
        {
            return new AsyncCommand(() => RunTrackedAsync(action), ReportSongSocialError,
                () => !_isDisposing && (canExecute?.Invoke() ?? true));
        }

        /// <summary>Refreshes source ownership when selection, online permission or an account changes.</summary>
        private void RefreshSongSocialCommands()
        {
            if (SelectedTrack is null && _isSongDetailsExpanded && !_usingNewChartAudio)
            {
                _isSongDetailsExpanded = false;
                OnPropertyChanged(nameof(IsSongDetailsExpanded));
            }
            var scope = CaptureSongSocialScope();
            if (scope != _songSocialScope)
            {
                CancelSongSocialRequests();
                _songSocialScope = scope;
                _songSocialState = null;
                _songCommentPage = null;
                _songCommentThreads.Clear();
                SongComments.Clear();
                _songCommentDraft = string.Empty;
                _songReplyTarget = null;
                _songSocialStatus = string.Empty;
                if (IsSongDetailsExpanded && scope?.IsAvailable == true && !_isDisposing)
                {
                    QueueSongSocialRefresh();
                }
            }
            NotifySongSocialBindings();
        }

        /// <summary>Captures the selected song and its optional source session without issuing a request.</summary>
        /// <returns>The current selection scope, or null when no song is selected.</returns>
        private SongSocialScope? CaptureSongSocialScope()
        {
            if (SelectedTrack is not { } track)
            {
                return null;
            }
            var available = IsSongSocialVisible;
            var endpoint = available ? _settings.Endpoints.FirstOrDefault(item => item.Id == track.EndpointId) : null;
            var session = available ? CurrentSongSocialSession(track) : null;
            return new SongSocialScope(track.Id, track.SourceId, track.EndpointId, track.RemoteId,
                endpoint?.BaseUri.AbsoluteUri, available, session?.IsLoggedIn == true, session?.Username);
        }

        /// <summary>Determines whether a song retains a remote chart identity after its media is downloaded.</summary>
        /// <param name="track">The selected song, or null when the details page is empty.</param>
        /// <returns>Whether the song can still be routed to its source-owned social data.</returns>
        private static bool HasOnlineTrackIdentity(MusicTrack? track)
        {
            return track?.RemoteId is { Length: > 0 };
        }

        /// <summary>Reads the session belonging to the inspected chart rather than the active library filter.</summary>
        /// <returns>The chart's current endpoint session, when available.</returns>
        private EndpointSession? CurrentSongSocialSession(MusicTrack? track = null)
        {
            var endpointId = (track ?? SelectedTrack)?.EndpointId;
            return endpointId is null ? null : _onlineWorkspace?.GetEndpointSessions().FirstOrDefault(item => item.EndpointId == endpointId);
        }

        /// <summary>Schedules one observed automatic read after opening or changing expanded details.</summary>
        private void QueueSongSocialRefresh()
        {
            if (!IsSongDetailsExpanded || IsSongChartPreviewSelected || !IsSongSocialVisible
                || _songCommentPage is not null || _isDisposing || _isSongSocialLoading
                || _songSocialScope != CaptureSongSocialScope())
            {
                return;
            }
            _songSocialUpdate = RunTrackedAsync(async () =>
            {
                try
                {
                    await LoadSongSocialAsync(false);
                }
                catch (OperationCanceledException)
                {
                    // A closed details view or a different source owns subsequent results.
                }
                catch (Exception exception)
                {
                    ReportSongSocialError(exception);
                }
            });
        }

        /// <summary>Loads the discussion or its next page, publishing only to the original selection.</summary>
        /// <param name="append">Whether to append the next finite comment page.</param>
        private async Task LoadSongSocialAsync(bool append)
        {
            if (_workspace is not ITrackSocialWorkspace social || SelectedTrack is not { } track || !IsSongSocialVisible || _isSongSocialLoading)
            {
                return;
            }
            var scope = _songSocialScope;
            var version = _songSocialVersion;
            var token = SongSocialToken();
            var page = append ? (_songCommentPage?.Page ?? 0) + 1 : 1;
            var startedAt = Stopwatch.GetTimestamp();
            var outcome = DiagnosticResult.Canceled;
            int? commentCount = null;
            RecordDiagnostic(DiagnosticArea.Social, DiagnosticAction.LoadComments, DiagnosticResult.Started, value: page);
            _isSongSocialLoading = true;
            _songSocialStatus = string.Empty;
            NotifySongSocialBindings();
            try
            {
                var commentsRead = social.GetTrackCommentsAsync(track, page, "best", token);
                var state = _songSocialState;
                if (!append)
                {
                    var summaryRead = social.GetTrackSocialAsync(track, token);
                    await Task.WhenAll(summaryRead, commentsRead);
                    state = await summaryRead;
                }
                var comments = await commentsRead;
                if (!OwnsSongSocialResult(scope, version))
                {
                    return;
                }
                _songSocialState = state;
                _songCommentPage = comments;
                if (!append)
                {
                    _songCommentThreads.Clear();
                }
                foreach (var comment in _songCommentPage.Items)
                {
                    var index = _songCommentThreads.FindIndex(item => item.Id == comment.Id);
                    if (index >= 0)
                    {
                        _songCommentThreads[index] = comment;
                    }
                    else
                    {
                        _songCommentThreads.Add(comment);
                    }
                }
                PublishSongComments();
                commentCount = comments.Items.Count;
                outcome = DiagnosticResult.Succeeded;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                outcome = DiagnosticResult.Failed;
                if (OwnsSongSocialResult(scope, version))
                {
                    ReportSongSocialError(exception);
                }
            }
            finally
            {
                RecordDiagnostic(DiagnosticArea.Social, DiagnosticAction.LoadComments, outcome,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, value: commentCount);
                if (version == _songSocialVersion && scope == _songSocialScope)
                {
                    _isSongSocialLoading = false;
                    RefreshSongSocialCommands();
                }
            }
        }

        /// <summary>Returns a cancellation token bound to the currently displayed chart and account.</summary>
        /// <returns>The token canceled by closing or changing the current details scope.</returns>
        private CancellationToken SongSocialToken()
        {
            _songSocialCancellation ??= CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            return _songSocialCancellation.Token;
        }

        /// <summary>Rejects late results after account, source, selection or details lifetime changes.</summary>
        private bool OwnsSongSocialResult(SongSocialScope? scope, long version)
        {
            return !_isDisposing && version == _songSocialVersion && scope == _songSocialScope && scope == CaptureSongSocialScope();
        }

        /// <summary>Invalidates in-flight reads and writes without blocking playback.</summary>
        private void CancelSongSocialRequests()
        {
            _songSocialVersion++;
            if (_isSongSocialMutating)
            {
                // The server may have applied a vote or a post before the details were closed.
                _songCommentPage = null;
            }
            _songSocialCancellation?.Cancel();
            _songSocialCancellation?.Dispose();
            _songSocialCancellation = null;
            _isSongSocialLoading = false;
            _isSongSocialMutating = false;
            _isSongCommentSending = false;
        }

        /// <summary>Casts or withdraws one chart upvote using source-confirmed counts.</summary>
        private Task ToggleSongLikeAsync()
        {
            return MutateSongSocialAsync(DiagnosticAction.LikeSong, async (social, track, token) =>
            {
                var result = await social.SetTrackVoteAsync(track, IsSongLiked ? 0 : 1, token);
                return () =>
                {
                    if (_songSocialState is { } state)
                    {
                        _songSocialState = state with { Score = result.Score, Upvotes = result.Upvotes, Downvotes = result.Downvotes, MyVote = result.MyVote };
                    }
                };
            });
        }

        /// <summary>Publishes only the captured draft and reply target, clearing them after confirmed success.</summary>
        private Task PostSongCommentAsync()
        {
            var text = SongCommentDraft.Trim();
            var parent = _songReplyTarget?.Id;
            return MutateSongSocialAsync(DiagnosticAction.PostComment, async (social, track, token) =>
            {
                await social.PostTrackCommentAsync(track, text, parent, token);
                return () =>
                {
                    if (SongCommentDraft.Trim() == text && _songReplyTarget?.Id == parent)
                    {
                        _songCommentDraft = string.Empty;
                        _songReplyTarget = null;
                    }
                    _songSocialStatus = "评论已发表";
                };
            }, refreshComments: true, sendingComment: true);
        }

        /// <summary>Targets the composer at a current displayed comment without copying its text.</summary>
        /// <param name="comment">The currently displayed reply target.</param>
        internal void ReplyToSongComment(SongCommentItemViewModel comment)
        {
            if (CanLikeSong && SongComments.Contains(comment) && !comment.IsDeleted)
            {
                _songReplyTarget = comment;
                NotifySongSocialBindings();
            }
        }

        /// <summary>Deletes a verified author-owned comment through its chart's account.</summary>
        /// <param name="comment">The currently displayed author-owned comment.</param>
        internal Task DeleteSongCommentAsync(SongCommentItemViewModel comment)
        {
            if (!SongComments.Contains(comment) || !comment.CanDelete)
            {
                return Task.CompletedTask;
            }
            return MutateSongSocialAsync(DiagnosticAction.DeleteComment, async (social, track, token) =>
            {
                var result = await social.DeleteTrackCommentAsync(track, comment.Id, token);
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException("评论未删除");
                }
                return () =>
                {
                    if (_songReplyTarget?.Id == comment.Id)
                    {
                        _songReplyTarget = null;
                    }
                    _songSocialStatus = "评论已删除";
                };
            }, refreshComments: true);
        }

        /// <summary>Casts or withdraws an upvote on one current comment.</summary>
        /// <param name="comment">The displayed source comment.</param>
        internal Task ToggleSongCommentLikeAsync(SongCommentItemViewModel comment)
        {
            if (!SongComments.Contains(comment) || comment.IsDeleted)
            {
                return Task.CompletedTask;
            }
            return MutateSongSocialAsync(DiagnosticAction.LikeComment, async (social, track, token) =>
            {
                var result = await social.SetTrackCommentVoteAsync(track, comment.Id, comment.IsLiked ? 0 : 1, token);
                return () =>
                {
                    comment.ApplyVote(result);
                    for (var index = 0; index < _songCommentThreads.Count; index++)
                    {
                        _songCommentThreads[index] = UpdateVote(_songCommentThreads[index]);
                    }
                };
                TrackComment UpdateVote(TrackComment source)
                {
                    return source.Id == comment.Id ? source with { Score = result.Score, MyVote = result.MyVote }
                        : source with { Replies = source.Replies.Select(UpdateVote).ToArray() };
                }
            });
        }

        /// <summary>Serializes one source mutation and applies its result only to its captured chart and account.</summary>
        /// <param name="action">The operation category stored in diagnostic events.</param>
        /// <param name="mutation">Performs a source action and returns its deferred presentation update.</param>
        /// <param name="refreshComments">Whether successful completion reloads the first comment page.</param>
        /// <param name="sendingComment">Whether this action owns the composer sending indicator.</param>
        private async Task MutateSongSocialAsync(DiagnosticAction action, Func<ITrackSocialWorkspace, MusicTrack, CancellationToken, Task<Action>> mutation,
            bool refreshComments = false, bool sendingComment = false)
        {
            if (!CanLikeSong || _workspace is not ITrackSocialWorkspace social || SelectedTrack is not { } track)
            {
                return;
            }
            var scope = _songSocialScope;
            var version = _songSocialVersion;
            var token = SongSocialToken();
            var startedAt = Stopwatch.GetTimestamp();
            var outcome = DiagnosticResult.Canceled;
            RecordDiagnostic(DiagnosticArea.Social, action, DiagnosticResult.Started);
            _isSongSocialMutating = true;
            _isSongCommentSending = sendingComment;
            _songSocialStatus = string.Empty;
            NotifySongSocialBindings();
            try
            {
                var publish = await mutation(social, track, token);
                outcome = DiagnosticResult.Succeeded;
                if (OwnsSongSocialResult(scope, version))
                {
                    publish();
                    if (refreshComments)
                    {
                        var status = _songSocialStatus;
                        await LoadSongSocialAsync(false);
                        if (OwnsSongSocialResult(scope, version) && string.IsNullOrEmpty(_songSocialStatus))
                        {
                            _songSocialStatus = status;
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                outcome = DiagnosticResult.Failed;
                if (OwnsSongSocialResult(scope, version))
                {
                    ReportSongSocialError(exception);
                }
            }
            finally
            {
                RecordDiagnostic(DiagnosticArea.Social, action, outcome,
                    elapsedMilliseconds: (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                if (version == _songSocialVersion && scope == _songSocialScope)
                {
                    _isSongSocialMutating = false;
                    _isSongCommentSending = false;
                    RefreshSongSocialCommands();
                }
            }
        }

        /// <summary>Flattens finite source threads while retaining reply depth and deleted placeholders.</summary>
        private void PublishSongComments()
        {
            var existing = SongComments.ToDictionary(item => item.Id, StringComparer.Ordinal);
            var rows = new List<SongCommentItemViewModel>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var canVote = CanLikeSong;
            var canCompose = CanComposeSongComment;
            foreach (var comment in _songCommentThreads)
            {
                Append(comment, 0);
            }
            for (var index = 0; index < rows.Count; index++)
            {
                if (index == SongComments.Count)
                {
                    SongComments.Add(rows[index]);
                    continue;
                }
                if (ReferenceEquals(SongComments[index], rows[index]))
                {
                    continue;
                }
                var previous = SongComments.IndexOf(rows[index]);
                if (previous >= 0)
                {
                    SongComments.Move(previous, index);
                }
                else
                {
                    SongComments.Insert(index, rows[index]);
                }
            }
            while (SongComments.Count > rows.Count)
            {
                SongComments.RemoveAt(SongComments.Count - 1);
            }
            // A first-page refresh can omit a valid reply target from another page.
            if (_songReplyTarget is { } target && rows.Find(row => row.Id == target.Id) is { } refreshed)
            {
                _songReplyTarget = refreshed.IsDeleted ? null : refreshed;
            }
            void Append(TrackComment comment, int depth)
            {
                if (depth > 16 || !seen.Add(comment.Id))
                {
                    return;
                }
                if (existing.TryGetValue(comment.Id, out var row) && row.Depth == depth)
                {
                    row.ApplyComment(comment, canVote, canCompose);
                }
                else
                {
                    row = new SongCommentItemViewModel(this, comment, depth, canVote, canCompose);
                }
                rows.Add(row);
                foreach (var reply in comment.Replies)
                {
                    Append(reply, depth + 1);
                }
            }
        }

        /// <summary>Publishes source state and availability changes without rebuilding the main music library.</summary>
        private void NotifySongSocialBindings()
        {
            foreach (var name in new[] { nameof(IsSongSocialVisible), nameof(IsSongSocialPaneVisible), nameof(CanLikeSong), nameof(IsSongLiked), nameof(SongLikeText),
                nameof(SongCommentCountText), nameof(SongSocialAccountText), nameof(IsSongSocialLoading), nameof(IsSongCommentSending),
                nameof(CanPostSongComment), nameof(CanComposeSongComment), nameof(HasMoreSongComments), nameof(SongCommentDraft), nameof(ReplyingToText),
                nameof(HasSongReplyTarget), nameof(SongSocialStatus), nameof(HasSongSocialStatus) })
            {
                OnPropertyChanged(name);
            }
            foreach (var command in new[] { OpenExpandedSongDetailsCommand, CloseExpandedSongDetailsCommand, ShowSongCommentsCommand, ToggleSongLikeCommand,
                RefreshSongSocialCommand, LoadMoreSongCommentsCommand, PostSongCommentCommand, CancelSongReplyCommand })
            {
                command?.NotifyCanExecuteChanged();
            }
            var canVote = CanLikeSong;
            var canCompose = CanComposeSongComment;
            foreach (var comment in SongComments)
            {
                comment.RefreshAvailability(canVote, canCompose);
            }
        }

        /// <summary>Maps social request errors into the details pane without replacing player or library state.</summary>
        /// <param name="exception">The observed source failure.</param>
        private void ReportSongSocialError(Exception exception)
        {
            Diagnostics?.RecordFailure(exception);
            if (_isDisposing || exception is OperationCanceledException)
            {
                return;
            }
            _songSocialStatus = exception is BrowserVerificationRequiredException ? "接入点需要浏览器验证"
                : exception is TimeoutException ? "评论请求超时，点击刷新重试"
                : exception is HttpRequestException request ? request.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "请登录后重试",
                System.Net.HttpStatusCode.Forbidden => "当前账号无法执行此操作",
                System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.NotImplemented => "接入点暂未提供此功能",
                System.Net.HttpStatusCode.TooManyRequests => "操作太频繁，请稍后重试",
                _ => "暂时无法连接接入点，点击刷新重试"
            } : exception is InvalidOperationException ? exception.Message : "加载未完成，点击刷新重试";
            NotifySongSocialBindings();
        }

        /// <summary>Identifies one selected song and the source account used for its interaction requests.</summary>
        private sealed record SongSocialScope(string TrackId, string SourceId, string? EndpointId, string? ChartId, string? BaseUri,
            bool IsAvailable, bool LoggedIn, string? Username);
    }
}
