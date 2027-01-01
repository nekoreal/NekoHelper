using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

public partial class MainWindow
{
    private sealed record StepOption(StepKind Kind, string Label, string Description);
    private sealed record NoticeColorOption(NoticeColor Color, string Label);

    private static readonly NoticeColorOption[] NoticeColors =
    [
        new(NoticeColor.Neutral, "Серый"), new(NoticeColor.Green, "Зелёный"),
        new(NoticeColor.Blue, "Синий"), new(NoticeColor.Amber, "Янтарный"),
        new(NoticeColor.Red, "Красный"), new(NoticeColor.Purple, "Фиолетовый")
    ];

    private sealed record AvatarColorOption(string Label, string Hex);

    private static readonly AvatarColorOption[] AvatarColors =
    [
        new("Без обводки", ""), new("Красный", "#F07079"), new("Оранжевый", "#EDA76B"),
        new("Жёлтый", "#F4D572"), new("Зелёный", "#71D4A0"), new("Голубой", "#77C7F0"),
        new("Фиолетовый", "#B498EF"), new("Розовый", "#F2A1CD"), new("Белый", "#E6E8EE")
    ];

    private static readonly StepOption[] StepOptions =
    [
        new(StepKind.Wait, "Ожидание", "Ждёт указанное число секунд перед следующим действием."),
        new(StepKind.Call, "Вызвать команду", "Выполняет другую команду вместе с её действиями."),
        new(StepKind.ScheduleReminder, "Поставить напоминание", "Устанавливает таймер или напоминание на указанное время. Ника озвучит его, когда время выйдет."),
        new(StepKind.ShutdownComputer, "Выключить компьютер", "При срабатывании даёт 15 секунд на отмену. Укажи задержку, например «30 минут», чтобы запланировать команду."),
        new(StepKind.CancelShutdown, "Отменить выключение", "Удаляет запланированное выключение из отложенных команд."),
        new(StepKind.MinimizeAllWindows, "Свернуть все окна", "Сворачивает окна через рабочий стол Windows."),
        new(StepKind.MinimizeFocusedWindow, "Свернуть активное окно", "Сворачивает окно, которое было активно при вызове Ники."),
        new(StepKind.CloseFocusedWindow, "Закрыть активное окно", "Отправляет запрос на закрытие окна, которое было активно при вызове Ники."),
        new(StepKind.PauseVideo, "Поставить видео на паузу", "Ставит видео на паузу во вкладке Ники или через медиасессию Windows."),
        new(StepKind.ResumeVideo, "Продолжить видео", "Продолжает видео во вкладке Ники или через медиасессию Windows."),
        new(StepKind.ToggleVideo, "Переключить воспроизведение видео", "Переключает видео между паузой и воспроизведением."),
        new(StepKind.SetNotifications, "Переключить уведомления", "Включает или выключает всплывающие уведомления. Пустое поле меняет текущее состояние."),
        new(StepKind.ShowNotification, "Показать уведомление", "Показывает уведомление с заданными текстом, цветом и временем на экране."),
        new(StepKind.SetAvatarColor, "Сменить цвет аватара", "Меняет цвет обводки аватара. Пустое поле убирает обводку."),
        new(StepKind.SwitchMode, "Переключить режим", "Включает выбранный режим и выполняет его действия."),
        new(StepKind.StartGame, "Запустить игру", "Запускает игру Steam по названию. Если поле пустое, открывает список установленных игр."),
        new(StepKind.AddRecordingMarker, "Отметить момент записи", "Ставит метку на текущем времени записи. Можно указать название метки."),
        new(StepKind.ShowRecordingMarkers, "Показать метки записи", "Открывает сохранённую запись со списком меток для перехода к нужному моменту."),
        new(StepKind.StartRecording, "Начать запись", "Начинает запись с источниками и качеством из настроек."),
        new(StepKind.StopRecording, "Остановить запись", "Завершает текущую запись и сохраняет файл."),
        new(StepKind.ToggleRecording, "Переключить запись", "Начинает запись или завершает её, если она уже идёт."),
        new(StepKind.StartReplay, "Включить мгновенный повтор", "Начинает сохранять последние минуты происходящего в буфер."),
        new(StepKind.StopReplay, "Выключить мгновенный повтор", "Останавливает буфер мгновенного повтора."),
        new(StepKind.ToggleReplay, "Переключить мгновенный повтор", "Включает или выключает буфер мгновенного повтора."),
        new(StepKind.ShowLastReplay, "Показать последний повтор", "Открывает последний сохранённый повтор в плеере Windows по умолчанию."),
        new(StepKind.SaveReplay, "Сохранить повтор", "Сохраняет последние секунды или минуты из буфера в видеофайл."),
        new(StepKind.Open, "Открыть по названию", "Открывает приложение или сайт по названию."),
        new(StepKind.Close, "Закрыть по названию", "Закрывает окно запущенного приложения по названию."),
        new(StepKind.Tab, "Открыть вкладку", "Открывает ссылку или поиск по введённому тексту во вкладке оверлея."),
        new(StepKind.OpenExe, "Запустить .exe", "Запускает программу по пути к её EXE-файлу."),
        new(StepKind.CloseExe, "Закрыть .exe", "Закрывает запущенную программу по пути к её EXE-файлу."),
        new(StepKind.Volume, "Громкость музыки", "Устанавливает громкость плеера Ники от 0 до 100%."),
        new(StepKind.Music, "Включить музыку", "Включает музыку из выбранной категории или продолжает текущую."),
        new(StepKind.PlayCategory, "Включить категорию", "Включает найденную категорию. Если название пустое, включает «Общую»."),
        new(StepKind.PlayTrack, "Включить трек", "Ищет трек во всех категориях и включает его в найденной категории."),
        new(StepKind.Speak, "Озвучить текст", "Озвучивает текст. Из нескольких строк выбирает одну случайно."),
        new(StepKind.Video, "Искать видео на YouTube", "Открывает результаты поиска YouTube во вкладке оверлея."),
        new(StepKind.SearchWeb, "Искать в Google", "Открывает результаты поиска Google во вкладке оверлея."),
        new(StepKind.SendTelegramMessage, "Отправить сообщение в Telegram", "Отправляет текст от твоего имени в личный чат, группу или Избранное. Можно включить подтверждение."),
        new(StepKind.SendTelegramSelection, "Отправить выделенное или буфер в Telegram", "Отправляет выделенный текст, а если его нет — текст, фото или файлы из буфера обмена. Можно включить подтверждение."),
        new(StepKind.RecognizeMusic, "Шазам", "Распознаёт музыку с выбранного источника через Shazam и останавливает захват, когда найдёт песню."),
        new(StepKind.SearchMusic, "Поиск музыки", "Открывает окно поиска музыки. Можно сразу передать запрос."),
        new(StepKind.SelectTab, "Выбрать вкладку", "Переключается на уже открытую вкладку по её названию."),
        new(StepKind.CloseTab, "Закрыть текущую вкладку", "Закрывает текущую вкладку оверлея."),
        new(StepKind.OpenInBrowser, "Открыть вкладку в браузере Windows", "Открывает текущую вкладку в браузере Windows по умолчанию."),
        new(StepKind.PauseMusic, "Пауза музыки", "Ставит текущую музыку на паузу."),
        new(StepKind.StopMusic, "Остановить музыку", "Останавливает воспроизведение музыки."),
        new(StepKind.NextTrack, "Следующий трек", "Включает следующий трек в текущей категории."),
        new(StepKind.PreviousTrack, "Предыдущий трек", "Включает предыдущий трек в текущей категории."),
        new(StepKind.ToggleMusicOrder, "Переключить порядок музыки", "Переключает текущую категорию между порядком списка и случайным порядком."),
        new(StepKind.MusicLouder, "Музыку громче", "Увеличивает громкость плеера Ники."),
        new(StepKind.MusicQuieter, "Музыку тише", "Уменьшает громкость плеера Ники."),
        new(StepKind.ShowMusic, "Показать плеер", "Открывает музыкальный плеер."),
        new(StepKind.ShowOverlay, "Показать оверлей", "Открывает основную панель Ники."),
        new(StepKind.HideOverlay, "Скрыть оверлей", "Скрывает окна оверлея."),
        new(StepKind.BuiltIn, "Другие встроенные команды", "Выполняет встроенную команду по введённой фразе.")
    ];

