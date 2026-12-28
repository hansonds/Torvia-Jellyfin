using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using PhoenicxTorBox.Configuration;

namespace PhoenicxTorBox.Live;

/// <summary>One playlist a user can get: its public id, its name and the (private) link.</summary>
public sealed record LiveSlot(string Id, string Name, Uri Link);

/// <summary>A problem with a playlist link, with a text that is safe to show (never the link itself).</summary>
public sealed class LiveException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="LiveException"/> class.</summary>
    public LiveException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Live TV: reads the M3U playlists from the settings, downloads them on the server and keeps them
/// in memory for 10 minutes. Links can hold a username and password, so only host names are logged.
/// </summary>
public sealed class LiveStore
{
    /// <summary>The HTTP client's name (its own, so that no request logger writes the links).</summary>
    public const string HttpClientName = "TorviaLive";

    /// <summary>How many playlists there can be.</summary>
    public const int MaxSlots = 5;

    private const int MaxBytes = 20 * 1024 * 1024;
    private const int MaxRedirects = 10;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<LiveStore> _log;
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="LiveStore"/> class.</summary>
    public LiveStore(IHttpClientFactory http, ILogger<LiveStore> log)
    {
        _http = http;
        _log = log;
    }

    /// <summary>Whether this user gets the playlists. Admins must be chosen too.</summary>
    public static bool Allowed(PluginConfiguration cfg, Guid userId) =>
        userId != Guid.Empty
        && (cfg.LiveAllowAllUsers
            || (cfg.LiveAllowedUserIds ?? Array.Empty<string>()).Any(a => Guid.TryParse(a, out var g) && g == userId));

    /// <summary>The playlists that are switched on and have a usable link, in slot order.</summary>
    public static List<LiveSlot> Slots(PluginConfiguration cfg)
    {
        var list = new List<LiveSlot>();
        var all = cfg.LivePlaylists ?? Array.Empty<LivePlaylist>();
        for (var i = 0; i < Math.Min(all.Length, MaxSlots); i++)
        {
            if (all[i] is not { Enabled: true } p || ParseLink(p.Url) is not { } link)
            {
                continue;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes((i + 1) + "|" + link.AbsoluteUri));
            var name = string.IsNullOrWhiteSpace(p.Name) ? "Live TV" : p.Name.Trim();
            list.Add(new LiveSlot(Convert.ToHexString(hash)[..12].ToLowerInvariant(), name, link));
        }

        return list;
    }

