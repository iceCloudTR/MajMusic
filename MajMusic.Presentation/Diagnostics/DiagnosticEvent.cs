#nullable enable

namespace MajMusic.Presentation.Diagnostics
{
    /// <summary>Identifies the application subsystem that produced an event.</summary>
    public enum DiagnosticArea
    {
        /// <summary>Application lifecycle and host services.</summary>
        Application,
        /// <summary>Changes to pages, tabs and panels.</summary>
        Navigation,
        /// <summary>HTTP transport activity.</summary>
        Network,
        /// <summary>Accounts, sessions and endpoints.</summary>
        Account,
        /// <summary>Catalog, search and local directories.</summary>
        Library,
        /// <summary>Playlists, collections and favorites.</summary>
        Playlist,
        /// <summary>Music transport activity.</summary>
        Playback,
        /// <summary>Audio downloads and track exports.</summary>
        Download,
        /// <summary>Application preferences and storage maintenance.</summary>
        Settings,
        /// <summary>Chart preview and editing.</summary>
        Chart,
        /// <summary>Comments and votes.</summary>
        Social
    }

    /// <summary>Identifies operations without passing text from users, files or servers to the log.</summary>
    public enum DiagnosticAction
    {
        /// <summary>Initialize the application.</summary>
        Initialize,
        /// <summary>Share the diagnostic log.</summary>
        ShareLog,
        /// <summary>Bring the app to the foreground.</summary>
        Foreground,
        /// <summary>Move the app to the background.</summary>
        Background,
        /// <summary>Switch a primary navigation section.</summary>
        ChangeSection,
        /// <summary>Switch a home browsing tab.</summary>
        ChangeBrowseMode,
        /// <summary>Navigate to another results page.</summary>
        ChangePage,
        /// <summary>Search the music catalog.</summary>
        Search,
        /// <summary>Open or close the search panel.</summary>
        SearchPanel,
        /// <summary>Load the music library.</summary>
        LoadLibrary,
        /// <summary>Load recommendations.</summary>
        LoadRecommendations,
        /// <summary>Synchronize the catalog.</summary>
        Synchronize,
        /// <summary>Scan a local music directory.</summary>
        ScanDirectory,
        /// <summary>Add and index a local music directory.</summary>
        ImportDirectory,
        /// <summary>Refresh available playlists.</summary>
        RefreshPlaylists,
        /// <summary>Create a playlist.</summary>
        CreatePlaylist,
        /// <summary>Delete a playlist.</summary>
        DeletePlaylist,
        /// <summary>Remove a track from a playlist.</summary>
        RemoveFromPlaylist,
        /// <summary>Add a track to a playlist.</summary>
        AddToPlaylist,
        /// <summary>Open a playlist.</summary>
        OpenPlaylist,
        /// <summary>Rename a playlist.</summary>
        RenamePlaylist,
        /// <summary>Change whether a track is a favorite.</summary>
        ToggleFavorite,
        /// <summary>Synchronize online collections.</summary>
        SynchronizeCollections,
        /// <summary>Sign in with a user action.</summary>
        Login,
        /// <summary>Sign in with a saved profile.</summary>
        AutomaticLogin,
        /// <summary>Sign out of an account.</summary>
        Logout,
        /// <summary>Invalidate an expired account session.</summary>
        ExpireSession,
        /// <summary>Change the active account.</summary>
        ChangeAccount,
        /// <summary>Save an account profile.</summary>
        SaveAccount,
        /// <summary>Remove an account profile.</summary>
        RemoveAccount,
        /// <summary>Change the active endpoint.</summary>
        ChangeEndpoint,
        /// <summary>Save an endpoint profile.</summary>
        SaveEndpoint,
        /// <summary>Remove an endpoint profile.</summary>
        RemoveEndpoint,
        /// <summary>Enable or disable online features.</summary>
        OnlineState,
        /// <summary>Send a request with no specific route classification.</summary>
        HttpRequest,
        /// <summary>Request authentication.</summary>
        HttpLogin,
        /// <summary>Request account data.</summary>
        HttpAccount,
        /// <summary>Request a chart.</summary>
        HttpChart,
        /// <summary>Request a page of comments.</summary>
        HttpCommentList,
        /// <summary>Request an audio track.</summary>
        HttpAudio,
        /// <summary>Request cover art.</summary>
        HttpCover,
        /// <summary>Request a background video.</summary>
        HttpVideo,
        /// <summary>Request an online collection.</summary>
        HttpCollections,
        /// <summary>Request catalog or search results.</summary>
        HttpCatalog,
        /// <summary>Request release details.</summary>
        HttpUpdate,
        /// <summary>Observe a music playback state change.</summary>
        PlaybackState,
        /// <summary>Start or resume preview playback.</summary>
        Play,
        /// <summary>Pause preview playback.</summary>
        Pause,
        /// <summary>Seek during playback.</summary>
        Seek,
        /// <summary>Stop preview playback.</summary>
        Stop,
        /// <summary>Download an audio track.</summary>
        DownloadAudio,
        /// <summary>Export a track package.</summary>
        ExportTrack,
        /// <summary>Clear local downloaded media.</summary>
        ClearCache,
        /// <summary>Save application settings.</summary>
        SaveSettings,
        /// <summary>Check for an application update.</summary>
        CheckUpdate,
        /// <summary>Change the theme preference.</summary>
        ChangeAppearance,
        /// <summary>Change the surface treatment.</summary>
        ChangeMaterial,
        /// <summary>Change the catalog card layout.</summary>
        ChangeCardLayout,
        /// <summary>Change the preferred search sources.</summary>
        ChangeSearchPriority,
        /// <summary>Save media storage preferences.</summary>
        SaveMediaStorage,
        /// <summary>Request platform file access.</summary>
        RequestFileAccess,
        /// <summary>Refresh available audio devices.</summary>
        RefreshAudioDevices,
        /// <summary>Open the chart preview.</summary>
        OpenPreview,
        /// <summary>Close the chart preview.</summary>
        ClosePreview,
        /// <summary>Load available chart difficulties.</summary>
        LoadDifficulties,
        /// <summary>Switch the preview difficulty.</summary>
        ChangeDifficulty,
        /// <summary>Enter or exit the chart editor.</summary>
        EditChart,
        /// <summary>Save a chart to local storage.</summary>
        SaveChart,
        /// <summary>Create a new chart draft.</summary>
        CreateChart,
        /// <summary>Apply a chart draft to the live preview.</summary>
        ApplyChartDraft,
        /// <summary>Enter or exit the fullscreen preview.</summary>
        ChartFullscreen,
        /// <summary>Resolve a preview background video.</summary>
        LoadPreviewVideo,
        /// <summary>Load comments.</summary>
        LoadComments,
        /// <summary>Submit a comment.</summary>
        PostComment,
        /// <summary>Delete a comment.</summary>
        DeleteComment,
        /// <summary>Change the vote for a chart.</summary>
        LikeSong,
        /// <summary>Change the vote for a comment.</summary>
        LikeComment,
        /// <summary>Request engagement counts and the active vote for a chart.</summary>
        HttpInteractionSummary,
        /// <summary>Request a single comment and its replies.</summary>
        HttpCommentDetail,
        /// <summary>Create or remove a comment through the source.</summary>
        HttpCommentMutation,
        /// <summary>Submit a chart or comment vote.</summary>
        HttpVote
    }

    /// <summary>Describes the observed outcome of a diagnostic event.</summary>
    public enum DiagnosticResult
    {
        /// <summary>The operation started.</summary>
        Started,
        /// <summary>The operation completed successfully.</summary>
        Succeeded,
        /// <summary>The operation encountered an error.</summary>
        Failed,
        /// <summary>The operation was canceled.</summary>
        Canceled,
        /// <summary>A state or selection changed.</summary>
        Changed,
        /// <summary>The HTTP endpoint requested a redirect.</summary>
        Redirected,
        /// <summary>A read is being attempted again after a transient transport failure.</summary>
        Retrying
    }
}