    private static readonly string[] MusicAndVideoCommands =
    [
        TelegramCommand, "видео", "найди музыку", "шазам", "шазам с микрофона", "открой плеер", "включи песню", "включи музыку", "продолжи музыку", "пауза музыки", "останови музыку",
        "скрой оверлей", "начни запись", "останови запись", "включи мгновенный повтор", "выключи мгновенный повтор",
        "сохрани повтор", "покажи последний повтор", "отметь момент", "покажи метки записи",
        "следующий трек", "предыдущий трек", "перемешай музыку", "включи категорию", "громкость музыки", "музыку громче", "музыку тише"
    ];

    private static bool HasNoArgument(StepKind kind) => kind is StepKind.PauseMusic or StepKind.StopMusic or StepKind.NextTrack
        or StepKind.PreviousTrack or StepKind.ToggleMusicOrder or StepKind.MusicLouder or StepKind.MusicQuieter or StepKind.ShowMusic or StepKind.CloseTab
        or StepKind.OpenInBrowser or StepKind.ShowOverlay or StepKind.HideOverlay or StepKind.StartRecording
        or StepKind.StopRecording or StepKind.ToggleRecording or StepKind.StartReplay or StepKind.StopReplay or StepKind.ToggleReplay or StepKind.ShowLastReplay or StepKind.ShowRecordingMarkers
        or StepKind.CancelShutdown or StepKind.MinimizeAllWindows or StepKind.MinimizeFocusedWindow or StepKind.CloseFocusedWindow
        or StepKind.PauseVideo or StepKind.ResumeVideo or StepKind.ToggleVideo;

    private static CommandStep[] GetEditableSteps(AppCommand command)
    {
        if (command.Steps is { Length: > 0 } steps)
            return steps.Select(UpgradeGameStep).ToArray();
        if (command.ExePath.Length > 0)
            return [new(StepKind.OpenExe, command.ExePath)];
        if (DesktopCommands.FirstOrDefault(item => item.Phrase == command.BuiltInCommand) is { } desktop)
            return [new(desktop.Kind, desktop.Kind == StepKind.ShutdownComputer ? "{запрос}" : "")];
        if (command.BuiltInCommand is { } modeCommand && ModeCommands.Contains(modeCommand) &&
            TryModeCommand(modeCommand, out var mode))
            return [new(StepKind.SwitchMode, CommandForMode(mode))];
        if (command.BuiltInCommand is { } builtin && CommandText.Parse(builtin) is { Kind: CommandKind.StartGame } game)
            return [new(StepKind.StartGame, game.Argument.Length == 0 ? "{запрос}" : game.Argument)];
        return command.BuiltInCommand?.ToLowerInvariant() switch
        {
            "видео" => [new(StepKind.Video, "{запрос}")],
            TelegramCommand => [new(StepKind.SendTelegramMessage, "{запрос}")],
            "шазам" => [new(StepKind.RecognizeMusic, MusicRecognition.Desktop)],
            "шазам с микрофона" => [new(StepKind.RecognizeMusic, MusicRecognition.Microphone)],
            "найди музыку" => [new(StepKind.SearchMusic, "{запрос}")],
            "начни запись" => [new(StepKind.StartRecording, "")],
            "отметь момент" => [new(StepKind.AddRecordingMarker, "{запрос}")],
            "покажи метки записи" => [new(StepKind.ShowRecordingMarkers, "")],
            "останови запись" => [new(StepKind.StopRecording, "")],
            "включи мгновенный повтор" => [new(StepKind.StartReplay, "")],
            "выключи мгновенный повтор" => [new(StepKind.StopReplay, "")],
            "покажи последний повтор" => [new(StepKind.ShowLastReplay, "")],
            "сохрани повтор" => [new(StepKind.SaveReplay, "{запрос}")],
            "скрой оверлей" => [new(StepKind.HideOverlay, "")],
            "включи трек" or "включи песню" => [new(StepKind.PlayTrack, "{запрос}")],
            "загугли" => [new(StepKind.SearchWeb, "{запрос}")],
            "громкость музыки" => [new(StepKind.Volume, "{запрос}")],
            "включи музыку из папки" or "включи категорию" => [new(StepKind.PlayCategory, "{запрос}")],
            "включи музыку" => [new(StepKind.PlayTrack, "{запрос}")],
            "продолжи музыку" => [new(StepKind.Music, "")],
            "пауза музыки" => [new(StepKind.PauseMusic, "")],
            "останови музыку" => [new(StepKind.StopMusic, "")],
            "следующий трек" => [new(StepKind.NextTrack, "")],
            "перемешай музыку" => [new(StepKind.ToggleMusicOrder, "")],
            "предыдущий трек" => [new(StepKind.PreviousTrack, "")],
            "музыку громче" => [new(StepKind.MusicLouder, "")],
            "музыку тише" => [new(StepKind.MusicQuieter, "")],
            "открой плеер" => [new(StepKind.ShowMusic, "")],
            "открой в браузере" => [new(StepKind.OpenInBrowser, "")],
            "закрой приложение" => [new(StepKind.Close, "{запрос}")],
            "открой вкладку" => [new(StepKind.SelectTab, "{запрос}")],
            "запусти игру" or "ответь на вопрос" => [new(StepKind.BuiltIn, $"{command.BuiltInCommand} {{запрос}}")],
            { } => [new(StepKind.BuiltIn, command.BuiltInCommand!)],
            null => []
        };
    }

