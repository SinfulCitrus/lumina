using System.Text;
using System.Text.RegularExpressions;

namespace Lumina.Server.Services;

/// <summary>
/// Natural alphanumeric comparer so "Episode 2" sorts before "Episode 10".
/// </summary>
public sealed partial class NaturalStringComparer : IComparer<string?>
{
    public static readonly NaturalStringComparer Instance = new();

    [GeneratedRegex(@"(\d+|\D+)")]
    private static partial Regex ChunkRegex();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var xMatches = ChunkRegex().Matches(x);
        var yMatches = ChunkRegex().Matches(y);
        var count = Math.Min(xMatches.Count, yMatches.Count);

        for (int i = 0; i < count; i++)
        {
            var xs = xMatches[i].Value;
            var ys = yMatches[i].Value;

            if (char.IsDigit(xs[0]) && char.IsDigit(ys[0]) &&
                long.TryParse(xs, out var xn) && long.TryParse(ys, out var yn))
            {
                var cmp = xn.CompareTo(yn);
                if (cmp != 0) return cmp;
            }
            else
            {
                var cmp = StringComparer.OrdinalIgnoreCase.Compare(xs, ys);
                if (cmp != 0) return cmp;
            }
        }

        return xMatches.Count.CompareTo(yMatches.Count);
    }
}

/// <summary>
/// Relevance-ranked multi-token + typo-tolerant fuzzy search across title, series, folder path, filename, year, and genres.
/// </summary>
public static class MediaSearchMatcher
{
    public static double Score(string query, params string?[] fields)
    {
        var normQuery = Normalize(query);
        if (string.IsNullOrEmpty(normQuery)) return 1.0;

        var queryTokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (queryTokens.Length == 0) return 1.0;

        var normFields = fields
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Normalize(f!))
            .Where(f => f.Length > 0)
            .ToArray();

        if (normFields.Length == 0) return 0;

        var primary = normFields[0]; // Title is always first
        var combined = string.Join(' ', normFields);
        var collapsed = combined.Replace(" ", string.Empty);
        var combinedWords = combined.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        double totalScore = 0;

        // Strong boost for exact full-query match on primary title
        if (primary == normQuery) totalScore += 120;
        else if (primary.StartsWith(normQuery, StringComparison.Ordinal)) totalScore += 85;
        else if (primary.Contains(normQuery, StringComparison.Ordinal)) totalScore += 60;
        else if (combined.Contains(normQuery, StringComparison.Ordinal)) totalScore += 40;
        else if (collapsed.Contains(normQuery.Replace(" ", string.Empty), StringComparison.Ordinal)) totalScore += 35;

        // Score every query token independently (all tokens must match either directly or fuzzily)
        int matchedTokens = 0;
        foreach (var token in queryTokens)
        {
            double bestTokenScore = 0;
            var isPureNumber = token.All(char.IsDigit);

            if (isPureNumber)
            {
                // For numeric tokens (e.g. "1" in "naruto 1"), require whole-word or padded episode match
                // so "1" matches "1", "01", "e1", "e01" instead of "10", "11", "12", or "1080p"
                var strippedNum = token.TrimStart('0');
                if (strippedNum.Length == 0) strippedNum = "0";

                foreach (var word in combinedWords)
                {
                    if (word == token || word.TrimStart('0') == strippedNum)
                    {
                        bestTokenScore = Math.Max(bestTokenScore, 45);
                    }
                    else if (word.Length > 1 && word[0] == 'e' && word[1..].All(char.IsDigit) &&
                             word[1..].TrimStart('0') == strippedNum)
                    {
                        bestTokenScore = Math.Max(bestTokenScore, 50);
                    }
                }
            }
            else if (primary.Contains(token, StringComparison.Ordinal))
            {
                bestTokenScore = primary.StartsWith(token, StringComparison.Ordinal) ? 35 : 26;
            }
            else if (combined.Contains(token, StringComparison.Ordinal))
            {
                bestTokenScore = 20;
            }
            else if (token.Length >= 3 && collapsed.Contains(token, StringComparison.Ordinal))
            {
                bestTokenScore = 18;
            }
            else
            {
                // 2. Typo-tolerant Levenshtein match against individual words
                var maxDist = token.Length switch
                {
                    <= 3 => 0,
                    <= 5 => 1,
                    _ => 2
                };

                if (maxDist > 0)
                {
                    foreach (var word in combinedWords)
                    {
                        if (Math.Abs(word.Length - token.Length) > maxDist) continue;
                        var dist = LevenshteinDistance(token, word, maxDist);
                        if (dist <= maxDist)
                        {
                            var fuzzy = dist == 1 ? 15.0 : 10.0;
                            if (fuzzy > bestTokenScore) bestTokenScore = fuzzy;
                        }
                    }
                }

                // 3. Ordered character subsequence match (e.g., "lotr" or "aot" or "mrx")
                if (bestTokenScore == 0 && token.Length >= 3 && IsSubsequence(token, primary))
                {
                    bestTokenScore = 8;
                }
            }

            if (bestTokenScore > 0)
            {
                matchedTokens++;
                totalScore += bestTokenScore;
            }
        }

        // Require all query tokens to match (for multi-word queries, allow 1 miss only if >= 3 tokens)
        var required = queryTokens.Length >= 3 ? queryTokens.Length - 1 : queryTokens.Length;
        return matchedTokens >= required ? totalScore : 0;
    }

    public static string Normalize(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool prevSpace = true;
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static bool IsSubsequence(string needle, string haystack)
    {
        int ni = 0;
        for (int hi = 0; hi < haystack.Length && ni < needle.Length; hi++)
        {
            if (haystack[hi] == needle[ni]) ni++;
        }
        return ni == needle.Length;
    }

    private static int LevenshteinDistance(string a, string b, int maxAllowed)
    {
        var n = a.Length;
        var m = b.Length;
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            int rowMin = curr[0];
            for (int j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (curr[j] < rowMin) rowMin = curr[j];
            }
            if (rowMin > maxAllowed) return maxAllowed + 1;
            (prev, curr) = (curr, prev);
        }

        return prev[m];
    }
}
