using System.Collections.Concurrent;
using System.Text.Json;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using PhoenicxTorBox.TorBox;

namespace PhoenicxTorBox.Library;

/// <summary>What ffprobe found in one video file.</summary>
public sealed class ProbeResult
{
    /// <summary>Gets or sets the resolution ("2160p", "1080p" …).</summary>
    public string? Resolution { get; set; }

    /// <summary>Gets or sets the dynamic range ("DV HDR10", "HDR10+", "HLG" …), or null for SDR.</summary>
    public string? Hdr { get; set; }

    /// <summary>Gets or sets the video bit depth (8, 10, 12).</summary>
    public int? BitDepth { get; set; }

    /// <summary>Gets or sets the video codec ("HEVC", "H.264", "AV1" …).</summary>
    public string? Codec { get; set; }

    /// <summary>Gets or sets the audio languages ("Mal", "Tam", "Eng" …).</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>Gets or sets when the file was read.</summary>
    public DateTime When { get; set; }
}

/// <summary>
/// Reads the real video details (resolution, HDR, bit depth, codec, audio languages) of files added
/// by magnet link or .torrent file, with Jellyfin's own ffprobe. Only the start of the file is read
/// from TorBox (a few MB). Each file is read once; the result is kept in torvia-probe/probes.json.
/// </summary>
public sealed class MediaProbe
{
    private const int MaxPerSync = 30;
    private const int MaxFailures = 3;

