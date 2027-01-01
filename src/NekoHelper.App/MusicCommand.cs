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
        foreach (string prefix in new[] { "громкость музыки", "громкость плеера", "поставь громкость музыки",
                     "установи громкость музыки", "сделай громкость музыки" })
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
        return ReadPercent(input);
    }

    public static int? ReadPercent(string input)
    {
        // Keep signs and decimal separators. "−5" and "2,5" must not become 5 and 25.
        string text = input.ToLowerInvariant().Trim().TrimEnd('.', ',', '!', '?', '…', ';', ':').TrimEnd();
        const string courtesy = " пожалуйста";
        if (text.EndsWith(courtesy, StringComparison.Ordinal))
            text = text[..^courtesy.Length].TrimEnd(' ', ',');
        if (text.EndsWith('%'))
            text = text[..^1].TrimEnd();
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int start = 0, end = words.Length;
        if (start < end && words[start] is "процентов" or "процента" or "процент") start++;
        if (start < end && words[start] is "на" or "до" or "в") start++;
        if (start < end && words[end - 1] is "процентов" or "процента" or "процент" or "проц") end--;
        if (end - start is < 1 or > 3)
            return null;
        int? value = SpokenNumber.Read(string.Join(" ", words, start, end - start), allowDigits: true);
        return value is >= 0 and <= 100 ? value : null;
    }
}
