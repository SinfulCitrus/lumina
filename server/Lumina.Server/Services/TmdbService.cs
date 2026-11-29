using System.Text.Json;

namespace Lumina.Server.Services;

public record TmdbMetadata(
    int TmdbId,
    string Title,
    string? Overview,
    int? Year,
    double? Rating,
    string? PosterLocalPath,
    string? BackdropLocalPath,
    List<string> Genres);

public class TmdbService
{
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly ILogger<TmdbService> _logger;

    private static readonly Dictionary<int, string> GenreMap = new()
    {
        [28] = "Action", [12] = "Adventure", [16] = "Animation", [35] = "Comedy",
        [80] = "Crime", [99] = "Documentary", [18] = "Drama", [10751] = "Family",
        [14] = "Fantasy", [36] = "History", [27] = "Horror", [10402] = "Music",
        [9648] = "Mystery", [10749] = "Romance", [878] = "Sci-Fi", [53] = "Thriller",
        [10752] = "War", [37] = "Western", [10759] = "Action & Adventure", [10765] = "Sci-Fi & Fantasy"
    };

    public TmdbService(HttpClient http, SettingsService settings, ILogger<TmdbService> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public async Task<TmdbMetadata?> SearchMovieAsync(string title, int? year, Guid itemId, CancellationToken ct = default)
    {
        var cfg = await _settings.GetSettingsAsync();
        if (string.IsNullOrWhiteSpace(cfg.TmdbApiKey)) return null;

        try
        {
            var url = $"https://api.themoviedb.org/3/search/movie?api_key={Uri.EscapeDataString(cfg.TmdbApiKey)}&query={Uri.EscapeDataString(title)}";
            if (year.HasValue) url += $"&year={year.Value}";
            return await FetchFirstResultAsync(url, isTv: false, itemId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "TMDB movie lookup failed for {Title}", title);
            return null;
        }
    }

    public async Task<TmdbMetadata?> SearchTvAsync(string title, Guid seriesId, CancellationToken ct = default)
    {
        var cfg = await _settings.GetSettingsAsync();
        if (string.IsNullOrWhiteSpace(cfg.TmdbApiKey)) return null;

        try
        {
            var url = $"https://api.themoviedb.org/3/search/tv?api_key={Uri.EscapeDataString(cfg.TmdbApiKey)}&query={Uri.EscapeDataString(title)}";
            return await FetchFirstResultAsync(url, isTv: true, seriesId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "TMDB TV lookup failed for {Title}", title);
            return null;
        }
    }

    private async Task<TmdbMetadata?> FetchFirstResultAsync(string url, bool isTv, Guid entityId, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
            return null;

        var first = results[0];
        var tmdbId = first.GetProperty("id").GetInt32();
        var name = first.TryGetProperty(isTv ? "name" : "title", out var tProp) ? tProp.GetString() ?? "" : "";
        var overview = first.TryGetProperty("overview", out var ovProp) ? ovProp.GetString() : null;
        var rating = first.TryGetProperty("vote_average", out var rProp) && rProp.ValueKind == JsonValueKind.Number
            ? Math.Round(rProp.GetDouble(), 1)
            : (double?)null;

        int? year = null;
        var dateKey = isTv ? "first_air_date" : "release_date";
        if (first.TryGetProperty(dateKey, out var dProp))
        {
            var ds = dProp.GetString();
            if (!string.IsNullOrEmpty(ds) && ds.Length >= 4 && int.TryParse(ds[..4], out var y))
                year = y;
        }

        var genres = new List<string>();
        if (first.TryGetProperty("genre_ids", out var gProp) && gProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in gProp.EnumerateArray())
            {
                if (g.TryGetInt32(out var gid) && GenreMap.TryGetValue(gid, out var gName))
                    genres.Add(gName);
            }
        }

        string? posterLocal = null;
        if (first.TryGetProperty("poster_path", out var pProp) && !string.IsNullOrWhiteSpace(pProp.GetString()))
        {
            var dest = Path.Combine(_settings.ImagesDir, $"{entityId}_poster.jpg");
            if (await DownloadImageAsync($"https://image.tmdb.org/t/p/w500{pProp.GetString()}", dest, ct))
                posterLocal = dest;
        }

        string? backdropLocal = null;
        if (first.TryGetProperty("backdrop_path", out var bProp) && !string.IsNullOrWhiteSpace(bProp.GetString()))
        {
            var dest = Path.Combine(_settings.ImagesDir, $"{entityId}_backdrop.jpg");
            if (await DownloadImageAsync($"https://image.tmdb.org/t/p/w1280{bProp.GetString()}", dest, ct))
                backdropLocal = dest;
        }

        return new TmdbMetadata(tmdbId, name, overview, year, rating, posterLocal, backdropLocal, genres);
    }

    private async Task<bool> DownloadImageAsync(string url, string destinationPath, CancellationToken ct)
    {
        try
        {
            var bytes = await _http.GetByteArrayAsync(url, ct);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await File.WriteAllBytesAsync(destinationPath, bytes, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
