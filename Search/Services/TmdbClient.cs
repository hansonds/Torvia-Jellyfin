using MediaBrowser.Common.Net;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Plugin = PhoenicxTorBox.Plugin;

namespace TorviaSearch.Services;

/// <summary>Talks to TMDB. Uses the server's HTTP(S)_PROXY settings, if any, like the rest of Jellyfin.</summary>
public class TmdbClient
{
    private const string Base = "https://api.themoviedb.org/3";
    private const string Img = "https://image.tmdb.org/t/p/";

    /// <summary>TMDB's code for a picture without text ("no language").</summary>
    private const string NoText = "xx";

    /// <summary>Where trailers are looked for, after the title's own language.</summary>
    private static readonly string[] TrailerLanguages = { "en", "ml", "ta", "hi", "te", "kn" };

    private readonly IHttpClientFactory _http;
    private readonly ConcurrentDictionary<string, int> _imdbIds = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="TmdbClient"/> class.</summary>
    public TmdbClient(IHttpClientFactory http) => _http = http;

    /// <summary>Searches by name, TMDB number, TMDB link, IMDb id or IMDb link.</summary>
    public async Task<List<TitleResult>> SearchAsync(string query, CancellationToken ct)
    {
        query = query.Trim();
        var results = new List<TitleResult>();
        if (query.Length == 0)
        {
            return results;
        }

        // TMDB link: themoviedb.org/movie/603-the-matrix or /tv/340453
        var link = Regex.Match(query, @"themoviedb\.org/(movie|tv)/(\d+)", RegexOptions.IgnoreCase);
        if (link.Success)
        {
            var one = await GetBasicAsync(link.Groups[1].Value.ToLowerInvariant(), int.Parse(link.Groups[2].Value, CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            if (one != null)
            {
                results.Add(one);
            }

            return results;
        }

        // IMDb id or link
        var imdb = Regex.Match(query, @"\b(tt\d{5,10})\b", RegexOptions.IgnoreCase);
        if (imdb.Success)
        {
            using var doc = await GetAsync($"/find/{imdb.Groups[1].Value.ToLowerInvariant()}?external_source=imdb_id", ct).ConfigureAwait(false);
            foreach (var (prop, type) in new[] { ("movie_results", "movie"), ("tv_results", "tv") })
            {
                if (doc.RootElement.TryGetProperty(prop, out var arr))
                {
                    results.AddRange(arr.EnumerateArray().Select(e => Map(e, type)));
                }
            }

            return results;
        }

        // Plain number: try both a movie and a TV id
        if (Regex.IsMatch(query, @"^\d{1,9}$"))
        {
            var id = int.Parse(query, CultureInfo.InvariantCulture);
            var movie = GetBasicAsync("movie", id, ct);
            var tv = GetBasicAsync("tv", id, ct);
            foreach (var r in await Task.WhenAll(movie, tv).ConfigureAwait(false))
            {
                if (r != null)
                {
                    results.Add(r);
                }
            }

            if (results.Count > 0)
            {
                return results;
            }
        }

        // Name (optionally "Name 2021")
        var q = query;
        string yearPart = string.Empty;
        var y = Regex.Match(query, @"^(.*\S)\s+\(?((?:19|20)\d{2})\)?$");
        if (y.Success)
        {
            q = y.Groups[1].Value;
            yearPart = y.Groups[2].Value;
        }

        using (var doc = await GetAsync($"/search/multi?include_adult=false&query={Uri.EscapeDataString(q)}", ct).ConfigureAwait(false))
        {
            foreach (var e in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                var mt = e.TryGetProperty("media_type", out var m) ? m.GetString() : null;
                if (mt is "movie" or "tv")
                {
                    results.Add(Map(e, mt));
                }
            }
        }

        if (yearPart.Length > 0)
        {
            var yr = int.Parse(yearPart, CultureInfo.InvariantCulture);
            results = results.OrderBy(r => r.Year == yr ? 0 : 1).ToList();
        }

        return results.Take(20).ToList();
    }

    /// <summary>Gets a title with IMDb id and (for TV) seasons.</summary>
    public async Task<TitleDetails?> GetDetailsAsync(string type, int id, CancellationToken ct)
    {
        type = type == "tv" ? "tv" : "movie";
        JsonDocument doc;
        try
        {
            doc = await GetAsync($"/{type}/{id}?append_to_response=external_ids", ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            var d = new TitleDetails { Title = Map(root, type) };
            if (root.TryGetProperty("external_ids", out var ext) && ext.TryGetProperty("imdb_id", out var im) && im.ValueKind == JsonValueKind.String)
            {
                d.ImdbId = im.GetString();
            }
            else if (root.TryGetProperty("imdb_id", out var im2) && im2.ValueKind == JsonValueKind.String)
            {
                d.ImdbId = im2.GetString();
            }

            if (type == "tv" && root.TryGetProperty("seasons", out var seasons))
            {
                foreach (var s in seasons.EnumerateArray())
                {
                    var n = s.GetProperty("season_number").GetInt32();
                    var count = s.TryGetProperty("episode_count", out var ec) && ec.ValueKind == JsonValueKind.Number ? ec.GetInt32() : 0;
                    if (n < 1 || count < 1)
                    {
                        continue; // skip "Specials" and empty seasons
                    }

                    d.Seasons.Add(new SeasonInfo
                    {
                        Season = n,
                        Name = Str(s, "name") ?? $"Season {n}",
                        Episodes = count,
                        Year = YearOf(Str(s, "air_date")),
                    });
                }
            }

            return d;
        }
    }

    /// <summary>The TMDB id of a library item; found through its IMDb id when it has no TMDB id. Null when unknown.</summary>
    public async Task<int?> FindIdAsync(string type, string? tmdbId, string? imdbId, CancellationToken ct)
    {
        if (int.TryParse(tmdbId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            return id;
        }

        imdbId = imdbId?.Trim().ToLowerInvariant();
        if (imdbId is null || !Regex.IsMatch(imdbId, @"^tt\d{5,10}$"))
        {
            return null;
        }

        var key = type + ":" + imdbId;
        if (_imdbIds.TryGetValue(key, out id))
        {
            return id;
        }

        try
        {
            using var doc = await GetAsync($"/find/{imdbId}?external_source=imdb_id", ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty(type == "tv" ? "tv_results" : "movie_results", out var found)
                && found.ValueKind == JsonValueKind.Array
                && found.GetArrayLength() > 0)
            {
                return _imdbIds[key] = found[0].GetProperty("id").GetInt32();
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Unknown to TMDB.
        }

        return null;
    }

    /// <summary>
    /// Finds a YouTube trailer: in the title's own language, then English and the Indian languages.
    /// A teaser is used only when none of them has a trailer. Null when there is nothing.
    /// </summary>
    public async Task<TrailerInfo?> GetTrailerAsync(string type, int id, CancellationToken ct)
    {
        type = type == "tv" ? "tv" : "movie";
        try
        {
            using var doc = await GetAsync($"/{type}/{id}?append_to_response=videos&include_video_language={string.Join(',', TrailerLanguages)}", ct).ConfigureAwait(false);
            var videos = doc.RootElement.TryGetProperty("videos", out var v) ? ReadVideos(v) : new List<TrailerInfo>();
            var original = Str(doc.RootElement, "original_language") ?? string.Empty;
            if (original.Length > 0 && !TrailerLanguages.Contains(original, StringComparer.OrdinalIgnoreCase))
            {
                // Another language (Korean, French …): not in the first answer, so ask for it.
                using var own = await GetAsync($"/{type}/{id}/videos?include_video_language={Uri.EscapeDataString(original)}", ct).ConfigureAwait(false);
                videos.AddRange(ReadVideos(own.RootElement));
            }

            var order = TrailerLanguages.Prepend(original).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new[] { "Trailer", "Teaser" }
                .SelectMany(kind => order.Select(lang => videos
                    .Where(x => x.Type == kind && x.Language.Equals(lang, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => x.Official)
                    .ThenByDescending(x => x.Published, StringComparer.Ordinal)
                    .FirstOrDefault()))
                .FirstOrDefault(x => x != null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// All posters, backdrops and logos of a title, best first: the library's language, English,
    /// without text, the title's own language, then the rest; within a language the best liked.
    /// Backdrops without text come first. For Indian titles the title's own and the other Indian
    /// languages come right after English or, with <paramref name="bestRated"/>, the best liked
    /// picture comes first whichever of these languages it is in.
    /// </summary>
    public async Task<TitleImages> GetImagesAsync(string type, int id, string? language, bool bestRated, CancellationToken ct)
    {
        type = type == "tv" ? "tv" : "movie";
        try
        {
            // Without a language, TMDB lists the images of all languages.
            using var doc = await GetAsync($"/{type}/{id}?append_to_response=images", ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var original = Str(root, "original_language") ?? string.Empty;
            var indian = original != "en" && TrailerLanguages.Contains(original);
            var order = (indian ? new[] { language ?? string.Empty, "en", original }.Concat(TrailerLanguages) : new[] { language ?? string.Empty, "en", NoText, original })
                .Where(l => l.Length > 0)
                .Select(l => l.Split('-')[0].ToLowerInvariant())
                .Distinct()
                .ToList();
            bestRated &= indian;
            List<string> Read(JsonElement all, string kind) => ReadImages(all, kind, order, kind == "backdrops", bestRated);
            return root.TryGetProperty("images", out var images)
                ? new TitleImages(Read(images, "posters"), Read(images, "backdrops"), Read(images, "logos"), bestRated)
                : TitleImages.None;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return TitleImages.None;
        }
    }

    private static List<string> ReadImages(JsonElement images, string kind, List<string> order, bool textlessFirst, bool bestRated)
    {
        if (!images.TryGetProperty(kind, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return new List<string>();
        }

        int Rank(string? lang)
        {
            lang = string.IsNullOrEmpty(lang) ? NoText : lang.ToLowerInvariant();
            if (bestRated)
            {
                // English, the Indian languages and no text are equal; a Japanese poster is a last resort.
                return lang == NoText || order.Contains(lang) ? 0 : 1;
            }

            if (lang == NoText && textlessFirst)
            {
                return -1;
            }

            var i = order.IndexOf(lang);
            return i >= 0 ? i : lang == NoText ? order.Count : order.Count + 1;
        }

        static double Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        // Rating and number of votes together: each image starts with 10 votes of 1, so a few likes
        // don't beat a picture that many people like. The start is that low because TMDB's image
        // ratings are: one like gives 3.3, a like and a dislike 1.75, one dislike 0.2. A picture
        // without votes then comes after the liked ones and before the disliked ones.
        static double Score(JsonElement e) =>
            ((Num(e, "vote_average") * Num(e, "vote_count")) + 10) / (Num(e, "vote_count") + 10);

        // SVG logos come last; TMDB also serves them as PNG under the same name.
        return arr.EnumerateArray()
            .Where(e => Str(e, "file_path") is { } p && Regex.IsMatch(p, @"^/[\w.-]+$"))
            .OrderBy(e => Str(e, "file_path")!.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => Rank(Str(e, "iso_639_1")))
            .ThenByDescending(Score)
            .ThenByDescending(e => Num(e, "width"))
            .Select(e => Img + "original" + Regex.Replace(Str(e, "file_path")!, @"\.svg$", ".png", RegexOptions.IgnoreCase))
            .ToList();
    }

    private static List<TrailerInfo> ReadVideos(JsonElement videos)
    {
        var list = new List<TrailerInfo>();
        if (videos.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in results.EnumerateArray())
            {
                // The key goes into a link: only what a YouTube id can hold.
                if (Str(e, "site") == "YouTube" && Str(e, "key") is { } key && Regex.IsMatch(key, "^[A-Za-z0-9_-]{6,20}$"))
                {
                    list.Add(new TrailerInfo(
                        key,
                        Str(e, "name") ?? "Trailer",
                        Str(e, "type") ?? string.Empty,
                        Str(e, "iso_639_1") ?? string.Empty,
                        e.TryGetProperty("official", out var o) && o.ValueKind == JsonValueKind.True,
                        Str(e, "published_at") ?? string.Empty));
                }
            }
        }

        return list;
    }

    private async Task<TitleResult?> GetBasicAsync(string type, int id, CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync($"/{type}/{id}", ct).ConfigureAwait(false);
            return Map(doc.RootElement, type);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static TitleResult Map(JsonElement e, string type)
    {
        var title = type == "tv" ? Str(e, "name") ?? Str(e, "original_name") : Str(e, "title") ?? Str(e, "original_title");
        var date = type == "tv" ? Str(e, "first_air_date") : Str(e, "release_date");
        var poster = Str(e, "poster_path");
        var back = Str(e, "backdrop_path");
        return new TitleResult
        {
            Type = type,
            TmdbId = e.GetProperty("id").GetInt32(),
            Title = title ?? "?",
            Year = YearOf(date),
            Overview = Str(e, "overview") ?? string.Empty,
            Poster = string.IsNullOrEmpty(poster) ? null : Img + "w342" + poster,
            Backdrop = string.IsNullOrEmpty(back) ? null : Img + "w780" + back,
            Rating = e.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? Math.Round(v.GetDouble(), 1) : null,
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? YearOf(string? date) =>
        date != null && date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

    private async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        var key = Plugin.Instance?.Configuration.TmdbApiKey?.Trim() ?? string.Empty;
        if (key.Length == 0)
        {
            throw new InvalidOperationException("The TMDB API key is not set in Torvia Search settings.");
        }

        var url = Base + path;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);

        // A v4 "read access token" is a long JWT; a v3 key is 32 hex characters.
        if (key.StartsWith("ey", StringComparison.Ordinal) && key.Length > 60)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        else
        {
            req.RequestUri = new Uri(url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key));
        }

        var c = _http.CreateClient(NamedClient.Default);
        using var res = await c.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"TMDB answered {(int)res.StatusCode}", null, res.StatusCode);
        }

        var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }
}

/// <summary>One YouTube video of a title on TMDB.</summary>
public sealed record TrailerInfo(string Key, string Name, string Type, string Language, bool Official, string Published);

/// <summary>Image links of a title on TMDB, best first.</summary>
public sealed record TitleImages(List<string> Posters, List<string> Backdrops, List<string> Logos, bool IsBestRated)
{
    /// <summary>Gets an empty set.</summary>
    public static TitleImages None => new(new List<string>(), new List<string>(), new List<string>(), false);
}
