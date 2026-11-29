using System.Text.RegularExpressions;

namespace Lumina.Server.Services;

public record ParsedMediaFilename(
    string Title,
    int? Year,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber);

public static partial class MediaFilenameParser
{
    // Standard S01E02 / 1x02 pattern
    [GeneratedRegex(@"(?i)^(?<series>.+?)[.\s_-]+(?:S(?<season>\d{1,2})E(?<episode>\d{1,4})|(?<season2>\d{1,2})x(?<episode2>\d{1,4}))(?:[.\s_-]+(?<epTitle>.*))?$")]
    private static partial Regex StandardTvPattern();

    // General episode marker: "Episode 58", "Ep 58", "Ep. 58", "E58", "- 58 -", or leading "058 - Title"
    [GeneratedRegex(@"(?i)(?:(?:^|[.\s_-]+)(?:episode|ep\.?)\s*(?<ep1>\d{1,4})|(?:\s-\s)(?<ep2>\d{1,4})(?:\s-\s|\s*$)|^(?<ep3>\d{1,4})\s*[-._\s]+)")]
    private static partial Regex GeneralEpisodePattern();

    // Season folder: "Season 2", "S02", "Series 2", "Part 2", "Cour 2"
    [GeneratedRegex(@"(?i)^(?:season|s|series|part|cour)\s*0*(?<season>\d{1,2})\b")]
    private static partial Regex SeasonFolderPattern();

    // Movie with year: Movie.Name.2020.1080p or Movie Name (2020)
    [GeneratedRegex(@"(?i)^(?<title>.+?)[.\s_-]+\(?(?<year>(?:19|20)\d{2})\)?(?:[.\s_-].*)?$")]
    private static partial Regex MovieYearPattern();

    // Bracketed fansub/release groups like [SubsPlease], (1080p), [HEVC]
    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex SquareBracketPattern();

    // Common release tags to strip from titles
    [GeneratedRegex(@"(?i)\b(2160p|1080p|720p|480p|4k|uhd|hdr|hdr10|bluray|blu-ray|bdrip|webrip|web-dl|webdl|hdtv|dvdrip|x264|x265|h264|h265|hevc|av1|aac|ac3|dts|remux|proper|repack|10bit)\b.*$")]
    private static partial Regex ReleaseTagPattern();

    [GeneratedRegex(@"[\._]+")]
    private static partial Regex SeparatorPattern();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpacePattern();

