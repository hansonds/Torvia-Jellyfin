using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging;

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

    private readonly MissingImages _images;
    private readonly ILogger<TrailerProvider> _log;

    /// <summary>Initializes a new instance of the <see cref="TrailerProvider"/> class.</summary>
    public TrailerProvider(MissingImages images, ILogger<TrailerProvider> log)
    {
        _images = images;
        _log = log;
    }

    /// <inheritdoc />
    public string Name => "Torvia trailers";

    /// <summary>Gets the order: after every other provider, so that their trailers win.</summary>
    public int Order => 1000;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Movie item, MetadataRefreshOptions options, CancellationToken cancellationToken) =>
        FillAsync(item, options, cancellationToken);

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(Series item, MetadataRefreshOptions options, CancellationToken cancellationToken) =>
        FillAsync(item, options, cancellationToken);

    private async Task<ItemUpdateType> FillAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken ct)
    {
        if (item.IsLocked || item.ExtraType.HasValue)
        {
            return ItemUpdateType.None;
        }

        // Jellyfin fetches images after this step; what is missing then is filled in later.
        _images.Enqueue(item, options);

        if (Plugin.Instance?.Configuration.FillTrailers != true
            || item.RemoteTrailers is { Count: > 0 }
            || string.IsNullOrWhiteSpace(Plugin.Instance.Configuration.TmdbApiKey))
        {
            return ItemUpdateType.None;
        }

        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _pausedUntilTicks))
        {
            _images.EnqueueTrailer(item);
            return ItemUpdateType.None;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            return await _images.AddTrailerAsync(item, cts.Token).ConfigureAwait(false) ? ItemUpdateType.MetadataDownload : ItemUpdateType.None;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // TMDB is down, slow or refuses the key: go on without it for a while, so a scan isn't
            // held up on every title. The trailers skipped now are looked up in the background.
            Interlocked.Exchange(ref _pausedUntilTicks, (DateTime.UtcNow + Pause).Ticks);
            _images.EnqueueTrailer(item);
            _log.LogWarning("Torvia: TMDB didn't answer for {Name}; trailers are looked up later: {Error}", item.Name, ex.Message);
            return ItemUpdateType.None;
        }
    }
}
