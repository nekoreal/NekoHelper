namespace NekoHelper.App;

internal enum MusicAction { Show, Play, Pause, Stop, Next, Previous, Category, Volume, Louder, Quieter, Track, ToggleOrder }

internal readonly record struct MusicCommand(MusicAction Action, string Argument = "")
{
    private static readonly string[] CategoryPhrases =
        ["включи музыку из категории", "включи музыку из папки", "включи категорию", "включи категорие",
         "включи категории", "включи категория", "переключи музыку на", "категория музыки"];

    public static MusicCommand? Parse(string input)
    {
        if (CommandText.TryStripWake(input, out string command))
            input = command;
        string text = CommandText.PhraseKey(input);
        MusicCommand? simple = text switch
        {
            "открой музыку" or "открой плеер" or "покажи плеер" => new(MusicAction.Show),
            "включи музыку" or "поставь музыку" or "запусти музыку" or "играй музыку" or "продолжи музыку" => new(MusicAction.Play),
            "пауза" or "пауза музыки" or "музыку на паузу" or "поставь музыку на паузу" or "приостанови музыку" => new(MusicAction.Pause),
            "останови музыку" or "выключи музыку" or "стоп музыка" => new(MusicAction.Stop),
            "следующий трек" or "следующая песня" or "переключи трек" or "включи следующий трек" => new(MusicAction.Next),
            "предыдущий трек" or "предыдущая песня" or "включи предыдущий трек" => new(MusicAction.Previous),
            "перемешай музыку" or "переключи порядок музыки" => new(MusicAction.ToggleOrder),
            "музыку громче" or "громче музыку" or "сделай музыку громче" => new(MusicAction.Louder),
            "музыку тише" or "тише музыку" or "сделай музыку тише" => new(MusicAction.Quieter),
            "включи общую музыку" => new(MusicAction.Category, "общая"),
            "включи трек" or "включи песню" or "поставь трек" or "поставь песню" => new(MusicAction.Track),
            _ => null
        };
        if (simple is not null)
            return simple;

        foreach (string prefix in CategoryPhrases)
        {
            if (CommandText.TryPhrase(input, prefix, out string category))
                return new(MusicAction.Category, category.Trim(' ', '«', '»', '"'));
        }
        foreach (string prefix in new[] { "включи песню ", "включи музыку ", "включи трек ", "поставь трек ", "поставь песню " })
            if (CommandText.TryPhrase(input, prefix, out string track))
                return new(MusicAction.Track, track.Trim(' ', '«', '»', '"'));
        foreach (string prefix in new[] { "громкость музыки ", "громкость плеера ", "поставь громкость музыки на " })
        {
            if (CommandText.TryPhrase(input, prefix, out string volume))
                return new(MusicAction.Volume, volume.ToLowerInvariant());
        }
        return null;
    }

    internal static int? ReadVolumeReply(string input)
    {
        if (Parse(input) is { Action: MusicAction.Volume } command)
            input = command.Argument;
        if (CommandText.TryPhrase(input, "на", out string rest))
            input = rest;
        return ReadPercent(input);
    }

    public static int? ReadPercent(string input)
    {
        string text = input.Trim().TrimEnd('.', ',', '!', '?', '…', ';', ':')
            .TrimEnd().TrimEnd('%').TrimEnd().ToLowerInvariant();
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.LastOrDefault() is "процентов" or "процента" or "процент")
            words = words[..^1];
        if (words.Length == 1 && int.TryParse(words[0], out int value) && value is >= 0 and <= 100)
            return value;
        string[] numbers = ["ноль", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять",
            "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать", "шестнадцать",
            "семнадцать", "восемнадцать", "девятнадцать"];
        string[] tens = ["", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто"];
        if (words is ["сто"])
            return 100;
        if (words.Length is 0 or > 2)
            return null;
        int small = Array.IndexOf(numbers, words[0]);
        if (words.Length == 1 && small >= 0)
            return small;
        int ten = Array.IndexOf(tens, words[0]);
        int unit = words.Length == 2 ? Array.IndexOf(numbers, words[1]) : 0;
        return ten >= 2 && unit is >= 0 and < 10 ? ten * 10 + unit : null;
    }
}
