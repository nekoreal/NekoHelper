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

    private async Task<string?> PlayRequestedTrackAsync(string query, bool showPlayer)
    {
        if (AppCommandNames.Normalize(query).Length == 0)
            return "Назови трек из музыкальной библиотеки.";

        var options = MusicPlayer.FindTrackOptions(query);
        if (options.Length == 0)
            return $"Не нашла трек «{query}» в музыкальной библиотеке.";
        var chosen = await ChooseAsync(options, track => track.Title,
            track => $"{track.Folder.Label} · {Path.GetFileName(track.Path)}");
        if (chosen is null)
            return null;

        string? error = MusicPlayer.PlayTrack(chosen);
        if (error is null && showPlayer)
            ShowMusicPlayer();
        return error;
    }

    private async Task<T?> ChooseAsync<T>(IReadOnlyList<T> options, Func<T, string> title, Func<T, string> detail)
        where T : class
    {
        if (options.Count < 2)
            return options.FirstOrDefault();
        if (clarificationWindow is not null)
            return null;

        var shown = options.Take(ClarificationWindow.MaxOptions).ToArray();
        var picker = new ClarificationWindow(shown.Select(item => (title(item), detail(item))).ToArray(), voice is not null)
        {
            Opacity = OverlayOpacity.Value
        };
        var source = request;
        void CancelWithRequest(object? sender, EventArgs e) => picker.Close();
        if (source is not null)
            source.Closed += CancelWithRequest;
        clarificationWindow = picker;
        try
        {
            picker.Show();
            if (NikaVoiceEnabled.IsChecked == true)
                _ = nikaVoice.SpeakAsync(shown.Length == 2 ? "Первый или второй?" : "Какой вариант выбрать?",
                    NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration),
                    () => ReferenceEquals(clarificationWindow, picker) && picker.IsVisible);
            return await picker.Selection is int index ? shown[index] : null;
        }
        finally
        {
            clarificationWindow = null;
            if (source is not null)
                source.Closed -= CancelWithRequest;
        }
    }
}