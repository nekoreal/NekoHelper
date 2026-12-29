using System.Text.RegularExpressions;

namespace NekoHelper.App;

internal enum CommandKind { Empty, Open, CloseApp, OpenBrowser, SelectTab, StartGame, Search, Question }

internal sealed record CommandSuggestion(string Label, string Command, bool Execute);

internal readonly record struct CommandText(CommandKind Kind, string Argument)
{
    private static readonly string[] DefaultWakeNames = ["ника", "нико", "ник", "ниик", "никусь", "никуль", "никуля"];
    internal static IReadOnlyList<string> DefaultWakePhrases { get; } = Array.AsReadOnly(DefaultWakeNames);
    private static readonly string[] GamePhrases = ["запусти игру", "открой игру", "запускай игру"];
    private static readonly string[] SearchPhrases =
    [
        "поищи в гугле", "найди в гугле", "найди в интернете", "поищи в интернете", "поиск в гугле",
        "погугли", "по гугли", "загугли", "за гугли", "поищи", "найди"
    ];
    private static readonly string[] QuestionPhrases = ["ответь на вопрос", "задай вопрос", "у меня вопрос", "скажи мне", "скажи"];
    private static readonly string[] OpenPhrases = ["открой", "запусти", "разверни", "запускай", "включи", "запуск", "запустить", "открыть", "запустим", "откроем"];
    private static readonly string[] ClosePhrases = ["закрой приложение", "закрой программу", "закрой процесс",
        "заверши работу", "заверши процесс", "закрой", "закрыть", "заверши", "выключи"];
    private static readonly string[] CourtesyPhrases = ["не могла бы ты", "можешь ли ты", "не могла бы", "не могли бы вы", "можешь ты", "можешь", "давай", "пожалуйста", "мне"];
    private static readonly string[] DeadlockNames = ["deadlock", "dead lock", "дедлок", "дэдлок", "дедлог", "дед лок"];
    private static readonly string[] CounterStrikeNames =
    [
        "cs2", "cs 2", "cs", "gs", "kks2", "ккс2", "кс2", "кс 2", "кс", "гс", "кс два", "ка эс", "ка эс два", "си эс", "си эс два",
        "counter-strike", "counter strike", "counter-strike 2", "counter strike 2",
        "контр-страйк", "контр страйк", "контр-страйк 2", "контр страйк 2", "контр страйк два",
        "каунтер страйк", "каунтер страйк 2", "контра"
    ];
    private static readonly string[] VpnNames =
        ["vpn", "впн", "в п н", "ви пи эн", "випиэн", "v2raytun", "v2ray tun", "v2ray", "в2рей тун", "ви ту рей", "переезд за границу"];
    private static readonly string[] RadminNames = ["radmin vpn", "radmin", "радмин", "радмин впн"];
    private static readonly Dictionary<string, CommandText> LaunchAliases = BuildLaunchAliases();
    private static readonly string[] BrowserPhrases =
    [
        "открой в браузере", "откройте в браузере", "открыли в браузере",
        "открой в основном браузере", "открой во внешнем браузере",
        "открой вкладку в браузере", "открой эту вкладку в браузере", "открой ссылку в браузере"
    ];
    private static readonly (string Text, string[] Aliases)[] Examples =
    [
        ("Открой Steam", ["стим", "запусти стим", "открой стим", "разверни стим"]),
        ("Открой YouTube", ["ютуб", "открой ютуб", "запусти ютуб"]),
        ("Открой GitHub", ["гитхаб", "открой гитхаб", "гит хаб"]),
        ("Открой Discord", ["дискорд", "открой дискорд"]),
        ("Открой Deadlock", DeadlockNames),
        ("Открой CS2", CounterStrikeNames),
        ("Открой VPN", VpnNames),
        ("Открой Radmin VPN", RadminNames),
        ("Закрой приложение", ClosePhrases),
        ("Открой в браузере", BrowserPhrases),
        ("Открой вкладку", ["переключись на вкладку", "открой и вкладку"]),
        ("Запусти игру", GamePhrases),
        ("Загугли", SearchPhrases),
        ("Ответь на вопрос", QuestionPhrases)
    ];

    public static IEnumerable<string> BuiltInExamples => Examples.Select(example => example.Text);

    public static IReadOnlyList<CommandSuggestion> Suggest(string input)
    {
        string text = Clean(input);
        if (text.Length == 0)
            return [];

        string prefix = TryStripWake(text, out var rest) ? rest : text;
        prefix = WithoutCourtesy(prefix);
        if (prefix.Length == 0)
            return [];

        var parsed = Parse(prefix);
        if (parsed.Kind == CommandKind.Search && parsed.Argument.Length > 0)
            return [SearchSuggestion(parsed.Argument)];

        var suggestions = Examples
            .Where(example => example.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                              example.Aliases.Any(alias => alias.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Take(5)
            .Select(example => new CommandSuggestion(example.Text switch
            {
                "Загугли" => "Загугли …",
                "Запусти игру" => "Запусти игру …",
                "Открой вкладку" => "Открой вкладку …",
                "Ответь на вопрос" => "Ответь на вопрос …",
                _ => example.Text
            }, example.Text, IsCompleteSuggestion(example.Text)))
            .ToArray();
        if (suggestions.Length > 0)
            return suggestions;

        if (parsed.Kind is CommandKind.OpenBrowser or CommandKind.SelectTab or CommandKind.StartGame or CommandKind.CloseApp ||
            parsed is { Kind: CommandKind.Open, Argument: "Steam" or "YouTube" or "GitHub" or "Discord" or "v2RayTun" or "Radmin VPN" })
            return [];

        return [SearchSuggestion(parsed.Kind == CommandKind.Question ? parsed.Argument : prefix)];
    }

    private static bool IsCompleteSuggestion(string text)
    {
        var parsed = Parse(text);
        return parsed.Kind == CommandKind.OpenBrowser ||
               (parsed.Kind is CommandKind.Open or CommandKind.StartGame or CommandKind.CloseApp && parsed.Argument.Length > 0);
    }

    private static CommandSuggestion SearchSuggestion(string query)
    {
        if (query.Length == 0)
            return new("Загугли …", "Загугли", false);
        string preview = query.Length > 74 ? string.Concat(query.AsSpan(0, 71), "…") : query;
        return new($"Загуглить «{preview}»", $"Загугли {query}", true);
    }

    internal static string[] ReadWakePhrases(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(PhraseKey).Where(phrase => phrase.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    public static bool TryStripWake(string text, out string rest) => TryStripConfiguredWake(text, DefaultWakeNames, out rest);

    internal static bool TryStripConfiguredWake(string text, string[] phrases, out string rest)
    {
        text = Clean(text);
        string spoken = text.Replace('ё', 'е').Replace('Ё', 'Е');
        if (TryPrefix(spoken, phrases, out rest) ||
            (TryPhrase(spoken, "эй", out string addressed) && TryPrefix(addressed, phrases, out rest)))
        {
            rest = text[^rest.Length..];
            return true;
        }
        rest = text;
        return false;
    }

    internal static string PreferWakeTranscript(string first, IReadOnlyList<string> alternatives, string[] phrases)
    {
        if (TryStripConfiguredWake(first, phrases, out _))
            return first;
        return alternatives.FirstOrDefault(candidate => TryStripConfiguredWake(candidate, phrases, out _)) ?? first;
    }

    public static string? GetExplicitOpenTarget(string text)
    {
        text = Clean(text);
        if (TryStripWake(text, out string rest))
            text = rest;
        return TryPrefix(WithoutCourtesy(text), OpenPhrases, out rest) ? CleanTarget(rest) : null;
    }

    public static CommandText Parse(string text)
    {
        text = Clean(text);
        if (TryStripWake(text, out string rest))
            text = rest;
        text = WithoutCourtesy(text);
        if (text.Length == 0)
            return new(CommandKind.Empty, string.Empty);
        if (TryPrefix(text, BrowserPhrases, out rest) && CleanTarget(rest).Length == 0)
            return new(CommandKind.OpenBrowser, string.Empty);
        if (TryPrefix(text, ClosePhrases, out rest))
            return new(CommandKind.CloseApp, CleanTarget(rest));
        if (TryPrefix(text, ["открой вкладку", "открой и вкладку", "покажи вкладку", "переключись на вкладку"], out rest))
            return new(CommandKind.SelectTab, CleanTarget(rest));
        if (TryPrefix(text, GamePhrases, out rest))
        {
            string game = CleanTarget(rest);
            return new(CommandKind.StartGame, MatchLaunchAlias(game) is { Kind: CommandKind.StartGame } known ? known.Argument : game);
        }
        if (TryPrefix(text, SearchPhrases, out rest))
            return new(CommandKind.Search, WithoutCourtesy(rest));
        if (TryPrefix(text, QuestionPhrases, out rest))
            return new(CommandKind.Question, WithoutCourtesy(rest));
        if (TryPrefix(text, OpenPhrases, out rest))
        {
            string target = CleanTarget(rest);
            if (MatchLaunchAlias(target) is { } launch)
                return launch;
            string name = AppCommandNames.Normalize(target) switch
            {
                "steam" or "стим" or "стимм" or "стем" => "Steam",
                "youtube" or "ютуб" or "ютюб" => "YouTube",
                "github" or "гитхаб" or "гитхап" => "GitHub",
                "discord" or "дискорд" or "дискор" => "Discord",
                _ => target
            };
            return new(CommandKind.Open, name);
        }
        return MatchLaunchAlias(CleanTarget(text)) ?? new(CommandKind.Question, text);
    }

    private static Dictionary<string, CommandText> BuildLaunchAliases()
    {
        var aliases = new Dictionary<string, CommandText>(StringComparer.Ordinal);
        void Add(string[] names, CommandText command)
        {
            foreach (string name in names)
                aliases.TryAdd(AppCommandNames.Normalize(name), command);
        }
        Add(DeadlockNames, new(CommandKind.StartGame, "Deadlock"));
        Add(CounterStrikeNames, new(CommandKind.StartGame, "Counter-Strike 2"));
        Add(VpnNames, new(CommandKind.Open, "v2RayTun"));
        Add(RadminNames, new(CommandKind.Open, "Radmin VPN"));
        return aliases;
    }

    private static CommandText? MatchLaunchAlias(string target) =>
        LaunchAliases.TryGetValue(AppCommandNames.Normalize(target), out var command) ? command : null;

    public static string GetCloseProcessName(string name)
    {
        string target = Parse($"открой {name}").Argument;
        return target.ToLowerInvariant() switch
        {
            "counter-strike 2" or "контр-страйк 2" => "cs2",
            "хром" or "google chrome" => "chrome",
            "телеграм" => "telegram",
            "файрфокс" or "фаерфокс" => "firefox",
            "блокнот" => "notepad",
            "калькулятор" => "CalculatorApp",
            _ => target
        };
    }

    internal static string CleanTranscript(string text) =>
        Regex.Replace(Regex.Replace(text, @"(?<!\w)\.|\.(?!\w)|(?<!\d),|,(?!\d)", " "), @"\s+", " ").Trim();

    internal static string WithoutWakeGreeting(string text, string? greeting)
    {
        if (greeting is null)
            return text;
        if (TryPhrase(text, greeting, out string rest))
            return rest;
        if (greeting == NikaVoice.OriginalListeningPhrase && TryPhrase(text, "Я слушаю", out rest))
            return rest;
        return text;
    }

    private static string Clean(string text) => text.Trim();

    private static string CleanTarget(string text)
    {
        text = WithoutCourtesy(text).Trim(' ', '.', ',', '!', '?', '"', '«', '»');
        const string courtesy = " пожалуйста";
        if (text.EndsWith(courtesy, StringComparison.OrdinalIgnoreCase))
            text = text[..^courtesy.Length].TrimEnd(' ', ',');
        return text;
    }

    private static string WithoutCourtesy(string text)
    {
        while (TryPrefix(text, CourtesyPhrases, out var rest))
            text = rest;
        return text;
    }

    private static bool TryPrefix(string text, string[] options, out string rest)
    {
        foreach (string option in options)
            if (TryPhrase(text, option, out rest))
                return true;
        rest = text;
        return false;
    }

    private static readonly Regex Words = new(@"[\p{L}\p{M}\p{Nd}]+");

    internal static string PhraseKey(string text)
    {
        string normalized = text.ToLowerInvariant().Replace('ё', 'е');
        // One space between consecutive matches always fits in the original span.
        Span<char> key = normalized.Length <= 256 ? stackalloc char[normalized.Length] : new char[normalized.Length];
        int length = 0;
        foreach (var word in Words.EnumerateMatches(normalized))
        {
            if (word.Length == normalized.Length)
                return normalized;
            if (length > 0)
                key[length++] = ' ';
            normalized.AsSpan(word.Index, word.Length).CopyTo(key[length..]);
            length += word.Length;
        }
        return new string(key[..length]);
    }

    internal static bool TryPhrase(string text, string phrase, out string rest)
    {
        rest = "";
        var actual = Words.EnumerateMatches(text);
        int end = 0;
        foreach (var expected in Words.EnumerateMatches(phrase))
        {
            if (!actual.MoveNext() || !text.AsSpan(actual.Current.Index, actual.Current.Length)
                .Equals(phrase.AsSpan(expected.Index, expected.Length), StringComparison.OrdinalIgnoreCase))
                return false;
            end = actual.Current.Index + actual.Current.Length;
        }
        if (end == 0)
            return false;

        // Strip separators at the command boundary, leaving argument punctuation intact.
        while (end < text.Length && !char.IsWhiteSpace(text[end]) &&
            (char.IsPunctuation(text[end]) || char.IsSymbol(text[end])))
            end++;
        rest = text[end..].Trim();
        while (rest.Length > 1 && (char.IsPunctuation(rest[0]) || char.IsSymbol(rest[0])) && char.IsWhiteSpace(rest[1]))
            rest = rest[1..].TrimStart();
        if (!actual.MoveNext() && rest.All(ch => char.IsPunctuation(ch) || char.IsSymbol(ch) || char.IsWhiteSpace(ch)))
            rest = "";
        return true;
    }
}
