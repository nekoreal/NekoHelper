using System.Text;

namespace NekoHelper.App;

internal static class AppCommandNames
{
    public static string Normalize(string name)
    {
        string text = name.ToLowerInvariant().Replace('ё', 'е');
        int length = 0;
        foreach (char ch in text)
            if (char.IsLetterOrDigit(ch))
                length++;
        if (length == text.Length)
            return text;
        return string.Create(length, text, static (target, source) =>
        {
            int i = 0;
            foreach (char ch in source)
                if (char.IsLetterOrDigit(ch))
                    target[i++] = ch;
        });
    }

    public static IReadOnlyList<AppCommand> Match(IEnumerable<AppCommand> commands, string target, bool allowApproximate) =>
        MatchByName(commands, command => command.Name, target, allowApproximate);

    internal static IReadOnlyList<T> MatchByName<T>(IEnumerable<T> items, Func<T, string> getName, string target, bool allowApproximate)
    {
        string key = Normalize(target);
        if (key.Length == 0)
            return [];
        var candidates = items.Select(item => (Item: item, Key: Normalize(getName(item)))).ToArray();
        T[] exact = candidates.Where(candidate => candidate.Key == key).Select(candidate => candidate.Item).ToArray();
        if (exact.Length > 0 || !allowApproximate)
            return exact;

        string spoken = SpokenKey(key);
        if (spoken.Length == 0)
            return [];
        var pronounced = candidates.Select(candidate => (candidate.Item, Key: SpokenKey(candidate.Key))).ToArray();
        T[] sameSound = pronounced.Where(candidate => candidate.Key == spoken).Select(candidate => candidate.Item).ToArray();
        if (sameSound.Length > 0 || spoken.Length < 6)
            return sameSound;

        return pronounced.Where(candidate => candidate.Key.Length >= 6 &&
                spoken.Where(char.IsDigit).SequenceEqual(candidate.Key.Where(char.IsDigit)) &&
                OneEditApart(spoken, candidate.Key))
            .Select(candidate => candidate.Item).ToArray();
    }

    internal static string PronunciationKey(string name) => SpokenKey(Normalize(name));

    private static string SpokenKey(string name)
    {
        var result = new StringBuilder();
        foreach (char letter in name)
        {
            result.Append(letter switch
            {
                'а' => "a", 'б' => "b", 'в' => "v", 'г' => "g", 'д' => "d", 'е' or 'э' => "e",
                'ж' => "zh", 'з' => "z", 'и' or 'ы' => "i", 'й' => "y", 'к' => "k", 'л' => "l",
                'м' => "m", 'н' => "n", 'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s", 'т' => "t",
                'у' => "u", 'ф' => "f", 'х' => "h", 'ц' => "ts", 'ч' => "ch", 'ш' => "sh",
                'щ' => "shch", 'ю' => "yu", 'я' => "ya", 'ь' or 'ъ' => "", _ => letter.ToString()
            });
        }

        string latin = result.ToString().Replace("ck", "k").Replace("ph", "f").Replace("qu", "kv");
        result.Clear();
        foreach (char letter in latin)
        {
            if (result.Length == 0 || letter != result[^1] || !char.IsLetter(letter))
                result.Append(letter);
        }
        return result.ToString();
    }

    private static bool OneEditApart(string first, string second)
    {
        if (first.Length > second.Length)
            (first, second) = (second, first);
        if (second.Length - first.Length > 1)
            return false;
        int index = 0;
        while (index < first.Length && first[index] == second[index])
            index++;
        if (first.Length != second.Length)
            return first.AsSpan(index).SequenceEqual(second.AsSpan(index + 1));
        if (index == first.Length)
            return false;
        if (first.AsSpan(index + 1).SequenceEqual(second.AsSpan(index + 1)))
            return true;
        return index + 1 < first.Length && first[index] == second[index + 1] &&
            first[index + 1] == second[index] && first.AsSpan(index + 2).SequenceEqual(second.AsSpan(index + 2));
    }
}
