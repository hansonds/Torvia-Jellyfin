using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TorviaSearch.Services;

/// <summary>
/// Shortly after Jellyfin starts, picks up the downloads TorBox was still busy with, so Torvia
/// syncs as soon as each one finishes (not only at the next scheduled sync).
/// </summary>
public sealed class DownloadResumer : IHostedService
{
    private readonly SearchService _search;
    private readonly ILogger<DownloadResumer> _log;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Initializes a new instance of the <see cref="DownloadResumer"/> class.</summary>
    public DownloadResumer(SearchService search, ILogger<DownloadResumer> log)
    {
        _search = search;
        _log = log;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(90), _stop.Token).ConfigureAwait(false);
                await _search.ResumeWatchingAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Server is stopping.
            }
            catch (Exception ex)
            {
                _log.LogWarning("Torvia Search: could not check unfinished downloads: {Msg}", ex.Message);
            }
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        return Task.CompletedTask;
    }
}
