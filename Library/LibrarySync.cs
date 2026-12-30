using System.Text;
using System.Text.Json;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;
using PhoenicxTorBox.TorBox;

namespace PhoenicxTorBox.Library;

/// <summary>Result of the last sync, shown on the plugin page.</summary>
public sealed class SyncStatus
{
    /// <summary>Gets or sets when the sync finished (UTC).</summary>
    public DateTime? FinishedUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether it worked.</summary>
    public bool Ok { get; set; }

    /// <summary>Gets or sets a short message.</summary>
    public string Message { get; set; } = "Not synced yet.";

    /// <summary>Gets or sets the number of movies.</summary>
    public int Movies { get; set; }

    /// <summary>Gets or sets the number of series.</summary>
    public int Shows { get; set; }

    /// <summary>Gets or sets the number of episodes.</summary>
    public int Episodes { get; set; }

    /// <summary>Gets or sets files added this run.</summary>
    public int Added { get; set; }

    /// <summary>Gets or sets files removed this run.</summary>
    public int Removed { get; set; }

    /// <summary>Gets or sets the file count at which a big removal was held back (checked again next sync).</summary>
    public int? HeldBackAt { get; set; }

    /// <summary>Gets or sets when that big removal was first seen (UTC).</summary>
    public DateTime? HeldBackSinceUtc { get; set; }

    /// <summary>Gets or sets an extra note for the plugin page.</summary>
    public string? Note { get; set; }

    /// <summary>Gets or sets the number of subtitle files in the library.</summary>
    public int Subtitles { get; set; }

    /// <summary>Gets or sets subtitle files downloaded this run.</summary>
    public int SubtitlesAdded { get; set; }

    /// <summary>Gets or sets how many Jellyfin library folders are Torvia's.</summary>
    public int LibrariesScanned { get; set; }

    /// <summary>Gets or sets how many movie titles were cleaned up this run.</summary>
    public int TitlesFixed { get; set; }

    /// <summary>Gets or sets the tag folders made in this run.</summary>
    public List<TagFolder> Tags { get; set; } = new();

    /// <summary>Gets or sets names that could not be read (skipped).</summary>
    public List<string> Skipped { get; set; } = new();
}

/// <summary>One folder made for a TorBox tag.</summary>
public sealed class TagFolder
{
    /// <summary>Gets or sets the tag.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>Gets or sets the folder to add as a library.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets how many movies / series it holds.</summary>
    public int Titles { get; set; }
}

/// <summary>Turns the TorBox account into folders of .strm files for Jellyfin.</summary>
public sealed class LibrarySync
{
    private static readonly char[] Invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    private readonly TorBoxClient _torbox;
    private readonly IServerApplicationHost _host;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _monitor;
    private readonly ILogger<LibrarySync> _log;
    private readonly TorviaSearch.Services.AddStore _adds;
    private readonly MediaProbe _probe;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SyncStatus? _status;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibrarySync"/> class.
    /// </summary>
    public LibrarySync(
        TorBoxClient torbox,
        IServerApplicationHost host,
        ILibraryManager libraryManager,
        ILibraryMonitor monitor,
        TorviaSearch.Services.AddStore adds,
        MediaProbe probe,
        ILogger<LibrarySync> log)
    {
        _adds = adds;
        _probe = probe;
        _libraryManager = libraryManager;
        _monitor = monitor;
        _host = host;
        _torbox = torbox;
        _log = log;
    }

    /// <summary>Gets the last result.</summary>
    public SyncStatus Status => _status ??= LoadStatus();

    private static string StatusFile => Path.Combine(Plugin.Instance!.LibraryRoot, ".phoenicx-torbox-status.json");

    /// <summary>Reads TorBox and updates the .strm folders.</summary>
    public async Task<SyncStatus> RunAsync(IProgress<double>? progress, CancellationToken ct, Action? started = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            started?.Invoke();
            var status = await RunCoreAsync(progress, ct).ConfigureAwait(false);
            _status = status;
            SaveStatus(status);
            return status;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogError(ex, "Torvia: sync failed");

            // The library itself is unchanged: keep showing what is in it, and keep the clock of a
            // big removal that is being held back.
            var before = Status;
            var failed = new SyncStatus
            {
                FinishedUtc = DateTime.UtcNow,
                Ok = false,
                Message = ex.Message,
                Movies = before.Movies,
                Shows = before.Shows,
                Episodes = before.Episodes,
                Subtitles = before.Subtitles,
                Tags = before.Tags,
                HeldBackAt = before.HeldBackAt,
                HeldBackSinceUtc = before.HeldBackSinceUtc,
            };
            _status = failed;
            SaveStatus(failed);
            return failed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Moves the library from inside Jellyfin's data folder (/config/data/phoenicx-torbox) to
    /// /config/torvia and points the Jellyfin libraries at the new place. Jellyfin 12 stores paths
    /// inside its data folder in a short form and then fails to link the versions of a movie kept
    /// there, so the extra versions disappear. Runs once, only for the default folder.
    /// </summary>
    public async Task<bool> MoveOutOfDataFolderAsync(CancellationToken ct)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !string.IsNullOrWhiteSpace(plugin.Configuration.LibraryPath))
        {
            return false;
        }

