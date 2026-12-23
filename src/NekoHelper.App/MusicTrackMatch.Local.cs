using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static partial class MusicTrackMatch
{
    internal static (LocalMusicTrack? Automatic, LocalMusicTrack[] Suggestions) Resolve(
        IReadOnlyList<LocalMusicTrack> tracks, string query, string? currentCategory,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        string key = AppCommandNames.Normalize(query);
        if (key.Length == 0)
            return (null, []);
        var names = tracks.SelectMany(track => MatchTitles(track.Title)
            .Select((title, index) => (Track: track, Title: title, Penalty: index == 0 ? 0 : 7)));
        var strong = LibraryNameMatch.Rank(names, item => item.Title, query)
            .GroupBy(match => match.Item.Track)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(match => match.Score - match.Item.Penalty).First());
        string spoken = AppCommandNames.PronunciationKey(query);
        string[] words = Words(query);
        var digits = key.Where(char.IsDigit).ToArray();
        var titlePrefixes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int omitted = 1; omitted <= 2 && omitted < words.Length; omitted++)
        {
            string prefix = string.Concat(words[..^omitted]);
            if (prefix.Length >= 7 && words[^omitted..].All(word => !word.Any(char.IsDigit)))
                titlePrefixes.TryAdd(prefix, 92 - 4 * omitted);
        }
        bool russianQuery = HasRussianLetters(query);
        var querySounds = words.Select(ConsonantKey).ToArray();
        var ranked = tracks.Select(track =>
        {
            var match = strong.GetValueOrDefault(track);
            int score = match is null ? 0 : match.Score - match.Item.Penalty;
            int textScore = Rank(track.Title, track.Folder.Label, key, spoken, words);
            int overlap = Words(track.Title).Intersect(words).Sum(word => word.Length);
            int prefixScore = MatchTitles(track.Title)
                .Max(title => titlePrefixes.GetValueOrDefault(AppCommandNames.PronunciationKey(title)));
            bool phonetic = querySounds.Length >= 2 && querySounds.All(word => word.Length > 0) &&
                querySounds.Sum(word => word.Length) >= 4 && russianQuery != HasRussianLetters(track.Title) &&
                MatchTitles(track.Title).Any(title => querySounds.SequenceEqual(Words(title).Select(ConsonantKey)));
            if (phonetic)
                score = Math.Max(score, 84);
            bool compatibleNumber = digits.Length == 0 ||
                digits.SequenceEqual(AppCommandNames.Normalize(match?.Name ?? track.Title).Where(char.IsDigit));
            bool confident = compatibleNumber && (prefixScore > 0 || phonetic || match is { CanAutoLaunch: true } ||
                textScore >= 85 && spoken.Length >= 5);
            return new LibraryNameMatch.RankedName<LocalMusicTrack>(track, track.Title,
                Math.Max(Math.Max(score, textScore),
                    Math.Max(prefixScore, overlap >= 4 ? Math.Min(52, 25 + overlap) : 0)), confident);
        }).Where(match => match.Score > 0).OrderByDescending(match => match.Score)
            .ThenByDescending(match => match.Item.Folder.Path == currentCategory)
            .ThenBy(match => match.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        LocalMusicTrack? remembered = ranked.FirstOrDefault() is not { Score: >= 110 } &&
            aliases?.TryGetValue(key, out string? path) == true
                ? tracks.FirstOrDefault(track => StringComparer.OrdinalIgnoreCase.Equals(track.Path, path))
                : null;
        return (remembered ?? LibraryNameMatch.Best(ranked, minimumLead: 7),
            ranked.Take(12).Select(match => match.Item).ToArray());
    }

    private static bool HasRussianLetters(string text) => Regex.IsMatch(text, @"\p{IsCyrillic}");

    private static string ConsonantKey(string text) => new(text.Where(letter => !"aeiouy".Contains(letter)).ToArray());

    private static IEnumerable<string> MatchTitles(string title)
    {
        yield return title;
        string cleaned = Regex.Replace(title, @"^\s*\d{1,3}\s*[._-]\s*", "");
        cleaned = Regex.Replace(cleaned, @"\s*[\[(](?:official(?:\s+(?:audio|video|music video))?|lyrics?|lyric video|audio|visualizer|hq|hd|4k)[\])]\s*$",
            "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();
        if (cleaned != title)
            yield return cleaned;
        var parts = Regex.Split(cleaned, @"\s+[-–—]\s+");
        if (parts.Length == 2)
            yield return parts[1].Trim();
    }
}