    private static CommandStep UpgradeGameStep(CommandStep step)
    {
        if (step.Kind == StepKind.BuiltIn && CommandText.Parse(step.Argument) is { Kind: CommandKind.StartGame } game)
            return new(StepKind.StartGame, game.Argument.Length == 0 ? "{запрос}" : game.Argument);
        return step;
    }

    private void InitializeCommandSteps()
    {
        StepType.ItemsSource = StepOptions;
        StepType.SelectedIndex = 0;
    }

    private void LoadCommandSteps(CommandStep[]? steps)
    {
        CommandSteps.Children.Clear();
        foreach (var step in steps ?? [])
            AddCard(step, false);
    }

    private void AddStep(object sender, RoutedEventArgs e)
    {
        if (StepType.SelectedItem is StepOption option)
            AddCard(new(option.Kind, option.Kind == StepKind.Wait ? "1" : ""), true);
    }

    private void AddCard(CommandStep step, bool expanded, Panel? stepsPanel = null)
    {
        if (step.Kind == StepKind.PickSteamGame)
            step = new(StepKind.StartGame, "");
        var cards = (stepsPanel ?? CommandSteps).Children;
        var card = new Expander { IsExpanded = expanded, Foreground = Foreground,
            Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 0, 0, 6) };
        var box = new Border { Child = card, Padding = new Thickness(8), CornerRadius = new CornerRadius(9),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(57, 60, 69)),
            Margin = new Thickness(0, 0, 0, 6) };
        var fields = new StackPanel { Margin = new Thickness(4, 8, 4, 0) };
        card.Content = fields;
        var kind = new ComboBox { ItemsSource = StepOptions, DisplayMemberPath = nameof(StepOption.Label) };
        ComboSearch.SetEnabled(kind, true);
        kind.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "NikaActionComboRow");
        var argument = new TextBox { Text = step.Argument, TextWrapping = TextWrapping.Wrap, MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
        var choices = new ComboBox { Margin = new Thickness(0, 5, 0, 0) };
        TelegramGroupTarget? telegramGroup = step.TelegramGroup;
        var telegramGroupRow = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        var pickGroup = new Button { Content = "Выбрать группу Telegram", Margin = new Thickness(0, 0, 6, 0) };
        var clearGroup = new Button { Content = "Сбросить группу" };
        var groupStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        telegramGroupRow.Children.Add(pickGroup);
        telegramGroupRow.Children.Add(clearGroup);
        var confirmTelegram = new CheckBox { Content = "Подтверждать перед отправкой", IsChecked = step.ConfirmTelegramSend,
            Foreground = Foreground, Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
        var showPlayer = new CheckBox { Content = "Открыть плеер", IsChecked = step.ShowPlayer,
            Foreground = Foreground, Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
        var speakTrackTitle = new CheckBox { Content = "Озвучить название песни", IsChecked = step.SpeakTrackTitle,
            Foreground = Foreground, Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
        var noticeFields = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 7, 0, 0) };
        var notice = step.Notification ?? new NoticeOptions();
        var noticeColor = new ComboBox { ItemsSource = NoticeColors, DisplayMemberPath = nameof(NoticeColorOption.Label),
            SelectedValuePath = nameof(NoticeColorOption.Color), SelectedValue = notice.Color };
        var noticeSeconds = new Slider { Minimum = 1, Maximum = 120, Value = Math.Clamp(notice.Seconds, 1, 120),
            TickFrequency = 1, IsSnapToTickEnabled = true };
        var useCustomOpacity = new CheckBox { Content = "Своя прозрачность", IsChecked = notice.OpacityPercent is not null,
            Foreground = Foreground, Margin = new Thickness(0, 7, 0, 0) };
        var noticeOpacity = new Slider { Minimum = 35, Maximum = 100, Value = Math.Clamp(notice.OpacityPercent ?? 100, 35, 100),
            TickFrequency = 1, IsSnapToTickEnabled = true };
        noticeFields.Children.Add(new Label { Content = "Цвет плашки", Target = noticeColor, Foreground = Foreground });
        noticeFields.Children.Add(noticeColor);
        noticeFields.Children.Add(NoticeSliderRow("Время на экране", noticeSeconds, "{0:0} с"));
        noticeFields.Children.Add(useCustomOpacity);
        var opacityRow = NoticeSliderRow("Прозрачность уведомления", noticeOpacity, "{0:0}%");
        opacityRow.Visibility = useCustomOpacity.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        noticeFields.Children.Add(opacityRow);
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        fields.Children.Add(kind);
        fields.Children.Add(hint);
        fields.Children.Add(argument);
        fields.Children.Add(choices);
        fields.Children.Add(telegramGroupRow);
        fields.Children.Add(groupStatus);
        fields.Children.Add(confirmTelegram);
        fields.Children.Add(showPlayer);
        fields.Children.Add(speakTrackTitle);
        fields.Children.Add(noticeFields);
        fields.Children.Add(buttons);
        Button ActionButton(string label, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 5, 4), Padding = new Thickness(9, 4, 9, 4) };
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
            return button;
        }
        var browse = ActionButton("Выбрать .exe", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Приложения Windows (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) == true)
                argument.Text = dialog.FileName;
        });
        void Move(int offset)
        {
            int index = cards.IndexOf(box);
            if (index + offset < 0 || index + offset >= cards.Count)
                return;
            cards.RemoveAt(index);
            cards.Insert(index + offset, box);
        }
        ActionButton("↑", () => Move(-1));
        ActionButton("↓", () => Move(1));
        ActionButton("Удалить", () => cards.Remove(box));
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        card.Header = summary;
        void Update()
        {
            if (kind.SelectedItem is not StepOption option)
                return;
            string value = argument.Text.Trim();
            bool isTelegram = option.Kind is StepKind.SendTelegramMessage or StepKind.SendTelegramSelection;
            var group = isTelegram ? telegramGroup : null;
            box.Tag = new CommandStep(option.Kind, value,
                (option.Kind is StepKind.Music or StepKind.PlayCategory or StepKind.PlayTrack) && showPlayer.IsChecked == true,
                option.Kind == StepKind.ShowNotification
                    ? new NoticeOptions(noticeColor.SelectedValue is NoticeColor color ? color : NoticeColor.Neutral,
                        (int)noticeSeconds.Value, useCustomOpacity.IsChecked == true ? (int)noticeOpacity.Value : null)
                    : null,
                SpeakTrackTitle: option.Kind == StepKind.RecognizeMusic && speakTrackTitle.IsChecked == true,
                TelegramGroup: group,
                ConfirmTelegramSend: isTelegram && confirmTelegram.IsChecked == true);
            clearGroup.Visibility = group is null ? Visibility.Collapsed : Visibility.Visible;
            groupStatus.Visibility = group is null ? Visibility.Collapsed : Visibility.Visible;
            groupStatus.Text = group?.Title;
            if (option.Kind == StepKind.SendTelegramMessage)
                hint.Text = group is null ? "@username: {запрос}, Избранное: {запрос} или выбери группу ниже."
                    : "Текст сообщения или {запрос}.";
            if (option.Kind == StepKind.SendTelegramSelection)
            {
                hint.Text = group is null ? "Оставь поле пустым для Избранного, укажи @username или выбери группу."
                    : "Выделенный текст или содержимое буфера будет отправлено в выбранную группу.";
                argument.Visibility = group is null ? Visibility.Visible : Visibility.Collapsed;
            }
            summary.Text = value.Length == 0 ? option.Label : $"{option.Label} · {value.Split('\n')[0].Trim()}";
        }
        pickGroup.Click += async (_, _) =>
        {
            pickGroup.IsEnabled = false;
            try
            {
                var selected = await PickTelegramGroupAsync(text => { groupStatus.Text = text; groupStatus.Visibility = Visibility.Visible; });
                if (selected is null || kind.SelectedItem is not StepOption { Kind: StepKind.SendTelegramMessage or StepKind.SendTelegramSelection })
                    return;
                if (telegramGroup is null && kind.SelectedItem is StepOption { Kind: StepKind.SendTelegramMessage })
                {
                    if (TryTelegramMessage(argument.Text, out _, out var text))
                        argument.Text = text;
                    else if (string.IsNullOrWhiteSpace(argument.Text))
                        argument.Text = "{запрос}";
                }
                telegramGroup = selected;
                Update();
            }
            finally { pickGroup.IsEnabled = true; }
        };
        clearGroup.Click += (_, _) => { telegramGroup = null; Update(); };
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedItem is string name)
                argument.Text = name;
            else if (choices.SelectedItem is AvatarColorOption color)
                argument.Text = color.Hex;
        };
        argument.TextChanged += (_, _) => Update();
        showPlayer.Checked += (_, _) => Update();
        showPlayer.Unchecked += (_, _) => Update();
        speakTrackTitle.Checked += (_, _) => Update();
        speakTrackTitle.Unchecked += (_, _) => Update();
        confirmTelegram.Checked += (_, _) => Update();
        confirmTelegram.Unchecked += (_, _) => Update();
        noticeColor.SelectionChanged += (_, _) => Update();
        noticeSeconds.ValueChanged += (_, _) => Update();
        noticeOpacity.ValueChanged += (_, _) => Update();
        useCustomOpacity.Checked += (_, _) => { opacityRow.Visibility = Visibility.Visible; Update(); };
        useCustomOpacity.Unchecked += (_, _) => { opacityRow.Visibility = Visibility.Collapsed; Update(); };
        kind.SelectionChanged += (_, args) =>
        {
            if (kind.SelectedItem is not StepOption option)
                return;
            if (args.RemovedItems.Count > 0)
            {
                telegramGroup = null;
                argument.Clear();
            }
            var type = option.Kind;
            telegramGroupRow.Visibility = type is StepKind.SendTelegramMessage or StepKind.SendTelegramSelection ? Visibility.Visible : Visibility.Collapsed;
            confirmTelegram.Visibility = telegramGroupRow.Visibility;
            speakTrackTitle.Visibility = type == StepKind.RecognizeMusic ? Visibility.Visible : Visibility.Collapsed;
            noticeFields.Visibility = type == StepKind.ShowNotification ? Visibility.Visible : Visibility.Collapsed;
            showPlayer.Visibility = type is StepKind.Music or StepKind.PlayCategory or StepKind.PlayTrack ? Visibility.Visible : Visibility.Collapsed;
            hint.Visibility = argument.Visibility = HasNoArgument(type) ? Visibility.Collapsed : Visibility.Visible;
            browse.Visibility = type is StepKind.OpenExe or StepKind.CloseExe ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility = type is StepKind.Music or StepKind.PlayCategory or StepKind.Call or StepKind.StartGame or StepKind.SwitchMode or StepKind.SetAvatarColor or StepKind.SetNotifications or StepKind.RecognizeMusic
                ? Visibility.Visible : Visibility.Collapsed;
            ComboSearch.SetEnabled(choices, type == StepKind.Call);
            choices.ItemsSource = null;
            choices.DisplayMemberPath = type == StepKind.SetAvatarColor ? nameof(AvatarColorOption.Label) : "";
            choices.ItemsSource = type switch
            {
                StepKind.Music or StepKind.PlayCategory => MusicPlayer.LibraryFolders.Select(folder => folder.Label).ToArray(),
                StepKind.Call => VisibleAppCommands().Select(command => command.Name).ToArray(),
                StepKind.StartGame => SteamGames.ListInstalled().Select(game => game.Name).ToArray(),
                StepKind.SetAvatarColor => AvatarColors,
                StepKind.RecognizeMusic => new[] { MusicRecognition.Desktop, MusicRecognition.Microphone },
                StepKind.SetNotifications => new[] { "Включить", "Выключить" },
                StepKind.SwitchMode => ModeOptions.Select(option => option.Label).Append("Обычный режим").ToArray(),
                _ => null
            };
            if (type == StepKind.RecognizeMusic)
            {
                argument.Visibility = Visibility.Collapsed;
                choices.SelectedItem = CommandText.PhraseKey(argument.Text) == "микрофон"
                    ? MusicRecognition.Microphone : MusicRecognition.Desktop;
            }
            argument.AcceptsReturn = type is StepKind.Speak or StepKind.ShowNotification;
            argument.MinHeight = argument.AcceptsReturn ? 78 : 30;
            hint.Text = type switch
            {
                StepKind.Speak => "По одной реплике на строку. Ника произнесёт одну случайную.",
                StepKind.ShowNotification => "Текст уведомления. Можно использовать {запрос}.",
                StepKind.ScheduleReminder => ReminderCommand.Example,
                StepKind.ShutdownComputer => "Например, «30 минут» или {запрос}. Пустое поле сразу запускает отсчёт.",
                StepKind.SetNotifications => "Пусто — переключить. Можно явно выбрать «Включить» или «Выключить».",
                StepKind.SetAvatarColor => "Выбери цвет или введи #RRGGBB. Пустое поле убирает обводку.",
                StepKind.SwitchMode => "Выбери режим или используй {запрос}.",
                StepKind.Wait => "Секунды от 0 до 3600, например 1,5",
                StepKind.AddRecordingMarker => "Название метки или {запрос}. Пусто — Ника пронумерует метку.",
                StepKind.SaveReplay => "Пусто — весь буфер. Можно указать «30 секунд», «2 минуты» или {запрос}.",
                StepKind.Call => "Выбери команду или впиши её вместе с параметрами",
                StepKind.Volume => "Громкость музыки от 0 до 100 %",
                StepKind.Music => "Категория музыки. Пустое поле — текущая.",
                StepKind.PlayCategory => "Название категории или {запрос}. Пустое поле — Общая.",
                StepKind.StartGame => "Укажи название или {запрос}. Пустое поле откроет список игр Steam при выполнении.",
                StepKind.Tab => "Адрес сайта или поисковый запрос",
                StepKind.OpenExe or StepKind.CloseExe => "Путь к приложению",
                StepKind.Video or StepKind.SearchWeb => "Поисковый запрос",
                StepKind.SendTelegramSelection => "@username или Избранное",
                StepKind.SendTelegramMessage => "@username: {запрос} или Избранное: {запрос}",
                StepKind.RecognizeMusic => "Выбери источник. Отпечаток звука отправляется в Shazam после запуска действия.",
                StepKind.SearchMusic => "Название, исполнитель или {запрос}. Пустое поле открывает поиск.",
                StepKind.PlayTrack => "Название трека из библиотеки или {запрос}.",
                _ => "Название или текст команды"
            };
            Update();
        };
        kind.SelectedItem = StepOptions.First(option => option.Kind == step.Kind);
        cards.Add(box);
        if (expanded)
            box.BringIntoView();
    }

    private static FrameworkElement NoticeSliderRow(string title, Slider slider, string format)
    {
        var row = new StackPanel();
        row.Children.Add(new Label { Content = title, Target = slider, Foreground = System.Windows.Media.Brushes.Gainsboro });
        var sliderLine = new DockPanel();
        var value = new TextBlock { MinWidth = 55, TextAlignment = TextAlignment.Right, Foreground = System.Windows.Media.Brushes.Gainsboro };
        value.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Slider.Value))
            { Source = slider, StringFormat = format });
        DockPanel.SetDock(value, Dock.Right);
        sliderLine.Children.Add(value);
        sliderLine.Children.Add(slider);
        row.Children.Add(sliderLine);
        return row;
    }

    private CommandStep[] ReadCommandSteps(Panel? stepsPanel = null) => (stepsPanel ?? CommandSteps).Children.OfType<Border>()
        .Select(box => (CommandStep)box.Tag).ToArray();

    private static bool TrySeconds(string input, out double seconds) =>
        double.TryParse(input.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out seconds) && seconds is >= 0 and <= 3600;

    private static bool TryReadAvatarColor(string input, out System.Windows.Media.Color? color)
    {
        color = null;
        string value = input.Trim();
        if (value.Length == 0)
            return true;
        if (value.Length != 7 || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            return false;
        color = System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    private static bool TryReadNotifications(string input, out bool? enabled)
    {
        string value = CommandText.PhraseKey(input);
        enabled = value switch
        {
            "включить" or "включи" => true,
            "выключить" or "выключи" => false,
            _ => null
        };
        return enabled.HasValue || string.IsNullOrWhiteSpace(input);
    }

    private static bool ValidStep(CommandStep step) => step.Kind switch
    {
        StepKind.SendTelegramSelection => true,
        StepKind.RecognizeMusic => MusicRecognition.IsValidSource(step.Argument),
        StepKind.AddRecordingMarker => true,
        StepKind.Wait => TrySeconds(step.Argument, out _),
        StepKind.SetAvatarColor => TryReadAvatarColor(step.Argument, out _),
        StepKind.SetNotifications => TryReadNotifications(step.Argument, out _),
        StepKind.ScheduleReminder => step.Argument == "{запрос}" ||
            (ReminderCommand.TryParse(step.Argument, out var reminder) && reminder is not null),
        StepKind.ShutdownComputer => step.Argument is "" or "{запрос}" || TryReadShutdownDelay(step.Argument, out _),
        StepKind.SwitchMode => step.Argument == "{запрос}" || TryModeCommand(step.Argument, out _),
        StepKind.SaveReplay => step.Argument == "{запрос}" || InstantReplay.ParseDuration(step.Argument) is not null,
        StepKind.OpenExe or StepKind.CloseExe => Path.IsPathFullyQualified(step.Argument) &&
            Path.GetExtension(step.Argument).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(step.Argument),
        StepKind.Volume => step.Argument == "{запрос}" || MusicCommand.ReadVolumeReply(step.Argument) is not null,
        _ => HasNoArgument(step.Kind) || step.Kind is StepKind.Music or StepKind.PlayCategory or StepKind.Video or StepKind.SearchMusic or StepKind.StartGame || step.Argument.Length > 0
    };

    private sealed record CommandPhraseMatch(AppCommand Command, string Query, int Specificity);

    private static CommandPhraseMatch[] MatchCommandPhrases(IEnumerable<AppCommand> commands, string input)
    {
        var matches = new List<CommandPhraseMatch>();
        foreach (var command in commands)
        {
            foreach (string phrase in command.Phrases ?? [])
            {
                if (CommandPhrases.TryMatch(phrase, input, out string query, out int specificity))
                    matches.Add(new(command, query, specificity));
            }
        }
        return matches.OrderByDescending(match => match.Specificity).DistinctBy(match => match.Command).ToArray();
    }

    private (AppCommand Command, string Argument)? FindCommandSequence(string input)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        var commands = (settings.AppCommands ?? []).Where(item => item.Steps is { Length: > 0 }).ToArray();
        string? open = CommandText.GetExplicitOpenTarget(input);
        var exact = MatchSequenceNames(commands, input, null, approximate: false).FirstOrDefault();
        if (exact is not null)
            return (exact, "");
        if (MatchCommandPhrases(commands, input).FirstOrDefault() is { } phraseMatch)
            return (phraseMatch.Command, phraseMatch.Query);
        if (open is not null && MatchSequenceNames(commands, input, open, approximate: false).FirstOrDefault() is { } openMatch)
            return (openMatch, "");
        if (TryTelegramCommand(input, out var message) &&
            commands.FirstOrDefault(item => item.BuiltInCommand == TelegramCommand) is { } configuredTelegram)
            return (configuredTelegram, message);
        if (MatchDesktopCommand(input) is { } desktop)
        {
            var configured = commands.FirstOrDefault(item => item.BuiltInCommand == desktop.Command.Phrase);
            return configured is null ? null : (configured, desktop.Argument);
        }
        if (TryModeCommand(input, out var mode))
        {
            var configured = commands.FirstOrDefault(item => item.BuiltInCommand == CommandForMode(mode));
            return configured is null ? null : (configured, "");
        }
        var parsedMusic = MusicCommand.Parse(input);
        foreach (var item in commands.OrderByDescending(item => item.Name.Length))
        {
            if (item.BuiltInCommand == "включи музыку" && parsedMusic is { Action: MusicAction.Category or MusicAction.Play })
                continue;
            if ((IsMediaPrefix(item.BuiltInCommand) || item.Steps!.Any(step => step.Argument.Contains("{запрос}", StringComparison.Ordinal))) &&
                TryCommandTail(input, item.Name, out string tail))
                return (item, tail);
        }
        if (parsedMusic is { Action: MusicAction.Category } category &&
            commands.FirstOrDefault(item => item.BuiltInCommand == "включи категорию") is { } categoryCommand)
            return (categoryCommand, category.Argument);
        if (MusicRecognition.TryCommand(input, out string source) &&
            commands.FirstOrDefault(item => item.BuiltInCommand ==
                (source == MusicRecognition.Microphone ? "шазам с микрофона" : "шазам")) is { } shazam)
            return (shazam, source);
        if (TryRecordingCommand(input, out var recordAction, out string recordArgument))
        {
            string? canonical = recordAction switch
            {
                StepKind.StartRecording => "начни запись",
                StepKind.AddRecordingMarker => "отметь момент",
                StepKind.ShowRecordingMarkers => "покажи метки записи",
                StepKind.StopRecording => "останови запись",
                StepKind.StartReplay => "включи мгновенный повтор",
                StepKind.StopReplay => "выключи мгновенный повтор",
                StepKind.SaveReplay => "сохрани повтор",
                StepKind.ShowLastReplay => "покажи последний повтор",
                _ => null
            };
            var configured = commands.FirstOrDefault(item => item.BuiltInCommand == canonical);
            return configured is null ? null : (configured, recordArgument);
        }
        var media = ResolveMediaAlias(input, out var mediaCommand);
        if (mediaCommand?.Steps is { Length: > 0 })
        {
            if (TryVideoQuery(media, out string video))
                return (mediaCommand, video);
            if (TryMusicSearchQuery(media, out string musicSearch))
                return (mediaCommand, musicSearch);
            return (mediaCommand, MusicCommand.Parse(media)?.Argument ?? "");
        }
        if (TryMusicSearchQuery(media, out _) || MusicCommand.Parse(media) is { Action: MusicAction.Track } || IsHideOverlayCommand(media))
            return null;
        var parsed = CommandText.Parse(input);
        // Exact built-ins take precedence over generic commands such as «Закрой приложение».
        var builtIn = commands.FirstOrDefault(item => item.BuiltInCommand is { } name &&
            !MusicAndVideoCommands.Contains(name) && MatchDesktopCommand(name) is null && CommandText.Parse(name) == parsed);
        if (builtIn is not null)
            return (builtIn, parsed.Argument);
        var generic = commands.FirstOrDefault(item => item.BuiltInCommand is { } name &&
            !MusicAndVideoCommands.Contains(name) && MatchDesktopCommand(name) is null && CommandText.Parse(name) == new CommandText(parsed.Kind, ""));
        if (generic is not null && parsed.Argument.Length > 0)
            return (generic, parsed.Argument);
        return null;
    }

    private bool IsRecognizedMediaOrSequence(string input) =>
        FindCommandSequence(input) is not null || MusicCommand.Parse(input) is not null || TryVideoQuery(input, out _) ||
        TryMusicSearchQuery(input, out _) || MusicRecognition.TryCommand(input, out _) || TryTelegramCommand(input, out _) || TryRecordingCommand(input, out _, out _) || IsHideOverlayCommand(input) ||
        TryModeCommand(input, out _) || ReminderCommand.TryParse(input, out _) || MatchDesktopCommand(input) is not null;

    private static bool IsHideOverlayCommand(string input)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        return NormalizeAppName(input) is "скройоверлей" or "скрытьоверлей" or "спрячьоверлей" or "убериоверлей";
    }

    private IReadOnlyList<CommandSuggestion> SuggestConfiguredCommands(string input)
    {
        string prefix = NormalizeAppName(input);
        if (prefix.Length == 0)
            return [];
        if (TryRecordingCommand(input, out var replayAction, out _) && replayAction == StepKind.ShowLastReplay)
            return [new("Показать последний повтор", input, true)];
        if (MatchCommandPhrases(settings.AppCommands ?? [], input).FirstOrDefault() is { } phraseMatch)
            return [new(phraseMatch.Command.Name, input, true)];
        if (ReminderCommand.TryParse(input, out var reminder) && reminder is not null)
            return [new("Поставить напоминание", input, true)];
        if (TryVideoQuery(input, out string query) && query.Length > 0)
            return [new($"Искать видео «{query}»", input, true)];
        if (TryMusicSearchQuery(input, out string musicSearch) && musicSearch.Length > 0)
            return [new($"Искать музыку «{musicSearch}»", input, true)];
        if (MusicCommand.Parse(input) is { Action: MusicAction.Track, Argument.Length: > 0 } track)
            return [new($"Включить трек «{track.Argument}»", input, true)];
        if (MusicCommand.Parse(input) is { Action: MusicAction.Category, Argument.Length: > 0 } category)
            return [new($"Включить категорию «{category.Argument}»", input, true)];
        if (FindCommandSequence(input) is not null)
            return [new(input, input, true)];
        return VisibleAppCommands()
            .SelectMany(item => (item.Phrases ?? []).Prepend(item.Name).Select(phrase =>
            {
                int placeholder = phrase.IndexOf(CommandPhrases.Placeholder, StringComparison.Ordinal);
                return placeholder < 0
                    ? new CommandSuggestion(phrase, phrase, phrase != item.Name || !IsMediaPrefix(item.BuiltInCommand))
                    : new CommandSuggestion(phrase, phrase[..placeholder].TrimEnd() + " ", false);
            }))
            .Where(suggestion => NormalizeAppName(suggestion.Command).StartsWith(prefix, StringComparison.Ordinal))
            .DistinctBy(suggestion => suggestion.Label).Take(4).ToArray();
    }

    private static bool IsMediaPrefix(string? command) => command is "видео" or "найди музыку" or "включи трек"
        or "включи песню" or "включи музыку" or "включи категорию" or "громкость музыки" or "включи музыку из папки"
        or "сохрани повтор";

    private static bool TryRecordingCommand(string input, out StepKind kind, out string argument)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        if (CommandText.TryPhrase(input, "отметь момент", out argument) ||
            CommandText.TryPhrase(input, "поставь метку", out argument))
        {
            kind = StepKind.AddRecordingMarker;
            return true;
        }
        if (CommandText.TryPhrase(input, "сохрани мгновенный повтор", out argument) ||
            CommandText.TryPhrase(input, "сохрани повтор", out argument) ||
            CommandText.TryPhrase(input, "сохранить мгновенный повтор", out argument) ||
            CommandText.TryPhrase(input, "сохранить повтор", out argument) ||
            ((CommandText.TryPhrase(input, "сохрани последние", out argument) ||
              CommandText.TryPhrase(input, "сохрани последнюю", out argument)) &&
             InstantReplay.ParseDuration(argument) is > 0))
        {
            kind = StepKind.SaveReplay;
            return true;
        }
        kind = CommandText.PhraseKey(input) switch
        {
            "покажи метки записи" or "открой метки записи" or "метки записи" => StepKind.ShowRecordingMarkers,
            "начни запись" or "начать запись" or "включи запись" or "запусти запись" => StepKind.StartRecording,
            "останови запись" or "остановить запись" or "выключи запись" or "стоп запись" => StepKind.StopRecording,
            "включи мгновенный повтор" or "включи повтор" => StepKind.StartReplay,
            "выключи мгновенный повтор" or "выключи повтор" => StepKind.StopReplay,
            "покажи последний повтор" or "открой последний повтор" or "покажи последний сохраненный повтор" or "последний повтор" => StepKind.ShowLastReplay,
            _ => default
        };
        return kind != default;
    }

    private static bool TryCommandTail(string input, string name, out string tail)
        => CommandText.TryPhrase(input, name, out tail) && tail.Length > 0;

    private string ResolveMediaAlias(string input, out AppCommand? matched)
    {
        matched = null;
        foreach (var item in (settings.AppCommands ?? []).Where(item => MusicAndVideoCommands.Contains(item.BuiltInCommand)))
        {
            string builtIn = item.BuiltInCommand!;
            if (NormalizeAppName(item.Name) == NormalizeAppName(input) || NormalizeAppName(builtIn) == NormalizeAppName(input))
            {
                matched = item;
                return builtIn;
            }
            if (IsMediaPrefix(builtIn) &&
                (TryCommandTail(input, item.Name, out string tail) || TryCommandTail(input, builtIn, out tail)))
            {
                matched = item;
                return $"{builtIn} {tail}";
            }
        }
        return input;
    }

    private static bool TryVideoQuery(string input, out string query)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        query = "";
        return NormalizeAppName(input) == "видео" || TryCommandTail(input, "видео", out query);
    }

    private static bool TryMusicSearchQuery(string input, out string query)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        foreach (string prefix in new[] { "найди музыку", "найди песню", "поищи музыку", "поищи песню", "поиск музыки" })
        {
            if (TryCommandTail(input, prefix, out query))
                return true;
            if (NormalizeAppName(input) == prefix)
            {
                query = "";
                return true;
            }
        }
        query = "";
        return false;
    }

    private async Task<string?> OpenVideoSearchAsync(string query)
    {
        if (query.Length == 0)
            return "Скажи «Видео» и назови, что искать.";
        await OpenMusicSearchSiteAsync(new Uri("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query)));
        return null;
    }

    private readonly AsyncLocal<HashSet<string>?> activeCalls = new();
    private readonly CancellationTokenSource scenarioLifetime = new();

    private async Task<string?> RunCommandStepsAsync(CommandStep[] steps, string query)
    {
        var errors = new List<string>();
        foreach (var (step, index) in steps.Select((step, index) => (step, index)))
        {
            if (scenarioLifetime.IsCancellationRequested)
                return "Выполнение отменено.";
            string? error;
            try
            {
                error = await RunCommandStepAsync(step, query);
            }
            catch (OperationCanceledException) when (scenarioLifetime.IsCancellationRequested)
            {
                return "Выполнение отменено.";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                error = "Не удалось выполнить действие.";
            }
            if (error is not null)
                errors.Add($"{index + 1}. {error}");
        }
        return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
    }

    private async Task<string?> RunCommandStepAsync(CommandStep step, string query)
    {
        string argument = step.Argument.Replace(CommandPhrases.Placeholder, query, StringComparison.Ordinal);
        switch (step.Kind)
        {
            case StepKind.SendTelegramSelection:
                return await SendTelegramSelectionAsync(argument, step.TelegramGroup, step.ConfirmTelegramSend);
            case StepKind.SendTelegramMessage:
                return await SendTelegramAsync(argument, step.TelegramGroup, step.ConfirmTelegramSend);
            case StepKind.ScheduleReminder:
                return ScheduleReminderCommand(argument);
            case StepKind.ShutdownComputer:
                return ScheduleShutdown(argument);
            case StepKind.CancelShutdown:
                return CancelScheduledShutdown();
            case StepKind.MinimizeAllWindows:
                return MinimizeDesktopWindows();
            case StepKind.MinimizeFocusedWindow:
            case StepKind.CloseFocusedWindow:
                return await OperateOnFocusedWindowAsync(step.Kind);
            case StepKind.PauseVideo:
            case StepKind.ResumeVideo:
            case StepKind.ToggleVideo:
                return await ControlVideoAsync(step.Kind);
            case StepKind.SetNotifications:
                if (!TryReadNotifications(argument, out bool? enabled))
                    return "Укажи «Включить» или «Выключить» либо оставь поле пустым.";
                notifications.SetEnabled(enabled ?? !notifications.Enabled);
                return null;
            case StepKind.SetAvatarColor: return SetAvatarOutline(argument);
            case StepKind.AddRecordingMarker: return AddRecordingMarker(argument);
            case StepKind.ShowRecordingMarkers: return await ShowRecordingMarkersAsync();
            case StepKind.StartRecording: return SetRecording(true);
            case StepKind.StopRecording: return SetRecording(false);
            case StepKind.ToggleRecording: return SetRecording(recording is null);
            case StepKind.StartReplay: return SetReplay(true);
            case StepKind.StopReplay: return SetReplay(false);
            case StepKind.ToggleReplay: return SetReplay(replayCapture is null);
            case StepKind.ShowLastReplay: return OpenLastReplay();
            case StepKind.SaveReplay: return await SaveReplayAsync(argument);
            case StepKind.SwitchMode:
                return TryModeCommand(argument, out var mode) ? await SwitchModeAsync(mode, query) :
                    "Укажи режим «Игра», «Работа», «Отдых» или «Обычный».";
            case StepKind.Wait:
                if (!TrySeconds(argument, out double seconds))
                    return "Недопустимое время ожидания.";
                await Task.Delay(TimeSpan.FromSeconds(seconds), scenarioLifetime.Token);
                return null;
            case StepKind.Call:
                var target = FindCommandSequence(argument)?.Command ?? VisibleAppCommands()
                    .FirstOrDefault(item => NormalizeAppName(item.Name) == NormalizeAppName(argument));
                if (target is null)
                    return "Команда не найдена.";
                var calls = activeCalls.Value ??= new();
                if (calls.Count >= 8 || !calls.Add(target.Name))
                    return "Цикл или слишком много вложенных команд.";
                try
                {
                    if (target.Steps is not { Length: > 0 } && target.ExePath.Length > 0)
                        return await LaunchCustomAppAsync(target);
                    if (target.Steps is not { Length: > 0 })
                        return await ExecuteCommandAsync(target.BuiltInCommand ?? target.Name, _ => { }, allowSequences: false);
                    return await ExecuteCommandAsync(argument, _ => { });
                }
                finally { calls.Remove(target.Name); }
            case StepKind.Open:
                return await ExecuteCommandAsync($"открой {argument}", _ => { }, allowSequences: false);
            case StepKind.StartGame:
                return await LaunchGameAsync(argument);
            case StepKind.PickSteamGame:
                return await PickSteamGameAsync();
            case StepKind.Close:
                return await CloseRunningAppAsync(argument);
            case StepKind.Tab:
                if (!TryWebUri(argument, out Uri uri) &&
                    !(argument.Contains('.') && !argument.Any(char.IsWhiteSpace) && TryWebUri("https://" + argument, out uri)))
                    uri = new Uri(Google, "search?q=" + Uri.EscapeDataString(argument));
                await OpenMusicSearchSiteAsync(uri);
                return null;
            case StepKind.OpenExe:
                return await LaunchCustomAppAsync(new(Path.GetFileNameWithoutExtension(argument), argument));
            case StepKind.CloseExe:
                return await CloseRunningAppAsync(Path.GetFileNameWithoutExtension(argument), argument);
            case StepKind.Volume:
                return await SetRequestedMusicVolumeAsync(argument);
            case StepKind.PlayTrack:
                return await PlayRequestedTrackAsync(argument, step.ShowPlayer);
            case StepKind.PlayCategory:
                return await PlayRequestedCategoryAsync(argument, step.ShowPlayer);
            case StepKind.Music:
                if (argument.Length > 0)
                    return await PlayRequestedCategoryAsync(argument, step.ShowPlayer);
                var playbackError = MusicPlayer.Run(MusicAction.Play, "");
                if (playbackError is null && step.ShowPlayer)
                    ShowMusicPlayer();
                return playbackError;
            case StepKind.Speak:
                var lines = SpeechLines(argument);
                if (lines.Length == 0)
                    return "Нет текста для озвучки.";
                bool fixedSpeech = !step.Argument.Contains(CommandPhrases.Placeholder, StringComparison.OrdinalIgnoreCase);
                return await SpeakConfiguredAsync(lines[Random.Shared.Next(lines.Length)], fixedSpeech)
                    ? null : "Голос Ники недоступен.";
            case StepKind.ShowNotification:
                if (string.IsNullOrWhiteSpace(argument))
                    return "Нет текста для уведомления.";
                notifications.Show(argument, step.Notification ?? new NoticeOptions());
                return null;
            case StepKind.Video:
                return await OpenVideoSearchAsync(argument.Length == 0 ? query : argument);
            case StepKind.SearchWeb:
                if (argument.Length == 0)
                    return "Назови поисковый запрос.";
                await OpenMusicSearchSiteAsync(new Uri(Google, "search?q=" + Uri.EscapeDataString(argument)));
                return null;
            case StepKind.SelectTab:
                return SelectNamedTab(argument);
            case StepKind.CloseTab:
                if (BrowserTabs.SelectedItem is not TabItem tab || ReferenceEquals(tab, NewTabSlot))
                    return "Нет открытой вкладки.";
                CloseBrowserTab(tab);
                return null;
            case StepKind.OpenInBrowser:
                return OpenActiveTabInDefaultBrowser();
            case StepKind.ShowOverlay:
                ShowOverlay();
                return null;
            case StepKind.HideOverlay:
                HideAllOverlayWindows();
                return null;
            case StepKind.ShowMusic:
                return await ExecuteCommandAsync("открой плеер", _ => { }, allowSequences: false);
            case StepKind.RecognizeMusic:
                return StartMusicRecognition(argument, step.SpeakTrackTitle);
            case StepKind.SearchMusic:
                MusicPlayer.ShowMusicSearch(argument);
                return null;
            case StepKind.PauseMusic:
                return MusicPlayer.Run(MusicAction.Pause, "");
            case StepKind.StopMusic:
                return MusicPlayer.Run(MusicAction.Stop, "");
            case StepKind.NextTrack:
                return MusicPlayer.Run(MusicAction.Next, "");
            case StepKind.PreviousTrack:
                return MusicPlayer.Run(MusicAction.Previous, "");
            case StepKind.ToggleMusicOrder:
                return MusicPlayer.Run(MusicAction.ToggleOrder, "");
            case StepKind.MusicLouder:
                return MusicPlayer.Run(MusicAction.Louder, "");
            case StepKind.MusicQuieter:
                return MusicPlayer.Run(MusicAction.Quieter, "");
            case StepKind.BuiltIn:
                return await ExecuteCommandAsync(argument, _ => { }, allowSequences: false);
            default:
                return "Неизвестное действие.";
        }
    }
}
