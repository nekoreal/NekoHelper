using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

public partial class MainWindow
{
    private QwenVoiceProfile? qwenProfile;
    private CancellationTokenSource? qwenPreparation;
    private bool prepareQwenAgain;
    private bool qwenClosing;
    private string? lastQwenGreeting;

    private void InitializeVoiceChoice()
    {
        NikaVoiceChoice.SelectedIndex = settings.UseQwenVoice ? 1 : 0;
        LoadQwenProfile();
    }

    private void LoadQwenProfile()
    {
        qwenPreparation?.Cancel();
        qwenProfile = null;
        lastQwenGreeting = null;
        QwenProfileControls.Visibility = settings.UseQwenVoice ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            if (settings.UseQwenVoice && (settings.QwenProfilePath ?? QwenVoice.DefaultProfile) is { } path)
                qwenProfile = QwenVoiceProfile.Load(path);
            QwenProfileStatus.Text = qwenProfile?.Name ?? "Профиль Qwen недоступен. Используется Xenia.";
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            QwenProfileStatus.Text = "Не удалось открыть профиль. Используется Xenia.";
        }

        PreviewNikaVoiceButton.IsEnabled = nikaVoice.Available || nikaVoice.ListeningAvailable ||
            (qwenProfile is { } profile && CurrentListeningPhrases.Any(text => QwenVoice.PreparedClip(profile, text) is not null));
    }

    private void ChangeVoiceChoice(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        settings = settings with { UseQwenVoice = NikaVoiceChoice.SelectedIndex == 1 };
        SaveSettings();
        LoadQwenProfile();
        _ = PrepareListeningPhrasesAsync();
    }

    private void ChooseQwenProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Голосовой профиль (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            QwenVoiceProfile.Load(dialog.FileName);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            QwenProfileStatus.Text = "Не удалось открыть профиль. Проверь JSON и эталонный WAV рядом с ним.";
            return;
        }

        SetQwenProfile(dialog.FileName);
    }

    private void ResetQwenProfile(object sender, RoutedEventArgs e) => SetQwenProfile(null);

    private void SetQwenProfile(string? path)
    {
        settings = settings with { QwenProfilePath = path };
        SaveSettings();
        LoadQwenProfile();
        _ = PrepareListeningPhrasesAsync();
    }

    private void PrepareQwenVoice(object sender, RoutedEventArgs e) => _ = PrepareQwenAsync();

    private async Task PrepareQwenAsync()
    {
        if (qwenClosing || qwenProfile is not { } profile)
            return;
        if (recording is not null || replayCapture is not null)
        {
            QwenProfileStatus.Text = "Подготовка Qwen приостановлена на время захвата видео.";
            return;
        }
        if (qwenPreparation is not null)
        {
            prepareQwenAgain = true;
            return;
        }

        using var preparation = new CancellationTokenSource();
        qwenPreparation = preparation;
        try
        {
            var steps = (settings.AppCommands ?? []).SelectMany(command => command.Steps ?? [])
                .Concat((settings.ModePresets?.Values.AsEnumerable() ?? []).SelectMany(mode => mode.EntrySteps ?? []))
                .Concat((settings.ApplicationEvents ?? []).SelectMany(rule => rule.Steps));
            var phrases = CurrentListeningPhrases.Concat(steps.Where(step => step.Kind == StepKind.Speak &&
                !step.Argument.Contains("{запрос}", StringComparison.OrdinalIgnoreCase)).SelectMany(step => SpeechLines(step.Argument)));
            QwenProfileStatus.Text = $"{profile.Name} · подготовка фраз…";
            await QwenVoice.PrepareAsync(profile, phrases, preparation.Token);
            if (qwenProfile == profile)
            {
                QwenProfileStatus.Text = $"{profile.Name} · фразы готовы";
                PreviewNikaVoiceButton.IsEnabled = true;
            }
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            if (qwenProfile == profile && !qwenClosing)
                QwenProfileStatus.Text = $"{profile.Name} · подготовка приостановлена";
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (qwenProfile == profile)
                QwenProfileStatus.Text = QwenVoice.Available
                    ? "Не удалось подготовить Qwen. Для остальных фраз используется Xenia."
                    : "Локальная модель Qwen недоступна. Готовые фразы работают, остальные озвучивает Xenia.";
        }
        finally
        {
            qwenPreparation = null;
            if (prepareQwenAgain)
            {
                prepareQwenAgain = false;
                _ = PrepareQwenAsync();
            }
        }
    }

    private bool PlayConfiguredListening(Action<string, TimeSpan> beforePlayback)
    {
        if (qwenProfile is { } profile && NikaVoiceVolume.Value > 0)
        {
            var ready = CurrentListeningPhrases.Select(text => (Text: text, Clip: QwenVoice.PreparedClip(profile, text)))
                .Where(item => item.Clip is not null).ToArray();
            if (ready.Length > 0)
            {
                var variants = ready.Length > 1 ? ready.Where(item => item.Text != lastQwenGreeting).ToArray() : ready;
                var selected = variants[Random.Shared.Next(variants.Length)];
                if (nikaVoice.PlayClip(selected.Clip!, NikaVoiceVolume.Value, duration => beforePlayback(selected.Text, duration)))
                {
                    lastQwenGreeting = selected.Text;
                    return true;
                }
            }
        }
        return nikaVoice.PlayListening(CurrentListeningPhrases, NikaVoiceVolume.Value, beforePlayback);
    }

    private static string[] SpeechLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task<bool> SpeakConfiguredAsync(string text, bool fixedSpeech)
    {
        double volume = NikaVoiceVolume.Value;
        if (volume <= 0)
            return true;
        void BeforePlayback(TimeSpan duration) => voice?.IgnorePlayback(duration);

        if (fixedSpeech && qwenProfile is { } profile)
        {
            if (QwenVoice.PreparedClip(profile, text) is { } clip && nikaVoice.PlayClip(clip, volume, BeforePlayback))
                return true;
            _ = PrepareQwenAsync();
        }

        if (!nikaVoice.Available)
            return false;
        await nikaVoice.SpeakAsync(text, volume, BeforePlayback);
        return true;
    }
}
