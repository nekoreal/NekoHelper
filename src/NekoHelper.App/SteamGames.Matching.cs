using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static partial class SteamGames
{
    private sealed record RankedGame(InstalledGame Game, int Score, bool CanAutoLaunch);

    internal static (InstalledGame? Automatic, InstalledGame[] Suggestions) ResolveInstalled(
        IReadOnlyList<InstalledGame> games, string query, IReadOnlyDictionary<string, string>? aliases = null)
    {
        var ranked = RankInstalled(games, query);
        var best = ranked.FirstOrDefault();
        string key = AppCommandNames.Normalize(query);
        var remembered = best is not { Score: >= 100 } && aliases?.TryGetValue(key, out string? id) == true
            ? games.FirstOrDefault(game => game.Id == id) : null;
        var automatic = remembered ?? (best is { CanAutoLaunch: true } &&
            (ranked.Length == 1 || best.Score - ranked[1].Score >= 4) ? best.Game : null);
        return (automatic, ranked.Select(candidate => candidate.Game).ToArray());
    }

    internal static string PreferInstalledTranscript(IReadOnlyList<InstalledGame> games, string primary,
        IEnumerable<string> alternatives, IReadOnlyDictionary<string, string>? aliases)
    {
        if (CommandText.Parse(primary) is not { Kind: CommandKind.StartGame, Argument.Length: > 0 } command ||
            ResolveInstalled(games, command.Argument, aliases).Automatic is not null)
            return primary;

        var digits = command.Argument.Where(char.IsDigit).ToArray();
        string? selectedId = null;
        string selectedText = primary;
        foreach (string alternative in alternatives.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (CommandText.Parse(alternative) is not { Kind: CommandKind.StartGame, Argument.Length: > 0 } candidate ||
                (digits.Length > 0 && !digits.SequenceEqual(candidate.Argument.Where(char.IsDigit))) ||
                ResolveInstalled(games, candidate.Argument, aliases).Automatic is not { } game)
                continue;
            if (selectedId is not null && selectedId != game.Id)
                return primary;
            selectedId = game.Id;
            selectedText = alternative;
        }
        return selectedText;
    }

    internal static InstalledGame[] SearchInstalled(IReadOnlyList<InstalledGame> games, string query) =>
        string.IsNullOrWhiteSpace(query) ? games.ToArray() : RankInstalled(games, query).Select(item => item.Game).ToArray();

    private static RankedGame[] RankInstalled(IReadOnlyList<InstalledGame> games, string query)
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
        string heardSound = SoundKey(words);

        return games.Select(game =>
        {
            string title = AppCommandNames.PronunciationKey(game.Name);
            if (AppCommandNames.Normalize(game.Name) == exact)
                return new RankedGame(game, 110, true);
            if (title == heard)
                return new RankedGame(game, 100, true);

            bool sameNumber = digits.SequenceEqual(title.Where(char.IsDigit));
            if (sameNumber && heard.Length >= 5 && title.Length >= 5 &&
                Math.Abs(heard.Length - title.Length) <= 3)
            {
                int distance = EditDistance(heard, title);
                int length = Math.Max(heard.Length, title.Length);
                int prefix = heard.Zip(title).TakeWhile(pair => pair.First == pair.Second).Count();
                bool close = distance == 1 && length >= 6 ||
                    distance == 2 && length >= 7 && (prefix >= 4 || length >= 10) ||
                    distance == 3 && length >= 12 && prefix >= 5;
                if (close)
                    return new RankedGame(game, 98 - (100 * distance + length - 1) / length, true);
            }

            var nameWords = TitleWords(game.Name);
            if (sameNumber && russianQuery != HasCyrillic(game.Name))
            {
                string titleSound = SoundKey(nameWords);
                if (heardSound.Length >= 6 && heardSound == titleSound)
                    return new RankedGame(game, 96, true);
                if (heardSound.Length >= 8 && heardSound.Length == titleSound.Length &&
                    Consonants(heardSound).SequenceEqual(Consonants(titleSound)) &&
                    EditDistance(heardSound, titleSound) == 1)
                    return new RankedGame(game, 89, true);
            }

            var titleWords = nameWords.Select(AppCommandNames.PronunciationKey).ToArray();
            int commonWords = spokenWords.Zip(titleWords).TakeWhile(pair => pair.First == pair.Second).Count();
            // A largely intact title can survive a spurious last word or an omitted edition number.
            if (commonWords >= 3 && spokenWords.Take(commonWords).Sum(word => word.Length) >= 8 &&
                spokenWords.Length - commonWords <= 1 && titleWords.Length - commonWords <= 1)
            {
                bool compatibleNumber = sameNumber || digits.Length == 0;
                return new RankedGame(game, compatibleNumber ? 84 : 55, compatibleNumber);
            }

            int sharedLength = spokenWords.Intersect(titleWords).Sum(word => word.Length);
            int totalLength = Math.Max(spokenWords.Sum(word => word.Length), titleWords.Sum(word => word.Length));
            if (sameNumber && sharedLength >= 8 && sharedLength * 4 >= totalLength * 3)
                return new RankedGame(game, 65 + 17 * sharedLength / totalLength, true);

            bool strongPrefix = sameNumber && heard.Length >= 5 && heard.Length * 4 >= title.Length * 3 &&
                title.StartsWith(heard, StringComparison.Ordinal);
            if (strongPrefix)
                return new RankedGame(game, 60 + 18 * heard.Length / title.Length, true);

            bool partial = title.Contains(heard, StringComparison.Ordinal) ||
                words.All(word => game.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase));
            return new RankedGame(game, partial ? 55 : 0, false);
        }).Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string[] TitleWords(string title) =>
        Regex.Matches(title.ToLowerInvariant(), @"[\p{L}\p{Nd}]+").Select(match => match.Value).ToArray();

    private static bool HasCyrillic(string text) => Regex.IsMatch(text, @"\p{IsCyrillic}");

    private static IEnumerable<char> Consonants(string text) =>
        text.Where(letter => !"aeiouy".Contains(letter));

    private static string SoundKey(IEnumerable<string> words) => string.Concat(words.Select(word =>
    {
        if (HasCyrillic(word))
            return AppCommandNames.PronunciationKey(word);
        // English spellings such as "ou" and a final silent "e" often disappear in Russian speech.
        string spelling = word.Replace("igh", "ay").Replace("ou", "u").Replace("oo", "u").Replace("ee", "i");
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