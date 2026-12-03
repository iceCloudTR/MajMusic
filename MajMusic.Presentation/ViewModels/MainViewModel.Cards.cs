#nullable enable

using MajMusic.Core.Models;
using MajMusic.Core.Playback;
using System.Collections;

namespace MajMusic.Presentation.ViewModels
{
    /// <summary>Maintains stable music-card instances independently of selected-song cover loading.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Shares bounded thumbnail requests among all card controls in this view.</summary>
        private CoverThumbnailCache? _cardCovers;
        /// <summary>Preserves one card for each currently browsed source-scoped music identity.</summary>
        private readonly Dictionary<(string Id, string Source, string? Endpoint), SongCardViewModel> _cards = new();
        /// <summary>Locates entries without constructing presentations for unvisited songs.</summary>
        private Dictionary<(string Id, string Source, string? Endpoint), int> _cardIndexes = new();
        /// <summary>Retains canceled checks belonging to cards removed from the query until they finish.</summary>
        private readonly List<Task> _retiredCardResources = new();

        /// <summary>Gets current music cards in the same order as the browsed music collection.</summary>
        public IReadOnlyList<SongCardViewModel> CardTracks => ActiveBrowsePage.CardTracks;
        /// <summary>Gets the number of materialized song presentations retained by the current catalog.</summary>
        public int MaterializedCardCount => _cards.Count;

        internal CoverThumbnailCache.Lease? AcquireReadyPlayerArtwork(MusicTrack track)
        {
            if (_isDisposing)
            {
                return null;
            }
            if (_cards.TryGetValue((track.Id, track.SourceId, track.EndpointId), out var card) && SamePreviewTrack(card.Track, track)
                && card.RetainArtwork() is { } ready)
            {
                return ready;
            }
            _cardCovers ??= new CoverThumbnailCache(_workspace, _lifetime.Token);
            var inspected = SamePreviewTrack(SelectedTrack, track) && _loadedCoverIdentity == GetCoverIdentity(SelectedTrack) ? Cover : null;
            return _cardCovers.AcquireReadyArtwork(track, inspected);
        }

