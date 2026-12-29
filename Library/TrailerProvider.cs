using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using TorviaSearch.Services;

namespace PhoenicxTorBox.Library;

/// <summary>
/// Fills in missing trailers. Jellyfin asks TMDB for videos in the library's language only, so many
/// Indian titles end up without one. This runs as the last step of a metadata refresh, in every
/// movie and TV library: when the title has a TMDB or IMDb id and still no trailer, one is looked up in
/// other languages. Nothing else is changed, and locked titles are left alone.
/// </summary>
public sealed class TrailerProvider : ICustomMetadataProvider<Movie>, ICustomMetadataProvider<Series>, IHasOrder
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    // Shared: Jellyfin may create this class more than once.
    private static long _pausedUntilTicks;

    private readonly TmdbClient _tmdb;
    private readonly MissingImages _images;
    private readonly ILogger<TrailerProvider> _log;

    /// <summary>Initializes a new instance of the <see cref="TrailerProvider"/> class.</summary>
    public TrailerProvider(TmdbClient tmdb, MissingImages images, ILogger<TrailerProvider> log)
    {
        _tmdb = tmdb;
        _images = images;
        _log = log;
    }

    /// <inheritdoc />
    public string Name => "Torvia trailers";

    /// <summary>Gets the order: after every other provider, so that their trailers win.</summary>
    public int Order => 1000;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) =>
        FillAsync(item, "movie", options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Series item, MetadataRefreshOptions options, CancellationToken cancellationToken) =>
        FillAsync(item, "tv", options, cancellationToken);

    private async Task<ItemUpdateType> FillAsync(BaseItem item, string type, MetadataRefreshOptions options, CancellationToken ct)
    {
        if (item.IsLocked || item.ExtraType.HasValue)
        {
            return ItemUpdateType.None;
        }

        // Jellyfin fetches images after this step; what is missing then is filled in later.
        _images.Enqueue(item, options);

        if (Plugin.Instance?.Configuration.FillTrailers != true
            || item.RemoteTrailers is { Count: > 0 }
            || string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.TmdbApiKey)
            || DateTime.UtcNow.Ticks < Interlocked.Read(ref _pausedUntilTicks))
        {
            return ItemUpdateType.None;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            var id = await _tmdb.FindIdAsync(type, item.GetProviderId(MetadataProvider.Tmdb), item.GetProviderId(MetadataProvider.Imdb), cts.Token).ConfigureAwait(false);
            if (id is null || await _tmdb.GetTrailerAsync(type, id.Value, cts.Token).ConfigureAwait(false) is not { } trailer)
            {
                return ItemUpdateType.None;
            }

            item.RemoteTrailers = new[] { new MediaUrl { Name = trailer.Name, Url = "https://www.youtube.com/watch?v=" + trailer.Key } };
            _log.LogInformation("Torvia: trailer added to {Name} ({Language})", item.Name, trailer.Language);
            return ItemUpdateType.MetadataDownload;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // TMDB is down, slow or refuses the key: leave it for a while, so a scan isn't held up on every title.
            Interlocked.Exchange(ref _pausedUntilTicks, (DateTime.UtcNow + Pause).Ticks);
            _log.LogWarning("Torvia: trailer lookup failed for {Name}, pausing lookups for 2 minutes: {Error}", item.Name, ex.Message);
            return ItemUpdateType.None;
        }
    }
}
