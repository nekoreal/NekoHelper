using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal static class CommandPhrases
{
    internal const string Placeholder = "{запрос}";
    private static readonly Regex Words = new(@"[\p{L}\p{M}\p{Nd}]+");

    internal static string Key(string phrase) => string.Join("|", phrase.Split(Placeholder, StringSplitOptions.None)
        .Select(CommandText.PhraseKey));

    internal static bool IsValid(string phrase)
    {
        var parts = phrase.Split(Placeholder, StringSplitOptions.None);
        return parts.Length <= 2 && !parts.Any(part => part.Contains('{') || part.Contains('}')) &&
            parts.Any(part => Words.IsMatch(part));
    }

    internal static bool TryMatch(string phrase, string input, out string query, out int specificity)
    {
        query = "";
        specificity = 0;
        var parts = phrase.Split(Placeholder, StringSplitOptions.None);
        if (parts.Length == 1)
        {
            specificity = int.MaxValue;
            return CommandText.PhraseKey(phrase) == CommandText.PhraseKey(input);
        }
        if (parts.Length != 2)
            return false;

        MatchCollection prefix = Words.Matches(parts[0]);
        MatchCollection suffix = Words.Matches(parts[1]);
        MatchCollection spoken = Words.Matches(input);
        specificity = prefix.Count + suffix.Count;
        if (specificity == 0 || spoken.Count <= specificity)
            return false;

        bool Matches(MatchCollection expected, int offset)
        {
            for (int i = 0; i < expected.Count; i++)
                if (CommandText.PhraseKey(expected[i].Value) != CommandText.PhraseKey(spoken[offset + i].Value))
                    return false;
            return true;
        }

        int suffixStart = spoken.Count - suffix.Count;
        if (!Matches(prefix, 0) || !Matches(suffix, suffixStart))
            return false;

        int start = prefix.Count == 0 ? 0 : spoken[prefix.Count - 1].Index + spoken[prefix.Count - 1].Length;
        int end = suffix.Count == 0 ? input.Length : spoken[suffixStart].Index;
        query = input[start..end].Trim().TrimStart(':', ',', '—', '–').TrimStart();
        return query.Length > 0;
    }
}
