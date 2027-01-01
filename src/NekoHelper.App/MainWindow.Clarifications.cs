using System.IO;

namespace NekoHelper.App;

public partial class MainWindow
{
    private ClarificationWindow? clarificationWindow;

    private static IReadOnlyList<AppCommand> MatchSequenceNames(
        IEnumerable<AppCommand> commands, string input, string? openTarget, bool approximate)
    {
        var matches = AppCommandNames.Match(commands, input, allowApproximate: false);
        return matches.Count > 0 || openTarget is null
            ? matches
            : AppCommandNames.Match(commands, openTarget, allowApproximate: approximate);
    }

    private async Task<string?> RunChosenSequenceAsync(IReadOnlyList<AppCommand> options, Action<AppCommand?> onMatched)
    {
        var chosen = await ChooseCommandAsync(options);
        if (chosen is null)
            return null;
        onMatched(chosen);
        return await RunCommandStepsAsync(chosen.Steps!, "");
    }

    private Task<AppCommand?> ChooseCommandAsync(IReadOnlyList<AppCommand> options) =>
        ChooseAsync(options, item => item.Name, item => item.ExePath.Length > 0
            ? item.ExePath : item.BuiltInCommand ?? string.Join(" → ", item.Steps?.Select(step =>
                StepOptions.FirstOrDefault(option => option.Kind == step.Kind)?.Label + " " + step.Argument) ?? []));

