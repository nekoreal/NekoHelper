using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace NekoHelper.App;

public partial class MainWindow
{
    private string? StartMusicRecognition(string source, bool speakTrackTitle = false)
    {
        if (!MusicRecognition.IsValidSource(source))
            return "Выбери «Микрофон» или «Звук компьютера».";
        if (MusicRecognition.FindTool() is not { } tool)
            return "Модуль Shazam отсутствует. Собери его скриптом scripts/install-shazam-tool.ps1.";

        bool useMicrophone = CommandText.PhraseKey(source) == "микрофон";
        int? microphone = (VoiceMicrophonePicker.SelectedItem as VoiceMicrophone)?.DeviceNumber;
        if (useMicrophone && microphone is null)
            return "Выбери доступный микрофон в настройках голоса.";

        _ = ListenForMusicAsync(tool, useMicrophone, microphone, speakTrackTitle);
        return null;
    }

    private async Task ListenForMusicAsync(string tool, bool useMicrophone, int? microphone, bool speakTrackTitle)
    {
        answerWindow?.Close();
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(scenarioLifetime.Token);
        RecognizedTrack? track = null;
        long speechUntil = 0;
        var card = new AnswerWindow(() =>
        {
            if (track is { } match)
                MusicPlayer.ShowMusicSearch(match.SearchText);
        }, "Найти музыку", "", compact: true) { KeepOpenOnAction = true };
        answerWindow = card;
        card.Closed += (_, _) =>
        {
            closed.Cancel();
            if (Environment.TickCount64 < speechUntil)
                nikaVoice.Stop();
            if (answerWindow == card)
                answerWindow = null;
        };
        CancellationTokenSource? currentAttempt = null;
        TaskCompletionSource? nextSearch = null;
        var listenAgain = card.AddSecondaryAction(_ => nextSearch?.TrySetResult());
        listenAgain.Content = "Слушать снова";
        listenAgain.Visibility = Visibility.Collapsed;
        var switchSource = card.AddSecondaryAction(button =>
        {
            useMicrophone = !useMicrophone;
            button.Content = useMicrophone ? "На звук компьютера" : "На микрофон";
            currentAttempt?.Cancel();
        });
        switchSource.IsEnabled = microphone.HasValue;
        if (microphone is null)
            switchSource.ToolTip = "Выбери доступный микрофон в настройках голоса.";
        card.Show();
        try
        {
            while (true)
            {
                closed.Token.ThrowIfCancellationRequested();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                currentAttempt = attempt;
                switchSource.Content = useMicrophone ? "На звук компьютера" : "На микрофон";
                card.SetStatus(useMicrophone ? "Слушаю микрофон…" : "Слушаю звук компьютера…");
                try
                {
                    long remainingSpeech = speechUntil - Environment.TickCount64;
                    if (remainingSpeech > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(remainingSpeech), attempt.Token);
                    byte[] audio = await MusicRecognition.CaptureAsync(useMicrophone ? microphone : null, attempt.Token);
                    attempt.Token.ThrowIfCancellationRequested();
                    if (audio.Length == 0)
                        continue;

                    card.SetStatus("Распознаю песню…");
                    var match = await MusicRecognition.RecognizeAsync(tool, audio, attempt.Token);
                    attempt.Token.ThrowIfCancellationRequested();
                    if (match is null)
                        continue;

                    track = match;
                    var artwork = match.Artwork;
                    card.Height = Math.Min(artwork.Length == 0 ? 180 : 285, SystemParameters.WorkArea.Height - 24);
                    card.SetAnswer(match.SearchText, artwork);
                    card.SetActionVisible(true);
                    card.SetStatus("Песня найдена. Прослушивание остановлено.");
                    currentAttempt = null;
                    nextSearch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    listenAgain.Visibility = Visibility.Visible;
                    if (speakTrackTitle && NikaVoiceEnabled.IsChecked == true)
                        await nikaVoice.SpeakAsync(match.Title, NikaVoiceVolume.Value, duration =>
                            speechUntil = Environment.TickCount64 + (long)duration.TotalMilliseconds,
                            canPlay: () => !attempt.IsCancellationRequested && answerWindow == card);
                    await nextSearch.Task.WaitAsync(closed.Token);
                    nextSearch = null;
                    listenAgain.Visibility = Visibility.Collapsed;
                }
                catch (OperationCanceledException) when (attempt.IsCancellationRequested)
                {
                    // Closing or switching sources cancels the current sample.
                }
                catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or
                    COMException or NAudio.MmException or TimeoutException or OperationCanceledException or JsonException)
                {
                    System.Diagnostics.Debug.WriteLine(error);
                    if (!closed.IsCancellationRequested)
                    {
                        card.SetStatus("Повторю попытку через несколько секунд…");
                        await Task.Delay(TimeSpan.FromSeconds(3), closed.Token);
                    }
                }
                finally
                {
                    currentAttempt = null;
                }
            }
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested)
        {
            if (answerWindow == card)
                card.Close();
        }
    }
}
