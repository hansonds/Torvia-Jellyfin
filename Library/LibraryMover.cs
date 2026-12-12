using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PhoenicxTorBox.Library;

/// <summary>
/// A minute after Jellyfin starts, moves the Torvia library out of Jellyfin's data folder
/// (see <see cref="LibrarySync.MoveOutOfDataFolderAsync"/>). Does nothing once it has moved.
/// </summary>
public sealed class LibraryMover : IHostedService, IDisposable
{
    private readonly LibrarySync _sync;
    private readonly ILogger<LibraryMover> _log;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryMover"/> class.
    /// </summary>
    public LibraryMover(LibrarySync sync, ILogger<LibraryMover> log)
    {
        _sync = sync;
        _log = log;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), _stop.Token).ConfigureAwait(false);
                if (await _sync.MoveOutOfDataFolderAsync(_stop.Token).ConfigureAwait(false))
                {
                    _log.LogInformation("Torvia: library moved; Jellyfin is scanning it at the new place");
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Torvia: library move failed");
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

    /// <inheritdoc />
    public void Dispose() => _stop.Dispose();
}
