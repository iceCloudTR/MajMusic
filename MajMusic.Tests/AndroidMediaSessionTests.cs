#nullable enable

using MajMusic.Android.Services;
using MajMusic.Core.Models;
using MajMusic.Core.Playback;

namespace MajMusic.Tests
{
    /// <summary>Checks Android lock-screen publication independently of the native media session.</summary>
    internal static class AndroidMediaSessionTests
    {
        /// <summary>Exercises late metadata, seeks and Android's extrapolated clock.</summary>
        public static Task RunAsync()
        {
            var session = new MediaSessionPublication();
            var track = new MusicTrack { Id = "song", Title = "Title", Audio = new MediaResource() };
            var snapshot = new PlaybackSnapshot { State = PlaybackState.Paused, Track = track };
            TestAssert.Equal((true, true, true), session.Update(snapshot, 1000), "Initialize all system controls.");

            snapshot = snapshot with { Duration = TimeSpan.FromSeconds(180) };
            TestAssert.Equal((false, true, false), session.Update(snapshot, 2000), "Publish duration arriving while paused.");
            snapshot = snapshot with { Position = TimeSpan.FromMilliseconds(100) };
            TestAssert.Equal((true, false, false), session.Update(snapshot, 2100), "Publish even a short paused seek.");
            snapshot = snapshot with { Track = track with { Artist = "Artist" } };
            TestAssert.Equal((false, true, true), session.Update(snapshot, 2200), "Refresh the artist under the same track ID.");

            snapshot = snapshot with { State = PlaybackState.Playing };
            TestAssert.Equal((true, false, true), session.Update(snapshot, 2500), "Resume without publishing identical metadata.");
            snapshot = snapshot with { Position = TimeSpan.FromMilliseconds(350) };
            TestAssert.Equal((false, false, false), session.Update(snapshot, 2750), "An ordinary playing tick needs no publication.");
            snapshot = snapshot with { Position = TimeSpan.FromSeconds(45) };
            TestAssert.Equal((true, false, false), session.Update(snapshot, 3000), "Resynchronize the running clock after seeking.");
            return Task.CompletedTask;
        }
    }
}
