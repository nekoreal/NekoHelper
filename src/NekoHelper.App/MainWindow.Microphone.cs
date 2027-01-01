using System.Windows;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class MainWindow
{
    private readonly DispatcherTimer voiceLevelTimer = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(100) };

    private void InitializeVoiceLevel()
    {
        voiceLevelTimer.Tick += (_, _) => RefreshVoiceLevel();
        VoiceBoost.Value = Math.Clamp(settings.VoiceBoostDb, 0, VoiceSignal.MaximumBoostDb);
        ApplyVoiceBoost((int)VoiceBoost.Value);
    }

    private void ChangeVoiceBoost(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;
        int db = (int)Math.Round(e.NewValue);
        if (db == settings.VoiceBoostDb)
            return;
        ApplyVoiceBoost(db);
        ScheduleSettingsSave();
    }

    private void ApplyVoiceBoost(int db)
    {
        settings = settings with { VoiceBoostDb = db };
        if (voice is not null)
            voice.Signal.BoostDb = db;
        VoiceBoostLabel.Text = db == 0 ? "Выкл." : $"До +{db} дБ";
        VoiceBoostHint.Text = db == 0
            ? "Ника слушает исходный звук без усиления и фильтра шума."
            : "Ника приглушает постоянный шум и усиливает тихий голос. На звук в записи и других приложениях это не влияет.";
    }

    private void VoiceLevelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateVoiceLevelTimer();

    private void UpdateVoiceLevelTimer()
    {
        voiceLevelTimer.IsEnabled = voice is not null && VoiceLevelPanel.IsVisible;
        if (voiceLevelTimer.IsEnabled)
            RefreshVoiceLevel();
    }

    private void RefreshVoiceLevel()
    {
        int peak = voice?.Signal.Peak ?? 0;
        double db = peak == 0 ? -80 : Math.Max(-80, Math.Round(20 * Math.Log10(peak / 32768d)));
        VoiceLevel.Value = db;
        string label = peak == 0 ? "Тишина" : $"{db:0} дБ";
        if (VoiceLevelText.Text != label)
            VoiceLevelText.Text = label;
    }
}
