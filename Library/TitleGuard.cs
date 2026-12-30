using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PhoenicxTorBox.Library;

/// <summary>
/// Release groups write their site name into the video file's own title
/// ("PSArips.com | Heart.of.the.Beast...", "www.1TamilMV.style"), and Jellyfin sometimes shows that
/// instead of the real name. For TorBox movies, Torvia puts the clean title (the folder name it
/// wrote) back and locks it, so the file can't overwrite it again.
/// </summary>
public sealed class TitleGuard : IHostedService
{
    private static readonly Regex Junk = new(
        @"www\.|https?://|\||\[tmdbid-\d+\]" +
        @"|\.(com|org|net|in|ws|xyz|style|me|to|co|io|cc|se|li|pw|mx|ms|info|biz|site|online|club|top|lol|fans|cat|day|uno|onl|nl|gs|vip|link|win|pro|art|boo|zip|mov|sbs|cfd)\b" +
        @"|\b(2160p|1080p|720p|480p|x264|x265|h\.?26[45]|hevc|web-?dl|web-?rip|blu-?ray|brrip|bdrip|hdrip|dvdrip|esubs?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // " (2026)" or " (2026) [tmdbid-123456]" at the end of a folder's name.
    private static readonly Regex FolderSuffix = new(@"(\s*\(\d{4}\))?(\s*\[tmdbid-\d+\])?\s*$", RegexOptions.Compiled);

    private readonly ILibraryManager _library;
    private readonly ILogger<TitleGuard> _log;
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleGuard"/> class.
    /// </summary>
    public TitleGuard(ILibraryManager library, ILogger<TitleGuard> log)
    {
        _library = library;
        _log = log;
        Instance = this;
    }

    /// <summary>Gets the running guard.</summary>
    public static TitleGuard? Instance { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemChanged;
        _library.ItemUpdated += OnItemChanged;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemChanged;
        _library.ItemUpdated -= OnItemChanged;
        return Task.CompletedTask;
    }

    /// <summary>Checks the TorBox movies behind these .strm files (after a sync). Returns how many were fixed.</summary>
    public async Task<int> SweepAsync(IEnumerable<string> strmPaths)
    {
        var fixedCount = 0;
        foreach (var path in strmPaths)
        {
            try
            {
                if (_library.FindByPath(path, false) is { } item && await FixAsync(item).ConfigureAwait(false))
                {
                    fixedCount++;
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Torvia: title check failed for {Path}", path);
            }
        }

        return fixedCount;
    }

    private void OnItemChanged(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            // Never inside Jellyfin's own scan / save: the fix runs a moment later in the background,
            // so a library scan (and Torvia's sync) can't get stuck waiting on it.
            if (e.Item is Movie item && IsTorBox(item))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                        await FixAsync(item).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _log.LogDebug(ex, "Torvia: title check failed");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Torvia: title check failed");
        }
    }

    private static bool IsTorBox(BaseItem item) =>
        Plugin.Instance is { } plugin
        && item.Path is { } p
        && p.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
        && p.StartsWith(plugin.LibraryRoot, StringComparison.Ordinal);

    /// <summary>Puts the clean title back on a TorBox movie whose name was replaced by release junk.</summary>
    private async Task<bool> FixAsync(BaseItem item)
    {
        if (item is not Movie movie || !IsTorBox(movie))
        {
            return false;
        }

        var path = movie.Path;

        var name = movie.Name ?? string.Empty;
        if (name.Length > 0 && !Junk.IsMatch(name))
        {
            return false;
        }

        // The folder Torvia made is "Title (Year)" or "Title (Year) [tmdbid-123456]".
        var folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
        var title = FolderSuffix.Replace(folder, string.Empty, 1).Trim();
        if (title.Length == 0 || string.Equals(title, name, StringComparison.Ordinal) || !_busy.TryAdd(movie.Id, 0))
        {
            return false;
        }

        try
        {
            movie.Name = title;
            if (!movie.LockedFields.Contains(MetadataField.Name))
            {
                movie.LockedFields = movie.LockedFields.Append(MetadataField.Name).ToArray();
            }

            await movie.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            _log.LogInformation("Torvia: title \"{Old}\" replaced with \"{New}\"", name, title);
            return true;
        }
        finally
        {
            _busy.TryRemove(movie.Id, out _);
        }
    }
}
