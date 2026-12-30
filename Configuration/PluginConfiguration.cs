using MediaBrowser.Model.Plugins;

namespace PhoenicxTorBox.Configuration;

/// <summary>
/// Settings shown on the plugin page in the Jellyfin dashboard.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the TorBox API key (torbox.app → Settings → API).</summary>
    public string TorBoxApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the address apps use to reach this server (e.g. https://jellyfin.example.com).
    /// Empty = automatic: the address each app used to connect.
    /// </summary>
    public string PublicServerUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the folder the .strm files are written to. Empty = the default folder,
    /// "torvia" next to Jellyfin's data folder (shown on the plugin page).
    /// </summary>
    public string LibraryPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how often TorBox is synced, in minutes. 0 = only at startup and with "Sync now".
    /// </summary>
    public int SyncIntervalMinutes { get; set; } = 180;

    /// <summary>
    /// Gets or sets a value indicating whether each viewer is sent to the TorBox server closest to
    /// them (their address is passed to TorBox when the link is made).
    /// </summary>
    public bool NearestServerPerViewer { get; set; } = true;

    /// <summary>
    /// Gets or sets your time zone (e.g. Asia/Kolkata), for "today" (Search daily limit) and the
    /// monthly bandwidth counter. Empty = the server's clock (often UTC in Docker).
    /// </summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether usenet downloads are included.</summary>
    public bool IncludeUsenet { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether web downloads are included.</summary>
    public bool IncludeWebDownloads { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether clients are told to play the TorBox link themselves
    /// (video goes TorBox → client). Off = Jellyfin decides as for any other .strm file.
    /// </summary>
    public bool DirectToClients { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a file the app can't play itself (by Jellyfin's
    /// own check of the app's abilities) is left to Jellyfin to convert, instead of being sent
    /// straight to the app anyway. Converted video goes through the server.
    /// </summary>
    public bool ConvertWhenNeeded { get; set; } = true;

    /// <summary>Gets or sets the settings version, used to carry old installs over unchanged.</summary>
    public int ConfigVersion { get; set; }

    /// <summary>
    /// Gets or sets when "label every new movie" began. Movies added with Search &amp; Add after this
    /// get the version details in their file name even as a single file; older ones keep their name.
    /// </summary>
    public DateTime? LabelAddsSinceUtc { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether tagged TorBox downloads go into a folder per tag
    /// (Tags/&lt;tag&gt;), so each tag can be its own library. Untagged ones stay in Movies / Shows.
    /// </summary>
    public bool FoldersByTag { get; set; } = true;

    /// <summary>
    /// Gets or sets name fixes, one per line: <c>text in the TorBox name = Title (Year)</c>.
    /// A file whose TorBox name or file name contains the text gets that title.
    /// </summary>
    public string NameFixes { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the secret used to sign play links, so nobody can guess a link to your files.
    /// Created on first start.
    /// </summary>
    public string SigningSecret { get; set; } = string.Empty;

    // ---------------- Torvia Search (second tab) ----------------

    /// <summary>Gets or sets the TMDB API key (v3 key or v4 read access token) for Torvia Search.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the Torrentio address (may include provider options).</summary>
    public string TorrentioUrl { get; set; } = "https://torrentio.strem.fun";

    /// <summary>
    /// Gets or sets a second Torrentio-style address, searched at the same time as the first
    /// (for example one set up for other languages). Empty = only the first is used.
    /// </summary>
    public string TorrentioUrl2 { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether push notifications are sent to PHOENIXA.</summary>
    public bool PushEnabled { get; set; }

    /// <summary>Gets or sets a value indicating whether users also hear when a movie or series is removed.</summary>
    public bool PushRemovals { get; set; } = true;

    /// <summary>Gets or sets the Firebase project id (from google-services.json).</summary>
    public string PushProjectId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Firebase app id of PHOENIXA (from google-services.json).</summary>
    public string PushAppId { get; set; } = string.Empty;

    /// <summary>Gets or sets the Firebase API key of PHOENIXA (from google-services.json; not secret).</summary>
    public string PushApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the Firebase sender id (project number).</summary>
    public string PushSenderId { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether every signed-in user may use Search &amp; Add.</summary>
    public bool AllowAllUsers { get; set; }

    /// <summary>Gets or sets the ids of the users who may use Search &amp; Add (admins always may).</summary>
    public string[] AllowedUserIds { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the tags users can pick when adding, comma separated.</summary>
    public string Tags { get; set; } = "movies,tv-shows";

    /// <summary>Gets or sets the default tag for movies added with Search &amp; Add.</summary>
    public string MovieTag { get; set; } = "movies";

    /// <summary>Gets or sets the default tag for TV shows added with Search &amp; Add.</summary>
    public string TvTag { get; set; } = "tv-shows";

    /// <summary>Gets or sets how many titles one non-admin user may add per day (0 = no limit).</summary>
    public int DailyLimitPerUser { get; set; } = 10;

    /// <summary>Gets or sets a value indicating whether CAM/TS releases are shown (always sorted last).</summary>
    public bool ShowCam { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the add result includes a direct TorBox stream link.</summary>
    public bool ReturnStreamLink { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether allowed users may add their own magnet link or
    /// .torrent file (admins always can). Unlike the search, this can start a download on TorBox.
    /// </summary>
    public bool AllowOwnTorrents { get; set; } = true;

    // ---------------- Missing details (first tab), for every movie and TV library ----------------

    /// <summary>Gets or sets a value indicating whether missing trailers are looked up on TMDB.</summary>
    public bool FillTrailers { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether missing posters are filled in from TMDB.</summary>
    public bool FillPosters { get; set; }

    /// <summary>Gets or sets a value indicating whether missing backdrops are filled in from TMDB.</summary>
    public bool FillBackdrops { get; set; }

    /// <summary>Gets or sets a value indicating whether missing logos are filled in from TMDB.</summary>
    public bool FillLogos { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Indian titles get the best rated picture in any
    /// language (of the kinds of pictures switched on above), also in place of Jellyfin's choice.
    /// </summary>
    public bool FillBestRated { get; set; } = true;

    // ---------------- Live TV (fourth tab) ----------------

    /// <summary>Gets or sets the IPTV playlists, in slot order. Only the first 5 are used.</summary>
    public LivePlaylist[] LivePlaylists { get; set; } = Array.Empty<LivePlaylist>();

    /// <summary>Gets or sets a value indicating whether every signed-in user gets the playlists.</summary>
    public bool LiveAllowAllUsers { get; set; }

    /// <summary>Gets or sets the ids of the users who get the playlists (admins must be chosen too).</summary>
    public string[] LiveAllowedUserIds { get; set; } = Array.Empty<string>();
}
