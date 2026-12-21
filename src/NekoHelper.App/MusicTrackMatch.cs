using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static class MusicTrackMatch
{
    internal static LocalMusicTrack? Best(IEnumerable<LocalMusicTrack> tracks, string query, string? currentCategory)
        => Options(tracks, query, currentCategory).FirstOrDefault();

    internal static LocalMusicTrack[] Options(IEnumerable<LocalMusicTrack> tracks, string query, string? currentCategory)
    {
        string exact = AppCommandNames.Normalize(query);
        string spoken = AppCommandNames.PronunciationKey(query);
        if (spoken.Length == 0)
            return [];

        string[] words = Words(query);
        var candidates = tracks.ToArray();
        var ranked = candidates.Select(track => (Track: track, Score: Rank(track.Title, track.Folder.Label, exact, spoken, words)))
            .Where(candidate => candidate.Score > 0).ToArray();
        if (ranked.Length == 0)
            ranked = AppCommandNames.MatchByName(candidates, track => track.Title, query, allowApproximate: true)
                .Select(track => (track, 1)).ToArray();

        int best = ranked.Select(candidate => candidate.Score).DefaultIfEmpty().Max();
        return ranked.Where(candidate => candidate.Score >= (best >= 95 ? best : best - 5))
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.Track.Folder.Path == currentCategory)
            .ThenBy(candidate => candidate.Track.Title.Length)
            .ThenBy(candidate => candidate.Track.Path, StringComparer.OrdinalIgnoreCase)
            .Select(candidate => candidate.Track).ToArray();
    }

    internal static IEnumerable<LocalMusicTrack> SearchLocal(IEnumerable<LocalMusicTrack> tracks, string query)
    {
        if (Words(query).Length == 0)
            return tracks.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase);
        string exact = AppCommandNames.Normalize(query);
        string spoken = AppCommandNames.PronunciationKey(query);
        var words = Words(query);
        return tracks.Select(track => (Track: track, Score: Rank(track.Title, track.Folder.Label, exact, spoken, words)))
            .Where(item => item.Score > 0 || Words(item.Track.Folder.Label).Intersect(words).Any())
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Track.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => item.Track);
    }

    internal static CatalogTrack[] RankOnline(IEnumerable<CatalogTrack> tracks, string query)
    {
        string exact = AppCommandNames.Normalize(query);
        string spoken = AppCommandNames.PronunciationKey(query);
        var words = Words(query);
        return tracks.DistinctBy(track => track.Source).OrderByDescending(track =>
        {
            int score = Rank(track.Title, track.Artist, exact, spoken, words);
            if (score == 0)
                return Words(track.Title + " " + track.Artist).Intersect(words).Count();
            if (track.Duration > TimeSpan.FromMinutes(20) &&
                !Regex.IsMatch(query, @"\b(микс|плейлист|сборник|mix|playlist|compilation)\b", RegexOptions.IgnoreCase))
                score -= 20;
            return score;
        }).ToArray();
    }

    internal static string[] QueryVariants(string query)
    {
        bool russian = Regex.IsMatch(query, @"\p{IsCyrillic}");
        string alternate = Regex.Replace(query, russian ? @"\p{IsCyrillic}+" : "[a-zA-Z]+", match =>
            russian ? AppCommandNames.PronunciationKey(match.Value) : ToRussian(match.Value.ToLowerInvariant()));
        return [.. new[] { query, alternate }.Where(value => value.Any(char.IsLetterOrDigit))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static string ToRussian(string text) =>
        Regex.Replace(text, "shch|sch|sh|ch|zh|kh|ts|yo|yu|ya|ph|ck|ee|oo|[a-z]", match => match.Value switch
        {
            "shch" => "щ", "sch" or "sh" => "ш", "ch" => "ч", "zh" => "ж", "kh" => "х",
            "ts" => "ц", "yo" => "ё", "yu" => "ю", "ya" => "я", "ph" => "ф", "ck" => "к",
            "ee" => "и", "oo" => "у", "x" => "кс", _ => "абкдефгхийклмнопкрстуввкиз"[match.Value[0] - 'a'].ToString()
        });

    private static int Rank(string name, string artistOrCategory, string exact, string spoken, string[] queryWords)
    {
        if (AppCommandNames.Normalize(name) == exact)
            return 100;
        string title = AppCommandNames.PronunciationKey(name);
        if (title == spoken)
            return 95;

        var titleWords = Words(name);
        if (queryWords.Length > 0 && queryWords.All(word => titleWords.Contains(word)))
            return 85;
        if (spoken.Length >= 3 && title.Contains(spoken, StringComparison.Ordinal))
            return title.StartsWith(spoken, StringComparison.Ordinal) ? 80 : 75;

        if (queryWords.Length < 2 || !queryWords.Any(word => titleWords.Contains(word)))
            return 0;
        var categoryWords = Words(artistOrCategory);
        return queryWords.All(word => titleWords.Contains(word) || categoryWords.Contains(word)) ? 70 : 0;
    }

    private static string[] Words(string text) => Regex.Matches(text, @"[\p{L}\p{Nd}]+")
        .Select(match => AppCommandNames.PronunciationKey(match.Value)).Where(word => word.Length > 0).ToArray();
}
