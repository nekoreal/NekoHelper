namespace NekoHelper.App;

public partial class MainWindow
{
    private bool CanUseTranscriptImmediately(string text, IReadOnlyList<string> alternatives, string? greeting)
    {
        if (ImmediateVoiceAction(text) is not { } action)
            return false;

        foreach (string alternative in alternatives)
        {
            string candidate = CommandText.WithoutWakeGreeting(
                WithoutVoiceWake(CommandText.CleanTranscript(alternative)), greeting);
            if (!string.IsNullOrWhiteSpace(candidate) && ImmediateVoiceAction(candidate) != action)
                return false;
        }
        return true;
    }

    private (StepKind Kind, AppCommand? Command)? ImmediateVoiceAction(string text)
    {
        if (SpokenCommandQueue.Split(text).Length != 1)
            return null;

        var commands = (settings.AppCommands ?? []).Where(command => command.Steps is { Length: > 0 }).ToArray();
        var exact = MatchSequenceNames(commands, text, null, approximate: false);
        if (exact.Count > 1)
            return null;
        if (exact.Count == 0)
        {
            var phrases = MatchCommandPhrases(commands, text);
            if (phrases.Length > 1 && phrases[0].Specificity == phrases[1].Specificity)
                return null;
        }

        if (FindCommandSequence(text) is { } match)
        {
            if (match.Argument.Length != 0 ||
                match.Command.Steps is not [{ Argument.Length: 0 } step])
                return null;
            return step.Kind is StepKind.ShowOverlay or StepKind.HideOverlay or StepKind.ShowMusic or
                StepKind.PauseMusic or StepKind.StopMusic or StepKind.NextTrack or StepKind.PreviousTrack or StepKind.ToggleMusicOrder or
                StepKind.MusicLouder or StepKind.MusicQuieter or StepKind.Music
                ? (step.Kind, match.Command) : null;
        }

        if (IsHideOverlayCommand(text))
            return (StepKind.HideOverlay, null);

        return MusicCommand.Parse(text) switch
        {
            { Action: MusicAction.Show } => (StepKind.ShowMusic, null),
            { Action: MusicAction.Play } => (StepKind.Music, null),
            { Action: MusicAction.Pause } => (StepKind.PauseMusic, null),
            { Action: MusicAction.Stop } => (StepKind.StopMusic, null),
            { Action: MusicAction.Next } => (StepKind.NextTrack, null),
            { Action: MusicAction.Previous } => (StepKind.PreviousTrack, null),
            { Action: MusicAction.ToggleOrder } => (StepKind.ToggleMusicOrder, null),
            { Action: MusicAction.Louder } => (StepKind.MusicLouder, null),
            { Action: MusicAction.Quieter } => (StepKind.MusicQuieter, null),
            _ => null
        };
    }
}