    private async Task<string?> SetRequestedMusicVolumeAsync(string input)
    {
        int? volume = MusicCommand.ReadVolumeReply(input);
        if (volume is null)
        {
            if (request is not { } target)
                return "Назови громкость музыки от 0 до 100 процентов.";

            StopListening();
            SetAvatarListening(voice is not null);
            var inputDevice = voice;
            inputDevice?.SetCommandListening(true);
            var pending = target.AskVolumeAsync();
            inputDevice?.SetNumberReply(number => Dispatcher.InvokeAsync(() =>
            {
                if (!pending.IsCompleted && voice == inputDevice && request == target)
                    target.SubmitVolumeReply(number);
            }));
            try { volume = await pending; }
            finally
            {
                inputDevice?.EndCommandListening();
                SetAvatarListening(false);
            }
            if (volume is null)
                return "Изменение громкости отменено.";
        }

        return MusicPlayer.Run(MusicAction.Volume, volume.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<string?> PlayRequestedTrackAsync(string query, bool showPlayer)
    {
        var tracks = MusicPlayer.AvailableTracks();
        if (tracks.Length == 0)
            return "В музыкальной библиотеке пока нет треков.";

        var (automatic, suggestions) = MusicPlayer.ResolveTrack(tracks, query, settings.MusicTrackAliases);
        var options = suggestions.Concat(tracks.OrderBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase))
            .Distinct().ToArray();
        string heading = string.IsNullOrWhiteSpace(query) ? "Выбрать трек" :
            suggestions.Length > 0 ? "Выбрать похожий трек" : "Совпадений нет. Выбрать трек";
        var chosen = automatic ?? await ChooseAsync(options, track => track.Title,
            track => $"{track.Folder.Label} · {Path.GetFileName(track.Path)}", heading,
            filter => MusicPlayer.ResolveTrack(tracks, filter).Suggestions
                .Concat(MusicTrackMatch.SearchLocal(tracks, filter)).Distinct(), suggestions.Length > 0 || query.Length == 0);
        if (chosen is null)
            return null;

        string? error = MusicPlayer.PlayTrack(chosen);
        if (error is null && automatic is null && AppCommandNames.Normalize(query) is { Length: > 0 } key &&
            key != AppCommandNames.Normalize(chosen.Title))
        {
            var aliases = new Dictionary<string, string>(settings.MusicTrackAliases ?? new());
            aliases[key] = chosen.Path;
            settings = settings with { MusicTrackAliases = aliases };
            SaveSettings();
        }
        if (error is null && showPlayer)
            ShowMusicPlayer();
        return error;
    }

    private string PreferMusicTrackTranscript(string primary, IEnumerable<string> alternatives)
    {
        if (MusicCommand.Parse(primary) is not { Action: MusicAction.Track, Argument.Length: > 0 } track)
            return primary;
        var tracks = MusicPlayer.AvailableTracks();
        if (MusicPlayer.ResolveTrack(tracks, track.Argument, settings.MusicTrackAliases).Automatic is not null)
            return primary;
        var original = FindCommandSequence(primary)?.Command;
        var digits = track.Argument.Where(char.IsDigit).ToArray();
        var matches = alternatives.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(text => FindCommandSequence(text)?.Command == original)
            .Select(text => (Text: text, Parsed: MusicCommand.Parse(text)))
            .Where(candidate => candidate.Parsed is { Action: MusicAction.Track, Argument.Length: > 0 } parsed &&
                (digits.Length == 0 || digits.SequenceEqual(parsed.Argument.Where(char.IsDigit))))
            .Select(candidate => (candidate.Text, Track: MusicPlayer.ResolveTrack(tracks, candidate.Parsed!.Value.Argument,
                settings.MusicTrackAliases).Automatic))
            .Where(candidate => candidate.Track is not null).DistinctBy(candidate => candidate.Track).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Text : primary;
    }

    private string PreferMusicCategoryTranscript(string primary, IEnumerable<string> alternatives)
    {
        if (MusicCommand.Parse(primary) is not { Action: MusicAction.Category, Argument.Length: > 0 } category)
            return primary;

        var folders = MusicPlayer.LibraryFolders;
        string library = MusicPlayer.LibraryFolder;
        if (ResolveMusicCategory(folders, library, category.Argument).Automatic is not null)
            return primary;

        var originalCommand = FindCommandSequence(primary)?.Command;
        var numbers = category.Argument.Where(char.IsDigit).ToArray();
        var matches = alternatives.Select(text => (Text: text, Command: MusicCommand.Parse(text)))
            .Where(candidate => candidate.Command is { Action: MusicAction.Category, Argument.Length: > 0 } parsed &&
                (numbers.Length == 0 || numbers.SequenceEqual(parsed.Argument.Where(char.IsDigit))) &&
                FindCommandSequence(candidate.Text)?.Command == originalCommand)
            .Select(candidate => (candidate.Text, Folder: ResolveMusicCategory(folders, library, candidate.Command!.Value.Argument).Automatic))
            .Where(candidate => candidate.Folder is not null)
            .DistinctBy(candidate => candidate.Folder!.Path).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Text : primary;
    }

    private async Task<string?> PlayRequestedCategoryAsync(string query, bool showPlayer)
    {
        var folders = MusicPlayer.LibraryFolders;
        var (automatic, options) = ResolveMusicCategory(folders, MusicPlayer.LibraryFolder, query);
        if (folders.Length == 0)
            return "В музыкальной библиотеке пока нет категорий.";

        var chosen = automatic ?? await ChooseAsync(options, folder => folder.Label, _ => "",
            question: "Какую музыкальную категорию включить?");
        if (chosen is null)
            return null;

        string? error = MusicPlayer.PlayCategory(chosen);
        if (error is null && showPlayer)
            ShowMusicPlayer();
        return error;
    }

    private static (MusicFolder? Automatic, MusicFolder[] Options) ResolveMusicCategory(
        MusicFolder[] folders, string libraryFolder, string query)
    {
        if (AppCommandNames.Normalize(query).Length == 0)
            return (folders.FirstOrDefault(folder => folder.Path == libraryFolder), folders);

        var ranked = LibraryNameMatch.Rank(folders, folder => folder.Label, query, allowShortNames: true);
        return (LibraryNameMatch.Best(ranked, minimumLead: 3),
            ranked.Select(item => item.Item).Concat(folders).DistinctBy(folder => folder.Path).ToArray());
    }

    private async Task<T?> ChooseAsync<T>(IReadOnlyList<T> options, Func<T, string> title, Func<T, string> detail,
        string? question = null, Func<string, IEnumerable<T>>? search = null, bool hasSuggestions = true)
        where T : class
    {
        if (options.Count == 0 || (options.Count == 1 && question is null))
            return options.FirstOrDefault();
        if (clarificationWindow is not null)
            return null;

        var shown = question is null ? options.Take(ClarificationWindow.MaxOptions).ToArray() : options.ToArray();
        var indices = search is null ? null : shown.Select((item, index) => (item, index)).ToDictionary(pair => pair.item, pair => pair.index);
        var picker = new ClarificationWindow(shown.Select(item => (title(item), detail(item))).ToArray(), voice is not null,
            search is null ? null : filter => string.IsNullOrWhiteSpace(filter)
                ? Enumerable.Range(0, shown.Length)
                : search(filter).Where(indices!.ContainsKey).Select(item => indices![item]), hasSuggestions)
        {
            Opacity = OverlayOpacity.Value
        };
        if (question is not null)
            picker.Question.Text = question;
        var source = request;
        void CancelWithRequest(object? sender, EventArgs e) => picker.Close();
        if (source is not null)
            source.Closed += CancelWithRequest;
        clarificationWindow = picker;
        voice?.SetCommandListening(true);
        try
        {
            picker.Show();
            if (NikaVoiceEnabled.IsChecked == true)
                _ = nikaVoice.SpeakAsync(question ?? (shown.Length == 2 ? "Первый или второй?" : "Какой вариант выбрать?"),
                    NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration),
                    () => ReferenceEquals(clarificationWindow, picker) && picker.IsVisible);
            return await picker.Selection is int index ? shown[index] : null;
        }
        finally
        {
            clarificationWindow = null;
            if (voiceDeadline == 0)
                voice?.EndCommandListening();
            if (source is not null)
                source.Closed -= CancelWithRequest;
        }
    }
}
