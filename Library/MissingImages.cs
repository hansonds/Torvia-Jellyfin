using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TorviaSearch.Services;

namespace PhoenicxTorBox.Library;

/// <summary>
/// Fills in posters, backdrops and logos that are still missing after Jellyfin refreshed a movie or
/// series, from TMDB in any language and size. Runs in the background, one title at a time and some
/// seconds after the refresh, so scans aren't slowed down and Jellyfin's own choice always wins.
/// </summary>
public sealed class MissingImages : IHostedService, IDisposable
{
    private const int MaxTries = 3;
    private const int MaxCandidates = 5;
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly TmdbClient _tmdb;
    private readonly ILogger<MissingImages> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Guid, byte> _waiting = new();
    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();

    /// <summary>Initializes a new instance of the <see cref="MissingImages"/> class.</summary>
    public MissingImages(ILibraryManager library, IProviderManager providers, TmdbClient tmdb, ILogger<MissingImages> log)
    {
        _library = library;
        _providers = providers;
        _tmdb = tmdb;
        _log = log;
    }

    /// <summary>Looks at a title once its refresh is over.</summary>
    public void Enqueue(BaseItem item)
    {
        if (Wanted().Count > 0 && _waiting.TryAdd(item.Id, 0))
        {
            _queue.Writer.TryWrite(new Job(item.Id, DateTime.UtcNow + Delay, 1));
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(RunAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _stop.Dispose();

    private static List<ImageType> Wanted()
    {
        var list = new List<ImageType>();
        if (Plugin.Instance?.Configuration is { } cfg && !string.IsNullOrWhiteSpace(cfg.TmdbApiKey))
        {
            if (cfg.FillPosters)
            {
                list.Add(ImageType.Primary);
            }

            if (cfg.FillBackdrops)
            {
                list.Add(ImageType.Backdrop);
            }

            if (cfg.FillLogos)
            {
                list.Add(ImageType.Logo);
            }
        }

        return list;
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var wait = job.NotBefore - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }

                _waiting.TryRemove(job.Id, out _);
                var item = _library.GetItemById(job.Id);
                if (item is null)
                {
                    continue;
                }

                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(Timeout);
                    await FillAsync(item, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _log.LogWarning("Torvia: images for {Name} failed (try {Try} of {Max}): {Error}", item.Name, job.Try, MaxTries, ex.Message);
                    if (job.Try < MaxTries && _waiting.TryAdd(job.Id, 0))
                    {
                        _queue.Writer.TryWrite(new Job(job.Id, DateTime.UtcNow, job.Try + 1));
                    }

                    // TMDB is probably unreachable: leave it alone for a moment.
                    await Task.Delay(Pause, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Jellyfin is stopping.
        }
    }

    private async Task FillAsync(BaseItem item, CancellationToken ct)
    {
        var missing = Wanted().Where(t => !item.HasImage(t)).ToList();
        if (missing.Count == 0 || item.IsLocked)
        {
            return;
        }

        var kind = item is Series ? "tv" : "movie";
        if (await _tmdb.FindIdAsync(kind, item.GetProviderId(MetadataProvider.Tmdb), item.GetProviderId(MetadataProvider.Imdb), ct).ConfigureAwait(false) is not { } id)
        {
            return;
        }

        var found = await _tmdb.GetImagesAsync(kind, id, item.GetPreferredMetadataLanguage(), ct).ConfigureAwait(false);
        var added = new List<string>();
        try
        {
            foreach (var type in missing)
            {
                var urls = type switch
                {
                    ImageType.Primary => found.Posters,
                    ImageType.Backdrop => found.Backdrops,
                    _ => found.Logos,
                };
                foreach (var url in urls.Take(MaxCandidates))
                {
                    try
                    {
                        await _providers.SaveImage(item, url, type, null, ct).ConfigureAwait(false);
                        added.Add(type == ImageType.Primary ? "poster" : type.ToString().ToLowerInvariant());
                        break;
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                    {
                        // This file is gone from TMDB: try the next one.
                    }
                }
            }
        }
        finally
        {
            if (added.Count > 0)
            {
                await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, CancellationToken.None).ConfigureAwait(false);
                _log.LogInformation("Torvia: {Images} added to {Name}", string.Join(", ", added), item.Name);
            }
        }
    }

    private sealed record Job(Guid Id, DateTime NotBefore, int Try);
}
