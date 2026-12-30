using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PhoenicxTorBox.TorBox;

/// <summary>The three kinds of downloads TorBox keeps.</summary>
public enum SourceType
{
    /// <summary>Torrents.</summary>
    Torrent,

    /// <summary>Usenet downloads.</summary>
    Usenet,

    /// <summary>Web downloads.</summary>
    WebDl,
}

/// <summary>One playable video file in the TorBox account.</summary>
public sealed record TorBoxFile(
    SourceType Source,
    long ItemId,
    long FileId,
    string FileName,
    string FullPath,
    string ItemName,
    long Size,
    IReadOnlyList<string> Tags,
    bool IsSubtitle = false);

/// <summary>Talks to api.torbox.app.</summary>
public sealed class TorBoxClient
{
    private const string Base = "https://api.torbox.app/v1/api";

    /// <summary>Subtitle file types brought along with the videos.</summary>
    public static readonly HashSet<string> SubtitleExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "srt", "ass", "ssa", "vtt", "sub", "smi",
    };

    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        "mkv", "mp4", "avi", "m4v", "mov", "wmv", "ts", "m2ts", "webm", "mpg", "mpeg", "flv", "vob",
    };

    private static readonly Regex SampleRx = new(@"(^|[ ._\-\[(])sample([ ._\-\])]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<TorBoxClient> _log;
    private readonly ConcurrentDictionary<string, (string Url, DateTime Expires)> _links = new();

    // At most 3 link requests at once, so a library scan can't flood TorBox.
    private readonly SemaphoreSlim _linkGate = new(3, 3);

    /// <summary>
    /// Initializes a new instance of the <see cref="TorBoxClient"/> class.
    /// </summary>
    public TorBoxClient(IHttpClientFactory httpFactory, ILogger<TorBoxClient> log)
    {
        _httpFactory = httpFactory;
        _log = log;
    }

    /// <summary>Path segment in the TorBox API.</summary>
    public static string PathOf(SourceType t) => t switch
    {
        SourceType.Usenet => "usenet",
        SourceType.WebDl => "webdl",
        _ => "torrents",
    };

    /// <summary>Item id query parameter of requestdl.</summary>
    public static string IdParamOf(SourceType t) => t switch
    {
        SourceType.Usenet => "usenet_id",
        SourceType.WebDl => "web_id",
        _ => "torrent_id",
    };

    /// <summary>Short name used in play links.</summary>
    public static string ShortOf(SourceType t) => t switch
    {
        SourceType.Usenet => "u",
        SourceType.WebDl => "w",
        _ => "t",
    };

    /// <summary>Reads the short name back.</summary>
    public static SourceType? FromShort(string s) => s switch
    {
        "t" => SourceType.Torrent,
        "u" => SourceType.Usenet,
        "w" => SourceType.WebDl,
        _ => null,
    };

    private static string Key => Plugin.Instance?.Configuration.TorBoxApiKey?.Trim() ?? string.Empty;

    private HttpClient NewClient(string key)
    {
        var c = _httpFactory.CreateClient("PhoenicxTorBox");
        c.Timeout = TimeSpan.FromSeconds(60);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PhoenicxTorBox/1.0");
        return c;
    }

    /// <summary>
    /// The TorBox account behind the saved key: email, plan name, and when the plan runs out.
    /// </summary>
    public async Task<TorBoxAccount> AccountAsync(CancellationToken ct)
    {
        var key = Key;
        if (key.Length == 0)
        {
            throw new InvalidOperationException("Add your TorBox API key first.");
        }

        using var c = NewClient(key);
        using var doc = await GetJsonAsync(c, $"{Base}/user/me", ct).ConfigureAwait(false);
        var acc = new TorBoxAccount();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return acc;
        }

        if (data.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.String)
        {
            acc.Email = email.GetString();
        }

        if (data.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.Number && plan.TryGetInt32(out var n))
        {
            // TorBox's own plan numbers.
            acc.Plan = n switch { 0 => "Free", 1 => "Essential", 2 => "Pro", 3 => "Standard", _ => "Plan " + n };
        }

        if (data.TryGetProperty("premium_expires_at", out var exp) && exp.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(exp.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
        {
            acc.ExpiresUtc = when.UtcDateTime;
        }

        acc.AutoRenews = data.TryGetProperty("is_subscribed", out var sub) && sub.ValueKind == JsonValueKind.True;
        return acc;
    }

    /// <summary>
    /// All finished video files from torrents, usenet and web downloads, and which of the lists
    /// couldn't be read this time.
    /// </summary>
    public async Task<(List<TorBoxFile> Files, List<SourceType> Unread)> GetAllVideoFilesAsync(bool usenet, bool webdl, CancellationToken ct)
    {
        var key = Key;
        if (key.Length == 0)
        {
            throw new InvalidOperationException("Add your TorBox API key in the plugin settings.");
        }

        using var c = NewClient(key);
        var all = new List<TorBoxFile>();
        var unread = new List<SourceType>();

        // Torrents must work; a failing usenet / web list (e.g. not on the plan) is only logged.
        all.AddRange(await GetTypeAsync(c, SourceType.Torrent, ct).ConfigureAwait(false));
        foreach (var (on, type) in new[] { (usenet, SourceType.Usenet), (webdl, SourceType.WebDl) })
        {
            if (!on)
            {
                continue;
            }

            try
            {
                all.AddRange(await GetTypeAsync(c, type, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                unread.Add(type);
                _log.LogWarning("Torvia: could not read {Type} list: {Msg}", PathOf(type), ex.Message);
            }
        }

        return (all, unread);
    }

    private async Task<List<TorBoxFile>> GetTypeAsync(HttpClient c, SourceType type, CancellationToken ct)
    {
        var outList = new List<TorBoxFile>();
        const int limit = 1000;
        var offset = 0;
        while (true)
        {
            var url = $"{Base}/{PathOf(type)}/mylist?bypass_cache=true&offset={offset}&limit={limit}";
            using var doc = await GetJsonAsync(c, url, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data))
            {
                break;
            }

            var items = data.ValueKind switch
            {
                JsonValueKind.Array => data.EnumerateArray().ToList(),
                JsonValueKind.Object => new List<JsonElement> { data },
                _ => new List<JsonElement>(),
            };

            foreach (var it in items)
            {
                if (it.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var ready = IsTrue(it, "download_present") || IsTrue(it, "download_finished") || IsTrue(it, "cached");
                if (!ready || !TryLong(it, "id", out var itemId))
                {
                    continue;
                }

                var itemName = Str(it, "name");
                var tags = ReadTags(it);
                if (!it.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var f in files.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object || !TryLong(f, "id", out var fileId))
                    {
                        continue;
                    }

                    var full = Str(f, "name");
                    var shortName = Str(f, "short_name");
                    if (shortName.Length == 0)
                    {
                        shortName = full.Split('/').Last();
                    }

                    TryLong(f, "size", out var size);
                    var mime = Str(f, "mimetype");
                    var ext = Path.GetExtension(shortName).TrimStart('.');
                    if (SubtitleExt.Contains(ext))
                    {
                        // Subtitles are tiny; anything over 5 MB is not a subtitle.
                        if (size <= 5L * 1024 * 1024)
                        {
                            outList.Add(new TorBoxFile(type, itemId, fileId, shortName, full, itemName, size, tags, true));
                        }

                        continue;
                    }

                    if (!VideoExt.Contains(ext) && !mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Skip samples and tiny extras.
                    if (SampleRx.IsMatch(shortName) && size < 400L * 1024 * 1024)
                    {
                        continue;
                    }

                    if (size > 0 && size < 40L * 1024 * 1024)
                    {
                        continue;
                    }

                    outList.Add(new TorBoxFile(type, itemId, fileId, shortName, full, itemName, size, tags));
                }
            }

            if (items.Count < limit)
            {
                break;
            }

            offset += limit;
        }

        return outList;
    }

    /// <summary>
    /// A fresh direct link (TorBox CDN) for one file. Links are kept for 45 minutes, because
    /// clients ask for playback info several times when starting one video.
    /// </summary>
    public async Task<string> GetStreamLinkAsync(SourceType type, long itemId, long fileId, CancellationToken ct, TimeSpan? maxAge = null, string? viewerIp = null)
    {
        // A link made for one viewer points at the TorBox server closest to them, so links are kept per viewer.
        var cacheKey = $"{ShortOf(type)}:{itemId}:{fileId}:{viewerIp}";
        if (_links.TryGetValue(cacheKey, out var hit) && Fresh(hit.Expires, maxAge))
        {
            return hit.Url;
        }

        var key = Key;
        if (key.Length == 0)
        {
            throw new InvalidOperationException("No TorBox API key set.");
        }

        await _linkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Another request may have fetched it while this one waited.
            if (_links.TryGetValue(cacheKey, out hit) && Fresh(hit.Expires, maxAge))
            {
                return hit.Url;
            }

            return await FetchLinkAsync(key, cacheKey, type, itemId, fileId, viewerIp, ct).ConfigureAwait(false);
        }
        finally
        {
            _linkGate.Release();
        }
    }

    private async Task<string> FetchLinkAsync(string key, string cacheKey, SourceType type, long itemId, long fileId, string? viewerIp, CancellationToken ct)
    {
        using var c = NewClient(key);
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var url = $"{Base}/{PathOf(type)}/requestdl?token={Uri.EscapeDataString(key)}&{IdParamOf(type)}={itemId}&file_id={fileId}&zip_link=false&redirect=false"
                    + (viewerIp is null ? string.Empty : "&user_ip=" + Uri.EscapeDataString(viewerIp));
                using var doc = await GetJsonAsync(c, url, ct).ConfigureAwait(false);
                if (doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String
                    && d.GetString() is { } link && link.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    _links[cacheKey] = (link, DateTime.UtcNow.AddMinutes(45));
                    if (_links.Count > 500)
                    {
                        foreach (var old in _links.Where(kv => kv.Value.Expires < DateTime.UtcNow).ToList())
                        {
                            _links.TryRemove(old.Key, out _);
                        }
                    }

                    return link;
                }

                last = new InvalidOperationException("TorBox did not return a link.");
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or TimeoutException))
            {
                last = ex;
            }

            await Task.Delay(700 * (attempt + 1), ct).ConfigureAwait(false);
        }

        throw last ?? new InvalidOperationException("Could not get a TorBox link.");
    }

    private static bool Fresh(DateTime expires, TimeSpan? maxAge) =>
        expires > DateTime.UtcNow
        && (maxAge is null || expires - TimeSpan.FromMinutes(45) > DateTime.UtcNow - maxAge.Value);

    /// <summary>Downloads a small file (a subtitle) from TorBox.</summary>
    public async Task<byte[]> DownloadSmallAsync(TorBoxFile file, CancellationToken ct)
    {
        var link = await GetStreamLinkAsync(file.Source, file.ItemId, file.FileId, ct).ConfigureAwait(false);
        using var c = _httpFactory.CreateClient("PhoenicxTorBox");
        c.Timeout = TimeSpan.FromSeconds(60);
        using var r = await c.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > 5L * 1024 * 1024)
        {
            throw new InvalidOperationException("File too large for a subtitle.");
        }

        return await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient c, string url, CancellationToken ct)
    {
        HttpResponseMessage answer;
        try
        {
            answer = await c.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // .NET reports a timeout as "cancelled", which callers would take for a request that was
            // given up (and then not fall back to anything).
            throw new TimeoutException("TorBox didn't answer in time.");
        }

        using var r = answer;
        var text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"TorBox returned HTTP {(int)r.StatusCode}.");
        }

        var root = doc.RootElement;
        var failed = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.False;
        if (!r.IsSuccessStatusCode || failed)
        {
            var detail = Str(root, "detail");
            if (detail.Length == 0)
            {
                detail = Str(root, "error");
            }

            doc.Dispose();
            throw new InvalidOperationException("TorBox: " + (detail.Length > 0 ? detail : $"HTTP {(int)r.StatusCode}"));
        }

        return doc;
    }

    /// <summary>The download's TorBox tags (a list, or a comma separated text).</summary>
    private static List<string> ReadTags(JsonElement it)
    {
        var tags = new List<string>();
        if (!it.TryGetProperty("tags", out var t))
        {
            return tags;
        }

        IEnumerable<string> raw = t.ValueKind switch
        {
            JsonValueKind.Array => t.EnumerateArray()
                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty
                    : x.ValueKind == JsonValueKind.Object ? Str(x, "name") : string.Empty),
            JsonValueKind.String => (t.GetString() ?? string.Empty).Split(','),
            _ => Array.Empty<string>(),
        };
        foreach (var r in raw)
        {
            var v = r.Trim();
            if (v.Length > 0 && !tags.Contains(v, StringComparer.OrdinalIgnoreCase))
            {
                tags.Add(v);
            }
        }

        return tags;
    }

    private static bool IsTrue(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;

    private static bool TryLong(JsonElement e, string name, out long value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out var v))
        {
            return false;
        }

        if (v.ValueKind == JsonValueKind.Number)
        {
            return v.TryGetInt64(out value) || (v.TryGetDouble(out var dbl) && (value = (long)dbl) >= 0);
        }

        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out value);
    }
}

/// <summary>What TorBox says about the account behind the API key.</summary>
public sealed class TorBoxAccount
{
    /// <summary>Gets or sets the account email.</summary>
    public string? Email { get; set; }

    /// <summary>Gets or sets the plan name (Free, Essential, Standard, Pro).</summary>
    public string? Plan { get; set; }

    /// <summary>Gets or sets when the paid plan runs out (UTC).</summary>
    public DateTime? ExpiresUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether the plan renews by itself.</summary>
    public bool AutoRenews { get; set; }
}
