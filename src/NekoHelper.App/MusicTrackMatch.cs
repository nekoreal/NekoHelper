using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static class MusicTrackMatch
{
    internal static LocalMusicTrack? Best(IEnumerable<LocalMusicTrack> tracks, string query, string? currentCategory)
    {
        string exact = AppCommandNames.Normalize(query);
        string spoken = AppCommandNames.PronunciationKey(query);
        if (spoken.Length == 0)
            return null;

        string[] words = Words(query);
        var candidates = tracks.ToArray();
        var ranked = candidates.Select(track => (Track: track, Score: Rank(track, exact, spoken, words)))
            .Where(candidate => candidate.Score > 0).ToArray();
        if (ranked.Length == 0)
            ranked = AppCommandNames.MatchByName(candidates, track => track.Title, query, allowApproximate: true)
                .Select(track => (track, 1)).ToArray();

        return ranked.OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.Track.Folder.Path == currentCategory)
            .ThenBy(candidate => candidate.Track.Title.Length)
            .ThenBy(candidate => candidate.Track.Path, StringComparer.OrdinalIgnoreCase)
            .Select(candidate => candidate.Track).FirstOrDefault();
    }

    private static int Rank(LocalMusicTrack track, string exact, string spoken, string[] queryWords)
    {
        if (AppCommandNames.Normalize(track.Title) == exact)
            return 100;
        string title = AppCommandNames.PronunciationKey(track.Title);
        if (title == spoken)
            return 95;

        var titleWords = Words(track.Title);
        if (queryWords.Length > 0 && queryWords.All(word => titleWords.Contains(word)))
            return 85;
        if (spoken.Length >= 3 && title.Contains(spoken, StringComparison.Ordinal))
            return title.StartsWith(spoken, StringComparison.Ordinal) ? 80 : 75;

        if (queryWords.Length < 2 || !queryWords.Any(word => titleWords.Contains(word)))
            return 0;
        var categoryWords = Words(track.Folder.Label);
        return queryWords.All(word => titleWords.Contains(word) || categoryWords.Contains(word)) ? 70 : 0;
    }

    private static string[] Words(string text) => Regex.Matches(text, @"[\p{L}\p{Nd}]+")
        .Select(match => AppCommandNames.PronunciationKey(match.Value)).Where(word => word.Length > 0).ToArray();
}