        /// <summary>Shares the library's bounded thumbnail request with the visible player.</summary>
        /// <param name="track">The song or chart that owns the transport.</param>
        /// <param name="cancellationToken">Cancels this surface's interest when its owner changes.</param>
        /// <returns>A lease for the cover, or null when it is unavailable.</returns>
        internal Task<CoverThumbnailCache.Lease?> AcquirePlayerCoverAsync(MusicTrack track, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _isDisposing))
            {
                return Task.FromResult<CoverThumbnailCache.Lease?>(null);
            }

            _cardCovers ??= new CoverThumbnailCache(_workspace, _lifetime.Token);
            return _cardCovers.AcquireAsync(track, cancellationToken);
        }

        /// <summary>Reconciles the browsed entries in one binding update while reusing unchanged card instances.</summary>
        /// <param name="page">The page whose content was actually replaced.</param>
        /// <param name="snapshot">The prepared catalog and its background-built identity index.</param>
        /// <param name="preparedCovers">The first-screen artwork adopted before any row binding becomes visible.</param>
        private void RefreshCardTracks(HomeBrowsePage page, BrowseSnapshot snapshot, CoverThumbnailCache.PreloadBatch? preparedCovers)
        {
            _retiredCardResources.RemoveAll(task => task.IsCompletedSuccessfully);
            page.Snapshot = snapshot;
            page.CardTracks = new LazyCardList(snapshot.Tracks, track => MaterializeCard(page, snapshot, track));
            foreach (var (key, card) in _cards.ToArray())
            {
                if (snapshot.Indexes.TryGetValue(key, out var index))
                {
                    var track = snapshot.Tracks[index];
                    if (track != card.Track)
                    {
                        card.UpdateTrack(track);
                        ApplyCardPlayback(card, _playbackSnapshot);
                    }
                    RestoreCardDownloadProgress(card);
                }
                else if (!_browsePages.Any(candidate => candidate.Snapshot?.Indexes.ContainsKey(key) == true))
                {
                    _cards.Remove(key);
                    card.Dispose();
                    if (!card.ResourceCompletion.IsCompletedSuccessfully)
                    {
                        _retiredCardResources.Add(card.ResourceCompletion);
                    }
                }
            }

            UpdateResidentCoverPins();
            AdoptResidentCovers(page, preparedCovers);
            RefreshBrowseRows(page);
        }

        private void AdoptResidentCovers(HomeBrowsePage page, CoverThumbnailCache.PreloadBatch? covers)
        {
            if (covers is null)
            {
                return;
            }

            for (var index = 0; index < Math.Min(PreviewTrackLimit, page.CardTracks.Count); index++)
            {
                var card = page.CardTracks[index];
                card.RetainCoverWhileDetached = true;
                card.AdoptPreloadedCover(covers);
                card.ResumeCoverLoading();
            }
        }

        private void UpdateResidentCoverPins()
        {
            foreach (var (key, card) in _cards)
            {
                card.RetainCoverWhileDetached = _browsePages.Any(page => page.Snapshot?.Indexes.TryGetValue(key, out var index) == true
                    && index < PreviewTrackLimit);
            }
        }

        /// <summary>Finds the current row index without walking or materializing the entire catalog.</summary>
        /// <param name="card">The selected card, or null for no selection.</param>
        /// <returns>The zero-based catalog index, or minus one when the card is outside this query.</returns>
        public int GetBrowseCardIndex(SongCardViewModel? card)
        {
            return card is not null && _cardIndexes.TryGetValue((card.Track.Id, card.Track.SourceId, card.Track.EndpointId), out var index)
                ? index : -1;
        }

        /// <summary>Creates a presentation only when a visible row or explicit user action requests its song.</summary>
        /// <param name="page">The current owner of the lazy collection.</param>
        /// <param name="snapshot">The catalog that the requesting row captured.</param>
        /// <param name="track">The descriptor captured by the requesting catalog.</param>
        /// <returns>The current stable presentation, or an inert presentation for a retired catalog.</returns>
        private SongCardViewModel MaterializeCard(HomeBrowsePage page, BrowseSnapshot snapshot, MusicTrack track)
        {
            var key = (track.Id, track.SourceId, track.EndpointId);
            if (_cards.TryGetValue(key, out var existing))
            {
                return existing;
            }

            var current = ReferenceEquals(page.Snapshot, snapshot) && snapshot.Indexes.TryGetValue(key, out _);
            if (current)
            {
                track = page.Tracks[snapshot.Indexes[key]];
            }

            _cardCovers ??= new CoverThumbnailCache(_workspace, _lifetime.Token);
            var card = new SongCardViewModel(track, _cardCovers);
            if (!current || Volatile.Read(ref _isDisposing))
            {
                card.Dispose();
                return card;
            }

            RestoreCardDownloadProgress(card);
            card.IsSelected = SelectedTrack is { } selected && selected.Id == track.Id
                && selected.SourceId == track.SourceId && selected.EndpointId == track.EndpointId;
            ApplyCardPlayback(card, _playbackSnapshot);
            _cards.Add(key, card);
            return card;
        }

        /// <summary>Updates audio properties on an existing card without replacing its cover or resource ownership.</summary>
        /// <param name="updated">The metadata parsed for the matching source revision.</param>
        private void RefreshCardTrackMetadata(MusicTrack updated)
        {
            if (_cards.TryGetValue((updated.Id, updated.SourceId, updated.EndpointId), out var card)
                && card.Track.Revision == updated.Revision)
            {
                card.UpdateTrack(MergeRowMetadata(card.Track, updated));
            }
        }

        /// <summary>Moves the selection outline between the two affected cards without realizing other rows.</summary>
        /// <param name="previous">The song previously selected for inspection.</param>
        private void RefreshCardSelection(MusicTrack? previous)
        {
            var oldCard = FindMaterializedCard(previous);
            var newCard = FindMaterializedCard(SelectedTrack);
            if (oldCard is not null && oldCard != newCard)
            {
                oldCard.IsSelected = false;
            }
            if (newCard is not null)
            {
                newCard.IsSelected = true;
            }
        }

        /// <summary>Looks up a live card without materializing the corresponding virtualized row.</summary>
        /// <param name="track">The source-scoped song, if any.</param>
        /// <returns>The existing card, or null if it has not been created.</returns>
        private SongCardViewModel? FindMaterializedCard(MusicTrack? track)
        {
            return track is not null && _cards.TryGetValue((track.Id, track.SourceId, track.EndpointId), out var card) ? card : null;
        }

        /// <summary>Changes only the previous and current audio owners when playback moves.</summary>
        /// <param name="previous">The last published audio owner.</param>
        /// <param name="current">The new player snapshot.</param>
        private void RefreshCardPlayback(MusicTrack? previous, PlaybackSnapshot current)
        {
            var oldCard = FindMaterializedCard(previous);
            var newCard = FindMaterializedCard(current.Track);
            if (oldCard is not null && oldCard != newCard)
            {
                oldCard.SetPlaybackState(PlaybackState.Empty);
            }
            if (newCard is not null)
            {
                ApplyCardPlayback(newCard, current);
            }
        }

        /// <summary>Applies a transport state only to the matching source and revision.</summary>
        /// <param name="card">The already realized presentation.</param>
        /// <param name="current">The last published music player snapshot.</param>
        private static void ApplyCardPlayback(SongCardViewModel card, PlaybackSnapshot current)
        {
            card.SetPlaybackState(SamePreviewTrack(card.Track, current.Track) ? current.State : PlaybackState.Empty);
        }

        /// <summary>Cancels thumbnail requests and waits for their media access before releasing decoded resources.</summary>
        /// <returns>A task representing completed thumbnail cleanup.</returns>
        private async Task DisposeCardsAsync()
        {
            DisposeBrowsePreviews();
            var resources = new List<Task>(_retiredCardResources);
            foreach (var card in _cards.Values)
            {
                card.Dispose();
                resources.Add(card.ResourceCompletion);
            }

            _cards.Clear();
            _cardIndexes.Clear();
            foreach (var page in _browsePages)
            {
                page.Snapshot = null;
                page.Target = null;
                page.CardTracks = [];
                page.MutableRows.Clear();
                page.Tracks.Clear();
            }
            await Task.WhenAll(resources);
            _retiredCardResources.Clear();
            if (_cardCovers is not null)
            {
                await _cardCovers.DisposeAsync();
            }
        }

        /// <summary>Retains the prepared immutable catalog and its source-scoped identity lookup.</summary>
        /// <param name="Tracks">The next complete catalog in display order.</param>
        /// <param name="Indexes">The index prepared away from the presentation thread.</param>
        internal sealed record BrowseSnapshot(MusicTrack[] Tracks, Dictionary<(string, string, string?), int> Indexes);

        /// <summary>Defers song presentations until a visible row requests a specific catalog entry.</summary>
        private sealed class LazyCardList : IReadOnlyList<SongCardViewModel>
        {
            /// <summary>Retains the catalog descriptors for this query.</summary>
            private readonly MusicTrack[] _tracks;
            /// <summary>Creates or reuses a presentation on first indexed access.</summary>
            private readonly Func<MusicTrack, SongCardViewModel> _factory;
            /// <summary>Retains presentations already requested from this query.</summary>
            private readonly SongCardViewModel?[] _materialized;

            /// <summary>Creates a catalog without constructing its song presentations.</summary>
            /// <param name="tracks">The immutable ordered descriptors.</param>
            /// <param name="factory">The owner that supplies stable song presentations.</param>
            public LazyCardList(MusicTrack[] tracks, Func<MusicTrack, SongCardViewModel> factory)
            {
                _tracks = tracks;
                _factory = factory;
                _materialized = new SongCardViewModel?[tracks.Length];
            }

            /// <summary>Gets the number of descriptors without materializing them.</summary>
            public int Count => _tracks.Length;
            /// <summary>Gets one descriptor without constructing a song presentation.</summary>
            /// <param name="index">The zero-based catalog position.</param>
            /// <returns>The captured descriptor at that position.</returns>
            public MusicTrack DescriptorAt(int index)
            {
                return _tracks[index];
            }
            /// <summary>Gets the requested presentation, materializing only this song when needed.</summary>
            /// <param name="index">The zero-based catalog position.</param>
            /// <returns>The stable presentation at that position.</returns>
            public SongCardViewModel this[int index] => _materialized[index] ??= _factory(_tracks[index]);

            /// <summary>Enumerates explicitly requested presentations in catalog order.</summary>
            /// <returns>The lazy presentation enumerator.</returns>
            public IEnumerator<SongCardViewModel> GetEnumerator()
            {
                for (var index = 0; index < Count; index++)
                {
                    yield return this[index];
                }
            }

            /// <inheritdoc />
            IEnumerator IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }

        /// <summary>Exposes one lightweight virtual row without enumerating its song presentations during grouping.</summary>
        private sealed class CardSlice : IReadOnlyList<SongCardViewModel>
        {
            /// <summary>Retains the catalog behind this row.</summary>
            private IReadOnlyList<SongCardViewModel> _source;
            /// <summary>Identifies the first descriptor in the catalog.</summary>
            private int _start;

            /// <summary>Creates an indexed row segment without touching its presentations.</summary>
            /// <param name="source">The lazy catalog.</param>
            /// <param name="start">The first catalog position.</param>
            /// <param name="count">The number of entries in this row.</param>
            public CardSlice(IReadOnlyList<SongCardViewModel> source, int start, int count)
            {
                _source = source;
                _start = start;
                Count = count;
            }

            /// <summary>Gets the number of entries in the row.</summary>
            public int Count { get; }
            /// <summary>Gets a presentation only when the row is realized or explicitly inspected.</summary>
            /// <param name="index">The position within this row.</param>
            /// <returns>The requested song presentation.</returns>
            public SongCardViewModel this[int index] => index >= 0 && index < Count
                ? _source[_start + index] : throw new ArgumentOutOfRangeException(nameof(index));

            /// <summary>Compares immutable descriptors while retaining already realized continuation rows.</summary>
            /// <param name="source">The new lazy catalog.</param>
            /// <param name="start">The corresponding new catalog position.</param>
            /// <param name="count">The corresponding new row length.</param>
            /// <returns>Whether the descriptors match without materializing either row.</returns>
            public bool Matches(IReadOnlyList<SongCardViewModel> source, int start, int count)
            {
                if (count != Count || _source is not LazyCardList previous || source is not LazyCardList next)
                {
                    return false;
                }

                for (var index = 0; index < Count; index++)
                {
                    if (previous.DescriptorAt(_start + index) != next.DescriptorAt(start + index))
                    {
                        return false;
                    }
                }

                return true;
            }

            /// <summary>Retains the current catalog after an unchanged row is reused instead of keeping an obsolete full catalog alive.</summary>
            /// <param name="source">The current lazy catalog whose matching descriptors were checked.</param>
            /// <param name="start">The matching first descriptor in that catalog.</param>
            public void Rebind(IReadOnlyList<SongCardViewModel> source, int start)
            {
                _source = source;
                _start = start;
            }

            /// <summary>Enumerates the presentations requested by this realized row.</summary>
            /// <returns>The row's lazy enumerator.</returns>
            public IEnumerator<SongCardViewModel> GetEnumerator()
            {
                for (var index = 0; index < Count; index++)
                {
                    yield return this[index];
                }
            }

            /// <inheritdoc />
            IEnumerator IEnumerable.GetEnumerator()
            {
                return GetEnumerator();
            }
        }
    }
}