    public static ParsedMediaFilename Parse(
        string filePath,
        bool isTvLibrary,
        string? libraryRootPath = null,
        int fallbackEpisodeIndex = 1)
    {
        var rawName = Path.GetFileNameWithoutExtension(filePath);
        var strippedName = SquareBracketPattern().Replace(rawName, " ").Trim();

        // 1. Explicit SxxExx / 1x02 pattern
        var stdMatch = StandardTvPattern().Match(strippedName);
        if (stdMatch.Success)
        {
            var seriesFromName = CleanTitle(stdMatch.Groups["series"].Value);
            var season = int.Parse(stdMatch.Groups["season"].Success ? stdMatch.Groups["season"].Value : stdMatch.Groups["season2"].Value);
            var episode = int.Parse(stdMatch.Groups["episode"].Success ? stdMatch.Groups["episode"].Value : stdMatch.Groups["episode2"].Value);
            var epTitle = CleanTitle(stdMatch.Groups["epTitle"].Value);

            var (folderSeries, folderSeason) = InferSeriesAndSeasonFromFolders(filePath, libraryRootPath);
            var seriesTitle = !string.IsNullOrWhiteSpace(seriesFromName) ? seriesFromName : folderSeries ?? "Unknown Series";
            if (string.IsNullOrWhiteSpace(epTitle)) epTitle = $"Episode {episode}";

            return new ParsedMediaFilename(epTitle, null, seriesTitle, season > 0 ? season : folderSeason ?? 1, episode);
        }

        // 2. Folder-first + general natural-order parsing for TV Libraries (works for anime, documentaries, any naming!)
        if (isTvLibrary)
        {
            var (folderSeries, folderSeason) = InferSeriesAndSeasonFromFolders(filePath, libraryRootPath);
            var season = folderSeason ?? 1;
            var episode = fallbackEpisodeIndex;
            var epTitle = CleanTitle(strippedName);
            var seriesTitle = folderSeries;

            var epMatch = GeneralEpisodePattern().Match(strippedName);
            if (epMatch.Success)
            {
                var epStr = epMatch.Groups["ep1"].Success ? epMatch.Groups["ep1"].Value
                          : epMatch.Groups["ep2"].Success ? epMatch.Groups["ep2"].Value
                          : epMatch.Groups["ep3"].Value;
                if (int.TryParse(epStr, out var parsedEp))
                    episode = parsedEp;

                var before = CleanTitle(strippedName[..epMatch.Index]);
                var after = CleanTitle(strippedName[(epMatch.Index + epMatch.Length)..]);

                // If files sit directly in the library root, use the prefix before "Episode X" as series name if present
                if (string.IsNullOrWhiteSpace(seriesTitle) && !string.IsNullOrWhiteSpace(before))
                    seriesTitle = before;

                epTitle = !string.IsNullOrWhiteSpace(after)
                    ? after
                    : $"Episode {episode}";
            }
            else if (!string.IsNullOrWhiteSpace(seriesTitle) &&
                     epTitle.StartsWith(seriesTitle, StringComparison.OrdinalIgnoreCase) &&
                     epTitle.Length > seriesTitle.Length + 2)
            {
                epTitle = epTitle[seriesTitle.Length..].Trim(' ', '-', '_', ':');
            }

            if (string.IsNullOrWhiteSpace(seriesTitle))
            {
                seriesTitle = CleanTitle(Directory.GetParent(filePath)?.Name ?? "Unknown Series");
            }
            if (string.IsNullOrWhiteSpace(epTitle))
                epTitle = $"Episode {episode}";

            return new ParsedMediaFilename(epTitle, null, seriesTitle, season, episode);
        }

        // 3. Movie library parsing
        var movieMatch = MovieYearPattern().Match(strippedName);
        if (movieMatch.Success)
        {
            var title = CleanTitle(movieMatch.Groups["title"].Value);
            var year = int.Parse(movieMatch.Groups["year"].Value);
            return new ParsedMediaFilename(title, year, null, null, null);
        }

        return new ParsedMediaFilename(CleanTitle(strippedName), null, null, null, null);
    }

    private static (string? SeriesTitle, int? SeasonNumber) InferSeriesAndSeasonFromFolders(string filePath, string? libraryRootPath)
    {
        var fileDir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(fileDir)) return (null, null);

        if (!string.IsNullOrWhiteSpace(libraryRootPath))
        {
            var rel = Path.GetRelativePath(libraryRootPath, fileDir);
            if (rel != "." && !rel.StartsWith("..", StringComparison.Ordinal))
            {
                var segments = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length >= 1)
                {
                    var seriesName = CleanTitle(segments[0]);
                    int? season = null;
                    if (segments.Length >= 2)
                    {
                        var sm = SeasonFolderPattern().Match(segments[1]);
                        if (sm.Success && int.TryParse(sm.Groups["season"].Value, out var sNum))
                            season = sNum;
                    }
                    return (seriesName, season);
                }
            }
            // File sits directly inside the library root (no subfolder): let filename prefix win if present, else caller falls back to root folder name
            return (null, null);
        }

        // No libraryRootPath supplied: inspect immediate parent and grandparent
        var parent = Directory.GetParent(filePath);
        if (parent is null) return (null, null);

        var seasonMatch = SeasonFolderPattern().Match(parent.Name);
        if (seasonMatch.Success && int.TryParse(seasonMatch.Groups["season"].Value, out var sn) && parent.Parent is not null)
            return (CleanTitle(parent.Parent.Name), sn);

        return (CleanTitle(parent.Name), null);
    }

    private static string CleanTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = SquareBracketPattern().Replace(raw, " ");
        s = SeparatorPattern().Replace(s, " ");
        s = ReleaseTagPattern().Replace(s, string.Empty);
        s = s.Trim(' ', '-', '_', '.', '[', ']', '(', ')', ':');
        s = MultiSpacePattern().Replace(s, " ");
        return s.Trim();
    }
}