    private static readonly Dictionary<string, string> LangFix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zho"] = "Chi", ["deu"] = "Ger", ["fra"] = "Fre", ["nld"] = "Dut", ["fas"] = "Per", ["ces"] = "Cze", ["ron"] = "Rum",
    };

    private readonly IMediaEncoder _encoder;
    private readonly TorBoxClient _torbox;
    private readonly ILogger<MediaProbe> _log;
    private readonly ConcurrentDictionary<string, int> _failures = new();
    private readonly object _lock = new();
    private Dictionary<string, ProbeResult>? _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaProbe"/> class.
    /// </summary>
    public MediaProbe(IMediaEncoder encoder, TorBoxClient torbox, ILogger<MediaProbe> log)
    {
        _encoder = encoder;
        _torbox = torbox;
        _log = log;
    }

    private static string FilePath => Path.Combine(Plugin.Instance!.DataPath, "torvia-probe", "probes.json");

    /// <summary>The key of one TorBox file.</summary>
    public static string KeyOf(TorBoxFile f) => $"{TorBoxClient.ShortOf(f.Source)}:{f.ItemId}:{f.FileId}";

    /// <summary>What was found earlier for this file, if it was read.</summary>
    public ProbeResult? Get(TorBoxFile f)
    {
        lock (_lock)
        {
            return Cache().TryGetValue(KeyOf(f), out var r) ? r : null;
        }
    }

    /// <summary>
    /// Reads the files not read yet (at most 30 per sync, two at a time), and forgets files that
    /// are no longer in TorBox.
    /// </summary>
    public async Task ProbeMissingAsync(IReadOnlyCollection<TorBoxFile> files, ISet<string> aliveKeys, CancellationToken ct)
    {
        List<TorBoxFile> todo;
        lock (_lock)
        {
            var cache = Cache();
            var gone = cache.Keys.Where(k => !aliveKeys.Contains(k)).ToList();
            foreach (var k in gone)
            {
                cache.Remove(k);
            }

            if (gone.Count > 0)
            {
                Save();
            }

            todo = files
                .Where(f => !cache.ContainsKey(KeyOf(f)) && _failures.GetValueOrDefault(KeyOf(f)) < MaxFailures)
                .DistinctBy(KeyOf)
                .Take(MaxPerSync)
                .ToList();
        }

        if (todo.Count == 0)
        {
            return;
        }

        using var gate = new SemaphoreSlim(2, 2);
        var tasks = todo.Select(async f =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var r = await ProbeAsync(f, ct).ConfigureAwait(false);
                lock (_lock)
                {
                    Cache()[KeyOf(f)] = r;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var n = _failures.AddOrUpdate(KeyOf(f), 1, (_, v) => v + 1);
                _log.LogWarning("Torvia: could not read video details of {Name} (try {N}): {Error}", f.FileName, n, ex.Message);
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        lock (_lock)
        {
            Save();
        }

        _log.LogInformation("Torvia: read video details of {Count} file(s)", todo.Count);
    }

    private async Task<ProbeResult> ProbeAsync(TorBoxFile f, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(90));
        var link = await _torbox.GetStreamLinkAsync(f.Source, f.ItemId, f.FileId, cts.Token).ConfigureAwait(false);
        var info = await _encoder.GetMediaInfo(
            new MediaInfoRequest
            {
                MediaSource = new MediaSourceInfo
                {
                    Id = KeyOf(f),
                    Path = link,
                    Protocol = MediaBrowser.Model.MediaInfo.MediaProtocol.Http,
                },
                MediaType = DlnaProfileType.Video,
                ExtractChapters = false,
            },
            cts.Token).ConfigureAwait(false);

        var streams = info.MediaStreams ?? Array.Empty<MediaStream>();
        var video = streams.Where(s => s.Type == MediaStreamType.Video && !s.IsExternal)
            .OrderByDescending(s => (s.Width ?? 0) * (s.Height ?? 0))
            .FirstOrDefault() ?? throw new InvalidOperationException("no video stream found");

        var r = new ProbeResult
        {
            Resolution = ResolutionOf(video.Width ?? 0, video.Height ?? 0),
            Hdr = HdrOf(video.VideoRangeType),
            BitDepth = video.BitDepth,
            Codec = CodecOf(video.Codec),
            When = DateTime.UtcNow,
        };

        foreach (var a in streams.Where(s => s.Type == MediaStreamType.Audio))
        {
            var lang = LangOf(a.Language);
            if (lang != null && !r.Languages.Contains(lang))
            {
                r.Languages.Add(lang);
            }
        }

        return r;
    }

    private static string? ResolutionOf(int w, int h)
    {
        if (w <= 0 && h <= 0)
        {
            return null;
        }

        // Width first: wide films are cropped in height (1920×800 is still 1080p).
        if (w >= 3000 || h >= 1700)
        {
            return "2160p";
        }

        if (w >= 1700 || h >= 900)
        {
            return "1080p";
        }

        if (w >= 1100 || h >= 650)
        {
            return "720p";
        }

        return h >= 500 ? "576p" : "480p";
    }

    private static string? HdrOf(VideoRangeType t) => t switch
    {
        VideoRangeType.HDR10 => "HDR10",
        VideoRangeType.HDR10Plus => "HDR10+",
        VideoRangeType.HLG => "HLG",
        VideoRangeType.DOVIWithHDR10 => "DV HDR10",
        VideoRangeType.DOVIWithHDR10Plus or VideoRangeType.DOVIWithELHDR10Plus => "DV HDR10+",
        VideoRangeType.DOVIWithHLG => "DV HLG",
        VideoRangeType.DOVI or VideoRangeType.DOVIWithSDR or VideoRangeType.DOVIWithEL or VideoRangeType.DOVIInvalid => "DV",
        _ => null,
    };

    private static string? CodecOf(string? c) => (c ?? string.Empty).ToLowerInvariant() switch
    {
        "" => null,
        "hevc" or "h265" => "HEVC",
        "h264" or "avc" => "H.264",
        "av1" => "AV1",
        "vp9" => "VP9",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "XviD",
        var other => other.ToUpperInvariant(),
    };

    private static string? LangOf(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        code = code.Trim();
        if (code.Length != 3 || code is "und" or "mis" or "zxx" or "mul")
        {
            return null;
        }

        return LangFix.TryGetValue(code, out var fixedName)
            ? fixedName
            : char.ToUpperInvariant(code[0]) + code[1..].ToLowerInvariant();
    }

    private Dictionary<string, ProbeResult> Cache()
    {
        if (_cache != null)
        {
            return _cache;
        }

        try
        {
            if (File.Exists(FilePath))
            {
                _cache = JsonSerializer.Deserialize<Dictionary<string, ProbeResult>>(File.ReadAllText(FilePath));
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Torvia: could not read the saved video details");
        }

        return _cache ??= new Dictionary<string, ProbeResult>(StringComparer.Ordinal);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cache ?? new Dictionary<string, ProbeResult>()));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Torvia: could not save video details");
        }
    }
}
