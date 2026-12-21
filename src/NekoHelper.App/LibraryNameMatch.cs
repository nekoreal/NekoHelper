using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static class LibraryNameMatch
{
    internal sealed record RankedName<T>(T Item, string Name, int Score, bool CanAutoLaunch);

    internal static T? Best<T>(IReadOnlyList<RankedName<T>> ranked, int minimumLead) where T : class =>
        ranked.FirstOrDefault() is { CanAutoLaunch: true } best &&
        (ranked.Count == 1 || best.Score - ranked[1].Score >= minimumLead) ? best.Item : null;
    internal static RankedName<T>[] Rank<T>(IEnumerable<T> items, Func<T, string> nameOf, string query, bool allowShortNames = false)
    {
        string exact = AppCommandNames.Normalize(query);
        var words = TitleWords(query);
        if (words.Length > 1 && words[0] is "в" or "во")
            words = words[1..];
        var spokenWords = words.Select(AppCommandNames.PronunciationKey).ToArray();
        string heard = AppCommandNames.PronunciationKey(string.Join(" ", words));
        if (heard.Length == 0)
            return [];

        var digits = heard.Where(char.IsDigit).ToArray();
        bool russianQuery = HasCyrillic(query);
        string heardSound = SoundKey(words, allowShortNames);

        return items.Select(item =>
        {
            string name = nameOf(item);
            string title = AppCommandNames.PronunciationKey(name);
            if (AppCommandNames.Normalize(name) == exact)
                return new RankedName<T>(item, name, 110, true);
            if (title == heard)
                return new RankedName<T>(item, name, 100, true);

            bool sameNumber = digits.SequenceEqual(title.Where(char.IsDigit));
            int minimum = allowShortNames ? 4 : 5;
            if (sameNumber && heard.Length >= minimum && title.Length >= minimum &&
                Math.Abs(heard.Length - title.Length) <= 3)
            {
                int distance = EditDistance(heard, title);
                int length = Math.Max(heard.Length, title.Length);
                int prefix = heard.Zip(title).TakeWhile(pair => pair.First == pair.Second).Count();
                bool close = distance == 1 && (length >= 6 || allowShortNames && prefix >= 2) ||
                    distance == 2 && length >= 7 && (prefix >= 4 || length >= 10) ||
                    distance == 3 && length >= 12 && prefix >= 5;
                if (close)
                    return new RankedName<T>(item, name, 98 - (100 * distance + length - 1) / length, true);
            }

            var nameWords = TitleWords(name);
            if (sameNumber && russianQuery != HasCyrillic(name))
            {
                string titleSound = SoundKey(nameWords, allowShortNames);
                if (heardSound.Length >= (allowShortNames ? 4 : 6) && heardSound == titleSound)
                    return new RankedName<T>(item, name, 96, true);
                bool longSound = heardSound.Length >= 8;
                bool shortCategory = allowShortNames && Consonants(heardSound).Count() >= 2;
                if ((longSound || shortCategory) && heardSound.Length == titleSound.Length &&
                    Consonants(heardSound).SequenceEqual(Consonants(titleSound)) &&
                    EditDistance(heardSound, titleSound) == 1)
                    return new RankedName<T>(item, name, longSound ? 89 : 76, true);
            }

            var titleWords = nameWords.Select(AppCommandNames.PronunciationKey).ToArray();
            int commonWords = spokenWords.Zip(titleWords).TakeWhile(pair => pair.First == pair.Second).Count();
            // A largely intact title can survive a spurious last word or an omitted edition number.
            if (commonWords >= 3 && spokenWords.Take(commonWords).Sum(word => word.Length) >= 8 &&
                spokenWords.Length - commonWords <= 1 && titleWords.Length - commonWords <= 1)
            {
                bool compatibleNumber = sameNumber || digits.Length == 0;
                return new RankedName<T>(item, name, compatibleNumber ? 84 : 55, compatibleNumber);
            }

            int sharedLength = spokenWords.Intersect(titleWords).Sum(word => word.Length);
            int totalLength = Math.Max(spokenWords.Sum(word => word.Length), titleWords.Sum(word => word.Length));
            if (sameNumber && sharedLength >= 8 && sharedLength * 4 >= totalLength * 3)
                return new RankedName<T>(item, name, 65 + 17 * sharedLength / totalLength, true);

            bool strongPrefix = sameNumber && heard.Length >= 5 && heard.Length * 4 >= title.Length * 3 &&
                title.StartsWith(heard, StringComparison.Ordinal);
            if (strongPrefix)
                return new RankedName<T>(item, name, 60 + 18 * heard.Length / title.Length, true);

            bool partial = title.Contains(heard, StringComparison.Ordinal) ||
                words.All(word => name.Contains(word, StringComparison.CurrentCultureIgnoreCase));
            return new RankedName<T>(item, name, partial ? 55 : 0, false);
        }).Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string[] TitleWords(string title) =>
        Regex.Matches(title.ToLowerInvariant(), @"[\p{L}\p{Nd}]+").Select(match => match.Value).ToArray();

    private static bool HasCyrillic(string text) => Regex.IsMatch(text, @"\p{IsCyrillic}");

    private static IEnumerable<char> Consonants(string text) =>
        text.Where(letter => !"aeiouy".Contains(letter));

    private static string SoundKey(IEnumerable<string> words, bool allowShortNames) => string.Concat(words.Select(word =>
    {
        if (HasCyrillic(word))
            return AppCommandNames.PronunciationKey(word);
        // English spellings such as "ou" and a final silent "e" often disappear in Russian speech.
        string spelling = word.Replace("igh", "ay").Replace("ou", "u").Replace("oo", "u").Replace("ee", "i");
        if (allowShortNames)
            spelling = spelling.Replace("j", "dzh");
        string key = AppCommandNames.PronunciationKey(spelling);
        return key.Length >= 4 && key[^1] == 'e' && !"aeiouy".Contains(key[^2]) ? key[..^1] : key;
    }));

    private static int EditDistance(string first, string second)
    {
        var distances = new int[first.Length + 1, second.Length + 1];
        for (int i = 0; i <= first.Length; i++)
            distances[i, 0] = i;
        for (int j = 0; j <= second.Length; j++)
            distances[0, j] = j;

        for (int i = 1; i <= first.Length; i++)
        for (int j = 1; j <= second.Length; j++)
        {
            int cost = first[i - 1] == second[j - 1] ? 0 : 1;
            int distance = Math.Min(distances[i - 1, j - 1] + cost,
                1 + Math.Min(distances[i - 1, j], distances[i, j - 1]));
            if (i > 1 && j > 1 && first[i - 1] == second[j - 2] && first[i - 2] == second[j - 1])
                distance = Math.Min(distance, distances[i - 2, j - 2] + 1);
            distances[i, j] = distance;
        }
        return distances[first.Length, second.Length];
    }
}