    /// <summary>Reads an http/https link; a GitHub "blob" page becomes its raw file. Null when unusable.</summary>
    public static Uri? ParseLink(string? url)
    {
        if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri) || !IsWeb(uri))
        {
            return null;
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            // /owner/repo/blob/branch/path
            var parts = uri.AbsolutePath.Split('/', 5);
            if (parts.Length == 5 && parts[3] == "blob")
            {
                return new Uri("https://raw.githubusercontent.com/" + parts[1] + "/" + parts[2] + "/" + parts[4]);
            }
        }

        return uri;
    }

    /// <summary>How many channels a playlist has (0 = this is not a playlist).</summary>
    public static int CountChannels(byte[] data)
    {
        int named = 0, links = 0;
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var t = line.AsSpan().Trim();
            if (t.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                named++;
            }
            else if (t.Length > 0 && char.IsAsciiLetter(t[0]) && t.IndexOf("://") is > 0 and < 10)
            {
                links++;
            }
        }

        return named > 0 ? named : links;
    }

    /// <summary>
    /// The playlist's text. At most 10 minutes old; when the source fails, the last good copy.
    /// </summary>
    /// <exception cref="LiveException">The source failed and there is no earlier copy.</exception>
    public async Task<byte[]> GetAsync(LiveSlot slot, CancellationToken ct)
    {
        Prune();
        var entry = _cache.GetOrAdd(slot.Id, _ => new Entry());
        if (entry.Fresh is { } ready)
        {
            return ready;
        }

        await entry.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Another request may have fetched it (or found it broken) while this one waited.
            if (entry.Fresh is { } fetched)
            {
                return fetched;
            }

            if (DateTime.UtcNow >= entry.NextTry)
            {
                try
                {
                    // Not tied to this request: others may be waiting for the same download.
                    var data = await DownloadAsync(slot.Link).ConfigureAwait(false);
                    entry.Data = data;
                    entry.FreshUntil = DateTime.UtcNow + KeepFor;
                    entry.Error = null;
                    return data;
                }
                catch (LiveException ex)
                {
                    entry.Error = ex.Message;
                    entry.NextTry = DateTime.UtcNow + RetryAfter;
                    _log.LogWarning("Torvia Live TV: playlist from {Host} could not be read: {Error}", slot.Link.Host, ex.Message);
                }
            }

            return entry.Data ?? throw new LiveException(entry.Error ?? "The playlist could not be read.");
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    /// <summary>Downloads a link now and counts its channels (the settings page's Check button).</summary>
    /// <exception cref="LiveException">The link can't be read or is not a playlist.</exception>
    public async Task<int> CheckAsync(string? url)
    {
        var link = ParseLink(url) ?? throw new LiveException("Enter a link that starts with http:// or https://.");
        return CountChannels(await DownloadAsync(link).ConfigureAwait(false));
    }

    private static bool IsWeb(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    private static byte[] ToUtf8(byte[] data)
    {
        if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF)))
        {
            using var reader = new StreamReader(new MemoryStream(data), Encoding.Unicode, true);
            return Encoding.UTF8.GetBytes(reader.ReadToEnd());
        }

        try
        {
            new UTF8Encoding(false, true).GetCharCount(data);
            return data;
        }
        catch (DecoderFallbackException)
        {
            // An old playlist in a Western code page.
            return Encoding.UTF8.GetBytes(Encoding.Latin1.GetString(data));
        }
    }

    private async Task<byte[]> DownloadAsync(Uri link)
    {
        using var cts = new CancellationTokenSource(Timeout);
        try
        {
            var client = _http.CreateClient(HttpClientName);

            // Redirects are followed here, because .NET doesn't follow https to http by itself.
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                using var response = await client.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    link = new Uri(link, location);
                    if (!IsWeb(link))
                    {
                        throw new LiveException("The link leads to an address that isn't http or https.");
                    }

                    continue;
                }

                if (status is 401 or 403)
                {
                    throw new LiveException($"The playlist server refused access (HTTP {status}).");
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new LiveException("The playlist was not found (HTTP 404).");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new LiveException($"The playlist server answered with an error (HTTP {status}).");
                }

                var data = ToUtf8(await ReadAsync(response, cts.Token).ConfigureAwait(false));
                return CountChannels(data) > 0
                    ? data
                    : throw new LiveException("This link opens, but it isn't an M3U playlist with channels.");
            }

            throw new LiveException("The link redirects too many times.");
        }
        catch (OperationCanceledException)
        {
            throw new LiveException("The playlist server didn't answer within 20 seconds.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UriFormatException or InvalidOperationException)
        {
            throw new LiveException("Could not connect to the playlist server.");
        }
    }

    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        const string TooBig = "The playlist is larger than 20 MB.";
        if (response.Content.Headers.ContentLength > MaxBytes)
        {
            throw new LiveException(TooBig);
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new LiveException(TooBig);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Forgets playlists that are no longer in the settings.</summary>
    private void Prune()
    {
        var alive = Slots(Plugin.Instance!.Configuration).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _cache.Keys.Where(k => !alive.Contains(k)))
        {
            _cache.TryRemove(id, out _);
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public byte[]? Data { get; set; }

        public DateTime FreshUntil { get; set; }

        public DateTime NextTry { get; set; }

        public string? Error { get; set; }

        public byte[]? Fresh => DateTime.UtcNow < FreshUntil ? Data : null;
    }
}