        var from = plugin.OldDefaultRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var to = plugin.NewDefaultRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(from)
            || to.StartsWith(plugin.DataPath, StringComparison.OrdinalIgnoreCase)
            || (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any()))
        {
            return false;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _log.LogInformation("Torvia: moving the library from {From} to {To}", from, to);
            PhoenicxTorBox.Push.PushNotifier.PausedUntilUtc = DateTime.UtcNow.AddMinutes(30);
            if (Directory.Exists(to))
            {
                Directory.Delete(to);
            }

            try
            {
                Directory.Move(from, to);
            }
            catch (IOException)
            {
                // Another disk: copy, then remove the old folder.
                CopyTree(from, to);
                Directory.Delete(from, true);
            }

            // The saved sync result lists the tag folders by their full path: show the new place.
            _status = LoadStatus();
            foreach (var tag in _status.Tags)
            {
                if (tag.Path.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                {
                    tag.Path = to + tag.Path[from.Length..];
                }
            }

            SaveStatus(_status);

            // Point every Jellyfin library folder that was inside the old place at the new one.
            static bool Inside(string path, string root) =>
                path.Equals(root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            var changed = 0;
            foreach (var folder in _libraryManager.GetVirtualFolders())
            {
                foreach (var loc in folder.Locations ?? Array.Empty<string>())
                {
                    var old = loc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!Inside(old, from))
                    {
                        continue;
                    }

                    var moved = to + old[from.Length..];
                    try
                    {
                        Directory.CreateDirectory(moved);
                        _libraryManager.AddMediaPath(folder.Name, new MediaPathInfo(moved));
                        _libraryManager.RemoveMediaPath(folder.Name, loc);
                        changed++;
                        _log.LogInformation("Torvia: library {Name} now uses {Path}", folder.Name, moved);
                    }
                    catch (Exception ex)
                    {
                        _log.LogError(ex, "Torvia: could not change library {Name} from {Old} to {New}; change it by hand", folder.Name, loc, moved);
                    }
                }
            }

            if (changed > 0)
            {
                _libraryManager.QueueLibraryScan();
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Torvia: moving the library failed; it stays at {From}", from);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
        }
    }

    private async Task<SyncStatus> RunCoreAsync(IProgress<double>? progress, CancellationToken ct)
    {
        var plugin = Plugin.Instance ?? throw new InvalidOperationException("Plugin not loaded.");
        var cfg = plugin.Configuration;
        progress?.Report(2);
        var (all, unread) = await _torbox.GetAllVideoFilesAsync(cfg.IncludeUsenet, cfg.IncludeWebDownloads, ct).ConfigureAwait(false);
        progress?.Report(40);
        var files = all.Where(f => !f.IsSubtitle).ToList();
        var subtitleOwner = MatchSubtitles(all.Where(f => f.IsSubtitle).ToList(), files);
        var desiredSubs = new Dictionary<string, TorBoxFile>(PathComparer);

        // Puts a video's subtitle files next to its .strm, named the way Jellyfin reads them:
        // "Leo (2023).en.srt", "Leo (2023).ta.forced.srt".
        void AddSubtitles(string strmPath, TorBoxFile video)
        {
            if (!subtitleOwner.TryGetValue(video, out var subs))
            {
                return;
            }

            var stem = strmPath[..^".strm".Length];
            var videoStem = Path.GetFileNameWithoutExtension(video.FileName);
            foreach (var sub in subs)
            {
                var (lang, kind) = SubtitleNames.Read(sub.FileName, videoStem);
                var name = stem + (lang is null ? string.Empty : "." + lang) + (kind is null ? string.Empty : "." + kind);
                var ext = Path.GetExtension(sub.FileName).ToLowerInvariant();
                var path = name + ext;
                for (var n = 2; desiredSubs.ContainsKey(path); n++)
                {
                    path = $"{name}.{n}{ext}";
                }

                desiredSubs[path] = sub;
            }
        }

        var fixes = ParseFixes(cfg.NameFixes);
        var status = new SyncStatus();
        var movies = new List<(ParsedName P, TorBoxFile F)>();
        var episodes = new List<(ParsedName P, TorBoxFile F)>();

        foreach (var f in files)
        {
            ParsedName p;
            try
            {
                p = NameParser.ParseFile(f.FileName, f.FullPath, f.ItemName);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                // Digits of another script in the name: one odd name must not stop the sync.
                p = new ParsedName(string.Empty);
            }

            foreach (var (text, title, year) in fixes)
            {
                if (f.ItemName.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || f.FullPath.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || f.FileName.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    p = p with { Title = title, Year = year ?? p.Year };
                    break;
                }
            }

            if (p.Title.Length < 1 || NameParser.Normalize(p.Title).Length == 0)
            {
                if (status.Skipped.Count < 50)
                {
                    status.Skipped.Add(f.FullPath.Length > 0 ? f.FullPath : f.FileName);
                }

                continue;
            }

            (p.IsEpisode ? episodes : movies).Add((p, f));
        }

        var desired = new Dictionary<string, string>(PathComparer);
        // The .strm files point at this server's own local address, so Jellyfin itself (reading
        // media info, Docker on Oracle) never needs to go out to the internet and back in.
        // Apps never see it: the filter swaps in a TorBox link or the public address.
        var url = LocalUrl();

        // One spelling per tag ("Cinema" and "cinema" are the same folder). A folder that is already
        // in use keeps its spelling, whatever order TorBox lists the downloads in.
        var tagNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(plugin.TagsPath))
        {
            foreach (var dir in Directory.EnumerateDirectories(plugin.TagsPath)
                         .Where(d => Directory.EnumerateFiles(d, "*.strm", SearchOption.AllDirectories).Any())
                         .Order(StringComparer.Ordinal))
            {
                tagNames.TryAdd(Path.GetFileName(dir), Path.GetFileName(dir));
            }
        }

        foreach (var t in files.SelectMany(f => f.Tags))
        {
            var safe = Safe(t);
            if (safe.Length > 0)
            {
                tagNames.TryAdd(safe, safe);
            }
        }

        // A movie found once with and once without a year: use the year when only one is known.
        var yearsByTitle = movies
            .Where(m => m.P.Year is not null)
            .GroupBy(m => NameParser.Normalize(m.P.Title))
            .ToDictionary(g => g.Key, g => g.Select(m => m.P.Year!.Value).Distinct().ToList());
        for (var i = 0; i < movies.Count; i++)
        {
            var (p, f) = movies[i];
            if (p.Year is null && yearsByTitle.TryGetValue(NameParser.Normalize(p.Title), out var ys) && ys.Count == 1)
            {
                movies[i] = (p with { Year = ys[0] }, f);
            }
        }

        // Each file goes into its tag folders (Tags/<tag>), or Movies / Shows when it has no tag.
        string[] BucketsOf(TorBoxFile f) =>
            cfg.FoldersByTag && f.Tags.Count > 0
                ? f.Tags.Select(Safe).Where(t => t.Length > 0).Select(t => tagNames[t]).Distinct(StringComparer.Ordinal).DefaultIfEmpty(string.Empty).ToArray()
                : [string.Empty];

        // TMDB ids known from Search & Add (torrent id → id), so Jellyfin doesn't have to guess
        // the title: new folders get "[tmdbid-…]" in their name.
        var movieIds = new Dictionary<long, int>();
        var showIds = new Dictionary<long, int>();
        foreach (var r in _adds.All().Where(r => r.TmdbId > 0 && r.TorrentId > 0))
        {
            (r.Type == "tv" ? showIds : movieIds).TryAdd(r.TorrentId, r.TmdbId);
        }

        int? IdOf(TorBoxFile f, Dictionary<long, int> ids) =>
            f.Source == PhoenicxTorBox.TorBox.SourceType.Torrent && ids.TryGetValue(f.ItemId, out var id) ? id : null;

        // Movies added by magnet link or .torrent file: their names often say little, so the files
        // themselves are read with ffprobe (once each) and every one of them is named with what it
        // is, even a single file ("Name (Year) - 1080p 10bit HEVC Mal"). A second copy added later
        // then sits next to it without renaming anything.
        var ownTorrents = _adds.All()
            .Where(r => r.TorrentId > 0 && (r.Label == "Magnet link" || r.Label == "Torrent file"))
            .Select(r => r.TorrentId)
            .ToHashSet();
        bool IsOwn(TorBoxFile f) => f.Source == PhoenicxTorBox.TorBox.SourceType.Torrent && ownTorrents.Contains(f.ItemId);

        // Movies added with Search & Add from 2.0.0.2 on are also named with their details from the
        // first add, even a single file (taken from the release name). Earlier adds keep their names.
        var labelSince = cfg.LabelAddsSinceUtc ?? DateTime.MaxValue;
        var newSearchAdds = _adds.All()
            .Where(r => r.TorrentId > 0 && r.Type != "tv" && !r.AlreadyInTorBox && (r.When.Kind == DateTimeKind.Local ? r.When.ToUniversalTime() : r.When) >= labelSince)
            .Select(r => r.TorrentId)
            .ToHashSet();
        bool AlwaysLabel(TorBoxFile f) => IsOwn(f) || (f.Source == PhoenicxTorBox.TorBox.SourceType.Torrent && newSearchAdds.Contains(f.ItemId));
        var ownMovies = movies
            .Where(m => IsOwn(m.F))
            .GroupBy(m => m.F.ItemId)
            .Select(g => g.OrderByDescending(x => x.F.Size).First().F)
            .ToList();
        try
        {
            await _probe.ProbeMissingAsync(ownMovies, ownMovies.Select(MediaProbe.KeyOf).ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Torvia: reading video details failed");
        }

        string LabelOf(TorBoxFile f) => VersionLabel(f, IsOwn(f) ? _probe.Get(f) : null);

        var tagCounts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var movieKeys = new HashSet<string>(StringComparer.Ordinal);
        var showKeys = new HashSet<string>(StringComparer.Ordinal);
        var episodeKeys = new HashSet<string>(StringComparer.Ordinal);

        // ---- Movies: one folder per title + year; several files = versions.
        foreach (var group in movies
                     .SelectMany(m => BucketsOf(m.F).Select(b => (Bucket: b, m.P, m.F)))
                     .GroupBy(m => (m.Bucket, Key: NameParser.Normalize(m.P.Title) + "|" + m.P.Year)))
        {
            // Inside one download, several files with the same title are parts/extras: keep the largest.
            var everyFile = group
                .GroupBy(m => (m.F.Source, m.F.ItemId))
                .Select(g => g.OrderByDescending(x => x.F.Size).First())
                .OrderByDescending(x => x.F.Size)
                .Select(x => (x.P, x.F))
                .ToList();
            var first = everyFile[0].P;
            var baseName = Safe(first.Year is { } y ? $"{first.Title} ({y})" : first.Title);
            var bucket = group.Key.Bucket;
            var parent = bucket.Length == 0 ? plugin.MoviesPath : Path.Combine(plugin.TagsPath, bucket);

            // Two different films with the same title and year (known by their TMDB ids) get a
            // folder each; files without a known id go with the first one.
            var ids = everyFile.Select(x => IdOf(x.F, movieIds)).Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
            var split = ids.Count > 1;
            var parts = split
                ? everyFile.GroupBy(x => IdOf(x.F, movieIds) ?? ids[0]).Select(g => (Id: (int?)g.Key, Picks: g.ToList())).ToList()
                : new List<(int? Id, List<(ParsedName P, TorBoxFile F)> Picks)> { (ids.Count == 1 ? ids[0] : null, everyFile) };
            foreach (var (tmdbId, picks) in parts)
            {
                var folder = FolderName(parent, baseName, tmdbId, allowPlain: !split);
                var dir = Path.Combine(parent, folder);
                foreach (var (name, pick) in VersionNames(folder, picks, LabelOf, AlwaysLabel))
                {
                    var strm = Path.Combine(dir, name + ".strm");
                    desired[strm] = PlayLinks.Build(url, pick.F.Source, pick.F.ItemId, pick.F.FileId);
                    AddSubtitles(strm, pick.F);
                }
            }

            movieKeys.Add(group.Key.Key);
            if (bucket.Length > 0)
            {
                tagCounts[bucket] = tagCounts.GetValueOrDefault(bucket) + 1;
            }
        }

        // ---- Shows: one folder per series, Season NN folders, SxxEyy files.
        foreach (var show in episodes
                     .SelectMany(e => BucketsOf(e.F).Select(b => (Bucket: b, e.P, e.F)))
                     .GroupBy(e => (e.Bucket, Key: NameParser.Normalize(e.P.Title))))
        {
            var withYear = show.FirstOrDefault(e => e.P.Year is not null);
            var title = (withYear.F is not null ? withYear.P : show.First().P).Title;
            var year = withYear.F is not null ? withYear.P.Year : null;
            var showName = Safe(year is { } y ? $"{title} ({y})" : title);
            var bucket = show.Key.Bucket;
            var showParent = bucket.Length == 0 ? plugin.ShowsPath : Path.Combine(plugin.TagsPath, bucket);
            var showId = show.Select(e => IdOf(e.F, showIds)).Where(i => i is not null)
                .GroupBy(i => i!.Value).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault();
            var showDir = Path.Combine(showParent, FolderName(showParent, showName, showId, allowPlain: true));
            foreach (var ep in show.GroupBy(e => (e.P.Season!.Value, e.P.Episode!.Value)))
            {
                var (s, e) = ep.Key;
                var baseName = Safe($"{title} S{s:00}E{e:00}");
                var seasonDir = Path.Combine(showDir, $"Season {s:00}");
                // Jellyfin has no versions for episodes (a second file shows as a duplicate), so
                // the largest file of the episode is used.
                var best = ep.OrderByDescending(x => x.F.Size).First();
                var strm = Path.Combine(seasonDir, baseName + ".strm");
                desired[strm] = PlayLinks.Build(url, best.F.Source, best.F.ItemId, best.F.FileId);
                AddSubtitles(strm, best.F);

                episodeKeys.Add(show.Key.Key + "|" + s + "|" + e);
            }

            showKeys.Add(show.Key.Key);
            if (bucket.Length > 0)
            {
                tagCounts[bucket] = tagCounts.GetValueOrDefault(bucket) + 1;
            }
        }

        status.Movies = movieKeys.Count;
        status.Shows = showKeys.Count;
        status.Episodes = episodeKeys.Count;
        status.Tags = tagCounts.Select(kv => new TagFolder { Tag = kv.Key, Path = Path.Combine(plugin.TagsPath, kv.Key), Titles = kv.Value }).ToList();

        progress?.Report(60);

        // ---- Write the changes.
        Directory.CreateDirectory(plugin.MoviesPath);
        Directory.CreateDirectory(plugin.ShowsPath);
        Directory.CreateDirectory(plugin.TagsPath);
        var onDisk = new[] { plugin.MoviesPath, plugin.ShowsPath, plugin.TagsPath }
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .ToList();
        var existing = onDisk.Where(p => p.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)).ToHashSet(PathComparer);
        var existingSubs = onDisk
            .Where(p => TorBoxClient.SubtitleExt.Contains(Path.GetExtension(p).TrimStart('.')))
            .ToHashSet(PathComparer);

        var toRemove = existing.Where(p => !desired.ContainsKey(p)).ToList();

        // The usenet or web list couldn't be read: that says nothing about those titles, so they stay.
        if (unread.Count > 0)
        {
            var kept = toRemove.RemoveAll(p => PlayLinks.TryParse(SafeRead(p), out var type, out _, out _) && unread.Contains(type));
            if (kept > 0)
            {
                status.Note = $"TorBox's {string.Join(" and ", unread.Select(TorBoxClient.PathOf))} list couldn't be read; its {kept} file(s) were kept.";
            }
        }

        // Jellyfin takes a title's "date added" from its file's date. A file that is only moved
        // or renamed here (a corrected title, a second version, another tag) keeps the date of
        // the file it replaces, so the title doesn't jump to the top of "Recently added".
        var movedFrom = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (var old in toRemove)
        {
            if (SafeRead(old) is { Length: > 0 } link && SafeTime(old) is { } stamp
                && (!movedFrom.TryGetValue(link, out var known) || stamp < known))
            {
                movedFrom[link] = stamp;
            }
        }

        var changed = new List<string>();
        foreach (var (path, content) in desired)
        {
            ct.ThrowIfCancellationRequested();
            var isNew = !existing.Contains(path);
            if (!isNew && SafeRead(path) == content)
            {
                continue;
            }

            // An existing file whose link changed keeps its date too (two seconds later, which
            // is enough for Jellyfin to notice the change).
            var keep = isNew
                ? (movedFrom.TryGetValue(content, out var origin) ? origin : (DateTime?)null)
                : SafeTime(path)?.AddSeconds(2);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
            }
            catch (IOException ex) when (ex is PathTooLongException || Encoding.UTF8.GetByteCount(Path.GetFileName(path)) > 250)
            {
                // A name the disk can't hold (over 255 bytes): leave out this title, not the whole sync.
                _log.LogWarning("Torvia: {Path} not written: {Msg}", path, ex.Message);
                status.Skipped.Add(Path.GetFileNameWithoutExtension(path));
                continue;
            }

            if (keep is { } date)
            {
                try
                {
                    File.SetLastWriteTimeUtc(path, date);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.LogDebug("Torvia: could not keep the date of {Path}: {Msg}", path, ex.Message);
                }
            }

            changed.Add(path);
            if (isNew)
            {
                status.Added++;
            }
        }

        // A TorBox hiccup (empty or half list) must not wipe the library. A real big clean-up
        // on TorBox shows the same smaller list again at the next sync, and is applied then.
        var previousHeld = Status.HeldBackAt;
        var heldSince = Status.HeldBackSinceUtc;
        status.HeldBackAt = null;
        status.HeldBackSinceUtc = null;
        if (desired.Count == 0 && existing.Count > 0)
        {
            // TorBox answering with nothing at all is an outage or maintenance, never a real
            // "delete everything": the library is kept as it is.
            _log.LogWarning("Torvia: TorBox returned no files at all; keeping the library unchanged");
            status.Note = "TorBox returned no files (maintenance?). The library was kept as it is.";
            toRemove.Clear();
        }
        else if (toRemove.Count > 10 && desired.Count < existing.Count / 2)
        {
            // Applied only when TorBox still shows the same smaller list at least 6 hours later.
            if (previousHeld is { } held && heldSince is { } since
                && DateTime.UtcNow - since >= TimeSpan.FromHours(6)
                && Math.Abs(held - desired.Count) <= Math.Max(2, held / 20))
            {
                _log.LogInformation("Torvia: TorBox still has {Now} files, removing the rest", desired.Count);
            }
            else
            {
                _log.LogWarning(
                    "Torvia: TorBox returned far fewer files than before ({Now} vs {Before}); removing only if the next sync shows the same",
                    desired.Count,
                    existing.Count);
                status.HeldBackAt = desired.Count;
                status.HeldBackSinceUtc = previousHeld is { } h && Math.Abs(h - desired.Count) <= Math.Max(2, h / 20) && heldSince is not null
                    ? heldSince
                    : DateTime.UtcNow;
                status.Note = $"TorBox suddenly has far fewer files ({desired.Count} vs {existing.Count}). Nothing removed yet; if TorBox still shows this after 6 hours, they will be removed.";
                toRemove.Clear();
            }
        }

        // A folder that is a Jellyfin library itself stays, even when its last title goes.
        var libraryFolders = OurLibraryFolders(plugin).Select(Path.TrimEndingDirectorySeparator).ToList();
        foreach (var path in toRemove)
        {
            try
            {
                File.Delete(path);
                status.Removed++;
                changed.Add(path);
                RemoveEmptyDirs(Path.GetDirectoryName(path)!, plugin, libraryFolders);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Torvia: could not remove {Path}: {Msg}", path, ex.Message);
            }
        }

        // ---- Subtitles: download new ones (they don't change, so existing files are kept).
        var newSubs = 0;
        foreach (var (path, sub) in desiredSubs)
        {
            ct.ThrowIfCancellationRequested();
            if (existingSubs.Contains(path))
            {
                continue;
            }

            // Spread a big first download over several syncs.
            if (newSubs >= 300)
            {
                break;
            }

            try
            {
                var bytes = await _torbox.DownloadSmallAsync(sub, ct).ConfigureAwait(false);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
                newSubs++;
                changed.Add(path);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log.LogWarning("Torvia: subtitle {Name} not downloaded: {Msg}", sub.FileName, ex.Message);
            }
        }

        // Remove subtitles whose movie / episode is gone (not while TorBox looked half empty).
        if (desired.Count > 0 && unread.Count == 0 && (toRemove.Count > 0 || desired.Count >= existing.Count / 2))
        {
            foreach (var path in existingSubs.Where(p => !desiredSubs.ContainsKey(p) && File.Exists(p)))
            {
                try
                {
                    File.Delete(path);
                    RemoveEmptyDirs(Path.GetDirectoryName(path)!, plugin, libraryFolders);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.LogWarning("Torvia: could not remove {Path}: {Msg}", path, ex.Message);
                }
            }
        }

        status.Subtitles = desiredSubs.Count;
        status.SubtitlesAdded = newSubs;

        progress?.Report(85);

        // Never while files may be missing for another reason (outage, held-back removal).
        if (desired.Count > 0 && status.HeldBackAt is null)
        {
            KeepLibraryFolders(plugin);
        }

        ReportChanges(plugin, status, changed);

        // Put clean titles back on TorBox movies whose name became a site name from the file.
        status.TitlesFixed = TitleGuard.Instance is { } guard ? await guard.SweepAsync(desired.Keys).ConfigureAwait(false) : 0;

        status.Ok = true;
        status.FinishedUtc = DateTime.UtcNow;
        status.Message = $"{status.Movies} movies, {status.Shows} series ({status.Episodes} episodes), {status.Tags.Count} tag folder(s). Added {status.Added}, removed {status.Removed}. Subtitles: {status.Subtitles} ({status.SubtitlesAdded} new). Jellyfin libraries: {status.LibrariesScanned}." + (status.TitlesFixed > 0 ? $" Titles fixed: {status.TitlesFixed}." : string.Empty) + (status.Note is null ? string.Empty : " " + status.Note);
        _log.LogInformation("Torvia: sync done. {Message}", status.Message);
        progress?.Report(100);
        return status;
    }

    /// <summary>
    /// Decides which video each subtitle file belongs to, inside the same TorBox download:
    /// same file name start, same season/episode, a folder named after the video, or (for a
    /// movie download) the main video.
    /// </summary>
    private static Dictionary<TorBoxFile, List<TorBoxFile>> MatchSubtitles(List<TorBoxFile> subs, List<TorBoxFile> videos)
    {
        var owner = new Dictionary<TorBoxFile, List<TorBoxFile>>();
        var videosByItem = videos.GroupBy(v => (v.Source, v.ItemId)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var sub in subs)
        {
            if (!videosByItem.TryGetValue((sub.Source, sub.ItemId), out var candidates))
            {
                continue;
            }

            TorBoxFile? match = null;
            if (candidates.Count == 1)
            {
                match = candidates[0];
            }
            else
            {
                var subStem = Path.GetFileNameWithoutExtension(sub.FileName);
                match = candidates
                    .Where(v => subStem.StartsWith(Path.GetFileNameWithoutExtension(v.FileName), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(v => v.FileName.Length)
                    .FirstOrDefault();

                match ??= candidates.FirstOrDefault(v =>
                    sub.FullPath.Contains("/" + Path.GetFileNameWithoutExtension(v.FileName) + "/", StringComparison.OrdinalIgnoreCase));

                if (match is null)
                {
                    var sp = NameParser.ParseFile(sub.FileName, sub.FullPath, sub.ItemName);
                    if (sp.IsEpisode)
                    {
                        match = candidates.FirstOrDefault(v =>
                        {
                            var vp = NameParser.ParseFile(v.FileName, v.FullPath, v.ItemName);
                            return vp.Season == sp.Season && vp.Episode == sp.Episode;
                        });
                    }
                }

                // A movie download with an extra video: the subtitles are for the movie itself.
                if (match is null && !candidates.Any(v => NameParser.ParseFile(v.FileName, v.FullPath, v.ItemName).IsEpisode))
                {
                    match = candidates.OrderByDescending(v => v.Size).First();
                }
            }

            if (match is not null)
            {
                if (!owner.TryGetValue(match, out var list))
                {
                    owner[match] = list = new List<TorBoxFile>();
                }

                list.Add(sub);
            }
        }

        return owner;
    }

    /// <summary>
    /// Jellyfin skips a library folder that is missing or completely empty, so the last title of a
    /// tag would stay in Jellyfin after it was deleted on TorBox. A small hidden file (which
    /// Jellyfin ignores) keeps such a folder readable.
    /// </summary>
    private void KeepLibraryFolders(Plugin plugin)
    {
        foreach (var dir in OurLibraryFolders(plugin))
        {
            try
            {
                Directory.CreateDirectory(dir);
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    File.WriteAllText(Path.Combine(dir, ".torvia"), string.Empty);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogDebug("Torvia: could not keep the folder {Path}: {Msg}", dir, ex.Message);
            }
        }
    }

    /// <summary>
    /// Tells Jellyfin which files changed, through its own library monitor: it then looks at those
    /// places (after the "library monitor delay", a minute by default). This also works for
    /// libraries without real-time monitoring and on disks that don't report changes.
    /// </summary>
    private void ReportChanges(Plugin plugin, SyncStatus status, List<string> changed)
    {
        var libraries = OurLibraryFolders(plugin).Select(WithSlash).ToList();
        status.LibrariesScanned = libraries.Count;
        if (libraries.Count == 0)
        {
            _log.LogInformation("Torvia: no Jellyfin library uses {Root} yet - add the folders as libraries", plugin.LibraryRoot);
            return;
        }

        foreach (var path in changed.Where(p => libraries.Any(l => p.StartsWith(l, PathCompare))))
        {
            try
            {
                _monitor.ReportFileSystemChanged(path);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Torvia: could not report the change of {Path}", path);
            }
        }
    }

    /// <summary>The folders inside Torvia's library folder that Jellyfin libraries use.</summary>
    private List<string> OurLibraryFolders(Plugin plugin)
    {
        var root = WithSlash(plugin.LibraryRoot);
        return _libraryManager.GetVirtualFolders()
            .SelectMany(v => v.Locations ?? Array.Empty<string>())
            .Where(l => WithSlash(l).StartsWith(root, PathCompare))
            .ToList();
    }

    // Windows paths use "\" and ignore upper/lower case; Linux paths use "/" and don't.
    private static readonly StringComparison PathCompare = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // On Windows and macOS "Leo" and "LEO" are the same file.
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string WithSlash(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;

    private string LocalUrl()
    {
        // The method name differs between Jellyfin versions, so it is looked up by name.
        try
        {
            var t = _host.GetType();
            foreach (var name in new[] { "GetLoopbackHttpApiUrl", "GetApiUrlForLocalAccess" })
            {
                var m = t.GetMethods().FirstOrDefault(x => x.Name == name && x.GetParameters().All(p => p.IsOptional));
                var args = m?.GetParameters().Select(p => p.ParameterType == typeof(bool) ? (object?)false : p.DefaultValue).ToArray();
                if (m?.Invoke(_host, args) is string u && Uri.TryCreate(u, UriKind.Absolute, out var uri))
                {
                    // Keep port and base URL, but always talk to the server itself (127.0.0.1):
                    // a network address (e.g. 10.0.0.176) can change when the container is recreated.
                    var path = uri.AbsolutePath.TrimEnd('/');
                    return $"http://127.0.0.1:{uri.Port}{path}";
                }
            }

            if (t.GetProperty("HttpPort")?.GetValue(_host) is int port && port > 0)
            {
                return $"http://127.0.0.1:{port}";
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Torvia: no local address found");
        }

        return "http://127.0.0.1:8096";
    }

    private static IEnumerable<(string Name, (ParsedName P, TorBoxFile F) Pick)> VersionNames(
        string baseName,
        List<(ParsedName P, TorBoxFile F)> picks,
        Func<TorBoxFile, string> labelOf,
        Func<TorBoxFile, bool> alwaysLabel)
    {
        if (picks.Count == 1)
        {
            // A single file is named plainly, except own magnet / .torrent adds whose details are known.
            var only = alwaysLabel(picks[0].F) ? labelOf(picks[0].F) : "Version";
            yield return (only == "Version" ? baseName : $"{baseName} - {only}", picks[0]);
            yield break;
        }

        // Jellyfin shows "Name - label" files in one folder as versions of the same title, with the
        // label in its version picker. The label says what differs: "2160p DV HDR10 HEVC WEB-DL",
        // "1080p 10bit HEVC Mal", "1080p H.264 BluRay"; the size is added when two would look the same.
        var labels = picks.Select(p => labelOf(p.F)).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < picks.Count; i++)
        {
            var pick = picks[i];
            var label = labels[i];
            if (labels.Count(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase)) > 1 && pick.F.Size > 0)
            {
                label = label + " " + (pick.F.Size / 1073741824.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "GB";
            }

            var unique = label;
            var n = 1;
            while (!used.Add(unique))
            {
                unique = $"{label} {++n}";
            }

            yield return ($"{baseName} - {unique}", pick);
        }
    }

    /// <summary>
    /// What sets this file apart: resolution, HDR / bit depth, codec, source and languages. What
    /// ffprobe read from the file itself (when it was read) wins over what the name says.
    /// </summary>
    private static string VersionLabel(TorBoxFile f, ProbeResult? probed)
    {
        var r = new TorviaSearch.Services.ReleaseInfo { Name = f.ItemName, FileName = f.FileName };
        try
        {
            TorviaSearch.Services.ReleaseParser.Parse(r, null);
        }
        catch (Exception)
        {
            // Unreadable name: resolution only.
        }

        var parts = new List<string>();
        var res = probed?.Resolution ?? NameParser.ResolutionOf(f.FileName) ?? NameParser.ResolutionOf(f.ItemName);
        if (res != null)
        {
            parts.Add(res);
        }

        if (probed != null)
        {
            if (probed.Hdr != null)
            {
                parts.Add(probed.Hdr);
            }
            else if (probed.BitDepth is { } bits and > 0)
            {
                parts.Add(bits + "bit");
            }
        }
        else if (r.Hdr != "SDR")
        {
            parts.Add(r.Hdr);
        }
        else if (r.BitDepth == 10)
        {
            parts.Add("10bit");
        }

        var codec = probed?.Codec ?? (r.Codec.Length > 0 ? r.Codec : null);
        if (codec != null)
        {
            parts.Add(codec);
        }

        if (r.Source.Length > 0)
        {
            parts.Add(r.IsCam ? "CAM" : r.Source);
        }

        var langs = probed is { Languages.Count: > 0 } ? probed.Languages : r.Languages;
        if (langs.Count is > 0 and <= 3)
        {
            parts.Add(string.Join("+", langs));
        }
        else if (langs.Count > 3)
        {
            parts.Add("Multi");
        }

        var label = string.Join(" ", parts);
        return Safe(label.Length > 0 ? label : "Version");
    }

    private static List<(string Text, string Title, int? Year)> ParseFixes(string? text)
    {
        var list = new List<(string, string, int?)>();
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            var i = line.IndexOf('=', StringComparison.Ordinal);
            if (i <= 0)
            {
                continue;
            }

            var match = line[..i].Trim();
            var (title, year) = NameParser.SplitTitleYear(line[(i + 1)..]);
            if (match.Length > 0 && title.Length > 0)
            {
                list.Add((match, title, year));
            }
        }

        return list;
    }

    /// <summary>
    /// The folder name for a title. A folder that already exists keeps its name (renaming it would
    /// make Jellyfin treat the title as new and lose watch progress). A new folder gets the TMDB id
    /// when it is known, e.g. "Scene (2026) [tmdbid-123456]", so Jellyfin picks the right title.
    /// </summary>
    private static string FolderName(string parent, string baseName, int? tmdbId, bool allowPlain)
    {
        if (tmdbId is { } id)
        {
            var withId = $"{baseName} [tmdbid-{id}]";
            if (Directory.Exists(Path.Combine(parent, withId)))
            {
                return withId;
            }

            if (allowPlain && Directory.Exists(Path.Combine(parent, baseName)))
            {
                return baseName;
            }

            return withId;
        }

        if (Directory.Exists(Path.Combine(parent, baseName)))
        {
            return baseName;
        }

        // Made earlier with an id that is no longer known (the add was removed from the list): keep it.
        try
        {
            if (Directory.Exists(parent))
            {
                var earlier = Directory.EnumerateDirectories(parent, baseName + " [tmdbid-*]").Select(Path.GetFileName).FirstOrDefault();
                if (!string.IsNullOrEmpty(earlier))
                {
                    return earlier;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Fall back to the plain name.
        }

        return baseName;
    }

    private static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(Array.IndexOf(Invalid, ch) >= 0 || char.IsControl(ch) ? ' ' : ch);
        }

        var s = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        return s.Length > 120 ? s[..120].Trim() : s;
    }

    /// <summary>
    /// Removes a title's folder once no video is left in it. Artwork or NFO files Jellyfin saved
    /// next to the title go with it; the main folders themselves always stay.
    /// </summary>
    private static void RemoveEmptyDirs(string dir, Plugin plugin, IEnumerable<string> libraryFolders)
    {
        var stop = new[] { plugin.MoviesPath, plugin.ShowsPath, plugin.TagsPath, plugin.LibraryRoot }.Concat(libraryFolders).ToList();
        var d = dir;
        while (!string.IsNullOrEmpty(d) && !stop.Contains(d, PathComparer) && Directory.Exists(d)
               && WithSlash(d).StartsWith(WithSlash(plugin.LibraryRoot), PathCompare)
               && !Directory.EnumerateFiles(d, "*.strm", SearchOption.AllDirectories).Any())
        {
            Directory.Delete(d, true);
            d = Path.GetDirectoryName(d);
        }
    }

    private static DateTime? SafeTime(string path)
    {
        try
        {
            var t = File.GetLastWriteTimeUtc(path);
            return t.Year > 1980 ? t : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SyncStatus LoadStatus()
    {
        try
        {
            if (Plugin.Instance is not null && File.Exists(StatusFile))
            {
                return JsonSerializer.Deserialize<SyncStatus>(File.ReadAllText(StatusFile)) ?? new SyncStatus();
            }
        }
        catch (Exception)
        {
            // Ignore a broken status file.
        }

        return new SyncStatus();
    }

    private void SaveStatus(SyncStatus s)
    {
        try
        {
            Directory.CreateDirectory(Plugin.Instance!.LibraryRoot);
            File.WriteAllText(StatusFile, JsonSerializer.Serialize(s));
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Torvia: status not saved");
        }
    }
}
