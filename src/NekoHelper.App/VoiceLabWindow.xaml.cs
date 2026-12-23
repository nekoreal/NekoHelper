using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

public partial class VoiceLabWindow : Window
{
    private sealed record Speaker(string Id, string Label);
    private sealed record Preset(string Label, int SpeakerIndex, double Tempo, double Pitch);

    private readonly NikaVoice player = new();
    private readonly Action<TimeSpan> beforePlayback;
    private int previewVersion;

    internal VoiceLabWindow(double volume, Action<TimeSpan> beforePlayback)
    {
        this.beforePlayback = beforePlayback;
        InitializeComponent();
        Speakers.ItemsSource = new Speaker[]
        {
            new("xenia", "Xenia"), new("kseniya", "Kseniya"), new("baya", "Baya"),
            new("aidar", "Aidar"), new("eugene", "Eugene")
        };
        Presets.ItemsSource = new Preset[]
        {
            new("Оригинальная Xenia", 0, 1, 0),
            new("Сонная Ника", 0, 0.9, 0.8),
            new("Игривый отклик", 0, 1.08, 2.2),
            new("Мягкая и спокойная", 1, 0.94, 1),
            new("Бодрая Ника", 2, 1.05, 1.6)
        };
        Presets.SelectedIndex = 0;
        Examples.ItemsSource = new[]
        {
            "М? Я слушаю.", "Угу, что такое?", "О, нашла! Включаю.", "Хм, повтори, пожалуйста.",
            "Через пять минут напомню тебе сделать перерыв."
        };
        Examples.SelectedIndex = 0;
        Volume.Value = volume;
        if (!player.Available)
        {
            Status.Text = "Локальная модель Silero или её среда запуска недоступна.";
            SetBusy(false);
        }
        Closed += (_, _) =>
        {
            previewVersion++;
            player.Dispose();
        };
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Presets.SelectedItem is not Preset preset)
            return;
        Speakers.SelectedIndex = preset.SpeakerIndex;
        Tempo.Value = preset.Tempo;
        Pitch.Value = preset.Pitch;
    }

    private void ExampleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Examples.SelectedItem is string example)
            Sample.Text = example;
    }

    private async void PlaySample(object sender, RoutedEventArgs e)
    {
        if (Speakers.SelectedItem is Speaker speaker)
            await ListenAsync(speaker.Id, Tempo.Value, Pitch.Value);
    }

    private async void PlayOriginal(object sender, RoutedEventArgs e) => await ListenAsync("xenia", 1, 0);

    private async Task ListenAsync(string speaker, double tempo, double pitch)
    {
        string text = Sample.Text.Trim();
        if (text.Length == 0 || Volume.Value == 0)
        {
            Status.Text = text.Length == 0 ? "Введи фразу для озвучивания." : "Прибавь громкость.";
            return;
        }

        int version = ++previewVersion;
        SetBusy(true);
        Status.Text = "Готовлю фразу…";
        bool started = await player.PreviewAsync(text, speaker, tempo, pitch, Volume.Value, beforePlayback);
        if (version != previewVersion)
            return;
        Status.Text = started ? "" : "Не удалось воспроизвести фразу. Проверь локальный голос и FFmpeg.";
        SetBusy(false);
    }

    private void StopSample(object sender, RoutedEventArgs e)
    {
        previewVersion++;
        player.Stop();
        Status.Text = "";
        SetBusy(false);
    }

    private void SetBusy(bool busy) => PlayButton.IsEnabled = OriginalButton.IsEnabled = !busy && player.Available;
}

public partial class MainWindow
{
    private void OpenVoiceLab(object sender, RoutedEventArgs e)
    {
        var window = new VoiceLabWindow(NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration))
        {
            Owner = this, Topmost = Topmost
        };
        foreach (var type in new[] { typeof(Button), typeof(TextBox), typeof(ComboBox), typeof(Slider) })
            if (TryFindResource(type) is Style style)
                window.Resources[type] = style;
        window.ShowDialog();
    }
}
