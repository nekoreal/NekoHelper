using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NekoHelper.App;

public partial class RequestWindow : Window
{
    private readonly Func<string, Task<string?>> execute;
    private readonly Func<string, IReadOnlyList<CommandSuggestion>> suggest;
    private bool submitting;
    private bool suppressSuggestions;
    private bool closed;
    private TaskCompletionSource<int?>? volumeReply;
    internal bool AwaitingVolume => volumeReply is not null;
    internal const string VolumePrompt = "Повтори число от 0 до 100, например «пять процентов», или введи его и нажми Enter.";

    internal RequestWindow(Func<string, Task<string?>> execute, Func<string, IReadOnlyList<CommandSuggestion>> suggest)
    {
        this.execute = execute;
        this.suggest = suggest;
        InitializeComponent();
        Rect area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + 16;
    }

    public void FocusInput()
    {
        Activate();
        CommandInput.Focus();
    }

    public void ShowTranscript(string text)
    {
        SetInput(text);
        HideSuggestions();
    }

    public void ShowListening(bool listening)
    {
        if (!AwaitingVolume)
            Status.Text = listening ? "Слушаю команду…" : "Enter — выполнить · Esc — закрыть";
    }

    public void ShowVoiceStatus(string text) => Status.Text = text;

    public Task SubmitTranscriptAsync(string text)
    {
        ShowTranscript(text);
        return SubmitAsync();
    }

    internal async Task<int?> AskVolumeAsync()
    {
        if (closed || volumeReply is not null)
            return null;

        var response = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        volumeReply = response;
        SetInput(string.Empty);
        HideSuggestions();
        Status.Text = VolumePrompt;
        try { return await response.Task; }
        finally { volumeReply = null; }
    }

    internal void SubmitVolumeReply(string text, IEnumerable<string>? alternatives = null)
    {
        if (volumeReply is not { Task.IsCompleted: false } response)
            return;

        if (MusicCommand.ReadVolumeReply(text) is int value)
        {
            response.TrySetResult(value);
            return;
        }

        var values = (alternatives ?? []).Select(MusicCommand.ReadVolumeReply)
            .OfType<int>().Distinct().Take(2).ToArray();
        if (values.Length == 1)
            response.TrySetResult(values[0]);
        else if (!string.IsNullOrWhiteSpace(text))
            Status.Text = VolumePrompt;
    }

    internal void CancelVolumeReply() => volumeReply?.TrySetResult(null);

    internal event Action? Dismissed;

    private void DismissRequest(object sender, RoutedEventArgs e) => Dismiss();

    private void Dismiss()
    {
        Dismissed?.Invoke();
        Close();
    }

    private async void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
            return;
        }
        if (Suggestions.Visibility == Visibility.Visible && e.Key is Key.Up or Key.Down)
        {
            int next = Suggestions.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
            Suggestions.SelectedIndex = next < 0 ? Suggestions.Items.Count - 1 : next % Suggestions.Items.Count;
            Suggestions.ScrollIntoView(Suggestions.SelectedItem);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (AwaitingVolume)
            SubmitVolumeReply(CommandInput.Text);
        else if (Suggestions.SelectedItem is CommandSuggestion suggestion)
            await ApplySuggestionAsync(suggestion);
        else
            await SubmitAsync();
    }

    private void UpdateSuggestions(object sender, TextChangedEventArgs e)
    {
        if (suppressSuggestions || AwaitingVolume || Suggestions is null)
            return;
        if (SpokenCommandQueue.Split(CommandInput.Text).Length > 1)
        {
            HideSuggestions();
            return;
        }
        var results = suggest(CommandInput.Text).Concat(CommandText.Suggest(CommandInput.Text))
            .DistinctBy(item => item.Command, StringComparer.CurrentCultureIgnoreCase).Take(5).ToArray();
        Suggestions.ItemsSource = results;
        Suggestions.SelectedIndex = -1;
        Suggestions.Visibility = results.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ChooseSuggestion(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Suggestions, source) is ListBoxItem { Content: CommandSuggestion suggestion })
        {
            e.Handled = true;
            await ApplySuggestionAsync(suggestion);
        }
    }

    private async Task ApplySuggestionAsync(CommandSuggestion suggestion)
    {
        if (submitting)
            return;
        string text = suggestion.Command;
        if (!suggestion.Execute)
            text += " ";
        SetInput(text);
        HideSuggestions();
        CommandInput.Focus();
        CommandInput.CaretIndex = CommandInput.Text.Length;
        if (suggestion.Execute)
            await SubmitAsync();
    }

    private void SetInput(string text)
    {
        suppressSuggestions = true;
        try { CommandInput.Text = text; }
        finally { suppressSuggestions = false; }
    }

    private void HideSuggestions()
    {
        Suggestions.SelectedIndex = -1;
        Suggestions.Visibility = Visibility.Collapsed;
    }

    private async Task SubmitAsync()
    {
        if (submitting || string.IsNullOrWhiteSpace(CommandInput.Text))
            return;

        submitting = true;
        Status.Text = "Выполняю…";
        string? message = await execute(CommandInput.Text.Trim());
        submitting = false;
        if (closed)
            return;
        if (message is null)
            Close();
        else
            Status.Text = message;
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        CancelVolumeReply();
        base.OnClosed(e);
    }
}
