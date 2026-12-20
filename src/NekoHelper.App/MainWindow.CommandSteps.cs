using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NekoHelper.App;

public partial class MainWindow
{
    private sealed record StepOption(StepKind Kind, string Label);
    private sealed record NoticeColorOption(NoticeColor Color, string Label);

    private static readonly NoticeColorOption[] NoticeColors =
    [
        new(NoticeColor.Neutral, "Серый"), new(NoticeColor.Green, "Зелёный"),
        new(NoticeColor.Blue, "Синий"), new(NoticeColor.Amber, "Янтарный"),
        new(NoticeColor.Red, "Красный"), new(NoticeColor.Purple, "Фиолетовый")
    ];

    private static readonly StepOption[] StepOptions =
    [
        new(StepKind.Wait, "Ожидание"), new(StepKind.Call, "Вызвать команду"),
        new(StepKind.ShowNotification, "Показать уведомление"),
        new(StepKind.StartGame, "Запустить игру"),
        new(StepKind.StartRecording, "Начать запись"), new(StepKind.StopRecording, "Остановить запись"),
        new(StepKind.ToggleRecording, "Переключить запись"),
        new(StepKind.StartReplay, "Включить мгновенный повтор"), new(StepKind.StopReplay, "Выключить мгновенный повтор"),
        new(StepKind.ToggleReplay, "Переключить мгновенный повтор"), new(StepKind.SaveReplay, "Сохранить повтор"),
        new(StepKind.Open, "Открыть по названию"), new(StepKind.Close, "Закрыть по названию"),
        new(StepKind.Tab, "Открыть вкладку"), new(StepKind.OpenExe, "Запустить .exe"),
        new(StepKind.CloseExe, "Закрыть .exe"), new(StepKind.Volume, "Громкость музыки"),
        new(StepKind.Music, "Включить музыку"), new(StepKind.PlayTrack, "Включить трек"), new(StepKind.Speak, "Озвучить текст"),
        new(StepKind.Video, "Искать видео на YouTube"), new(StepKind.SearchWeb, "Искать в Google"), new(StepKind.SearchMusic, "Поиск музыки"),
        new(StepKind.SelectTab, "Выбрать вкладку"), new(StepKind.CloseTab, "Закрыть текущую вкладку"),
        new(StepKind.OpenInBrowser, "Открыть вкладку в браузере Windows"),
        new(StepKind.PauseMusic, "Пауза музыки"), new(StepKind.StopMusic, "Остановить музыку"),
        new(StepKind.NextTrack, "Следующий трек"), new(StepKind.PreviousTrack, "Предыдущий трек"),
        new(StepKind.MusicLouder, "Музыку громче"), new(StepKind.MusicQuieter, "Музыку тише"),
        new(StepKind.ShowMusic, "Показать плеер"), new(StepKind.ShowOverlay, "Показать оверлей"),
        new(StepKind.HideOverlay, "Скрыть оверлей"), new(StepKind.BuiltIn, "Другие встроенные команды")
    ];

    private static readonly string[] MusicAndVideoCommands =
    [
        "видео", "найди музыку", "открой плеер", "включи песню", "включи музыку", "продолжи музыку", "пауза музыки", "останови музыку",
        "скрой оверлей", "начни запись", "останови запись", "включи мгновенный повтор", "выключи мгновенный повтор",
        "сохрани повтор",
        "следующий трек", "предыдущий трек", "включи категорию", "громкость музыки", "музыку громче", "музыку тише"
    ];

    private static bool HasNoArgument(StepKind kind) => kind is StepKind.PauseMusic or StepKind.StopMusic or StepKind.NextTrack
        or StepKind.PreviousTrack or StepKind.MusicLouder or StepKind.MusicQuieter or StepKind.ShowMusic or StepKind.CloseTab
        or StepKind.OpenInBrowser or StepKind.ShowOverlay or StepKind.HideOverlay or StepKind.StartRecording
        or StepKind.StopRecording or StepKind.ToggleRecording or StepKind.StartReplay or StepKind.StopReplay or StepKind.ToggleReplay;

    private static CommandStep[] GetEditableSteps(AppCommand command)
    {
        if (command.Steps is { Length: > 0 } steps)
            return steps.Select(UpgradeGameStep).ToArray();
        if (command.ExePath.Length > 0)
            return [new(StepKind.OpenExe, command.ExePath)];
        if (command.BuiltInCommand is { } builtin && CommandText.Parse(builtin) is { Kind: CommandKind.StartGame } game)
            return [new(StepKind.StartGame, game.Argument.Length == 0 ? "{запрос}" : game.Argument)];
        return command.BuiltInCommand?.ToLowerInvariant() switch
        {
            "видео" => [new(StepKind.Video, "{запрос}")],
            "найди музыку" => [new(StepKind.SearchMusic, "{запрос}")],
            "начни запись" => [new(StepKind.StartRecording, "")],
            "останови запись" => [new(StepKind.StopRecording, "")],
            "включи мгновенный повтор" => [new(StepKind.StartReplay, "")],
            "выключи мгновенный повтор" => [new(StepKind.StopReplay, "")],
            "сохрани повтор" => [new(StepKind.SaveReplay, "{запрос}")],
            "скрой оверлей" => [new(StepKind.HideOverlay, "")],
            "включи трек" or "включи песню" => [new(StepKind.PlayTrack, "{запрос}")],
            "загугли" => [new(StepKind.SearchWeb, "{запрос}")],
            "громкость музыки" => [new(StepKind.Volume, "{запрос}")],
            "включи музыку из папки" or "включи категорию" => [new(StepKind.Music, "{запрос}")],
            "включи музыку" => [new(StepKind.PlayTrack, "{запрос}")],
            "продолжи музыку" => [new(StepKind.Music, "")],
            "пауза музыки" => [new(StepKind.PauseMusic, "")],
            "останови музыку" => [new(StepKind.StopMusic, "")],
            "следующий трек" => [new(StepKind.NextTrack, "")],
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

    private void AddCard(CommandStep step, bool expanded)
    {
        var card = new Expander { IsExpanded = expanded, Foreground = Foreground,
            Background = System.Windows.Media.Brushes.Transparent, Margin = new Thickness(0, 0, 0, 6) };
        var box = new Border { Child = card, Padding = new Thickness(8), CornerRadius = new CornerRadius(9),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(57, 60, 69)),
            Margin = new Thickness(0, 0, 0, 6) };
        var fields = new StackPanel { Margin = new Thickness(4, 8, 4, 0) };
        card.Content = fields;
        var kind = new ComboBox { ItemsSource = StepOptions, DisplayMemberPath = "Label" };
        var argument = new TextBox { Text = step.Argument, TextWrapping = TextWrapping.Wrap, MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) };
        var choices = new ComboBox { Margin = new Thickness(0, 5, 0, 0) };
        var showPlayer = new CheckBox { Content = "Открыть плеер", IsChecked = step.ShowPlayer,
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
        fields.Children.Add(showPlayer);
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
            int index = CommandSteps.Children.IndexOf(box);
            if (index + offset < 0 || index + offset >= CommandSteps.Children.Count)
                return;
            CommandSteps.Children.RemoveAt(index);
            CommandSteps.Children.Insert(index + offset, box);
        }
        ActionButton("↑", () => Move(-1));
        ActionButton("↓", () => Move(1));
        ActionButton("Удалить", () => CommandSteps.Children.Remove(box));
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        card.Header = summary;
        void Update()
        {
            if (kind.SelectedItem is not StepOption option)
                return;
            string value = argument.Text.Trim();
            box.Tag = new CommandStep(option.Kind, value,
                (option.Kind is StepKind.Music or StepKind.PlayTrack) && showPlayer.IsChecked == true,
                option.Kind == StepKind.ShowNotification
                    ? new NoticeOptions(noticeColor.SelectedValue is NoticeColor color ? color : NoticeColor.Neutral,
                        (int)noticeSeconds.Value, useCustomOpacity.IsChecked == true ? (int)noticeOpacity.Value : null)
                    : null);
            summary.Text = value.Length == 0 ? option.Label : $"{option.Label} · {value.Split('\n')[0].Trim()}";
        }
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedItem is string name)
                argument.Text = name;
        };
        argument.TextChanged += (_, _) => Update();
        showPlayer.Checked += (_, _) => Update();
        showPlayer.Unchecked += (_, _) => Update();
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
                argument.Clear();
            var type = option.Kind;
            noticeFields.Visibility = type == StepKind.ShowNotification ? Visibility.Visible : Visibility.Collapsed;
            showPlayer.Visibility = type is StepKind.Music or StepKind.PlayTrack ? Visibility.Visible : Visibility.Collapsed;
            hint.Visibility = argument.Visibility = HasNoArgument(type) ? Visibility.Collapsed : Visibility.Visible;
            browse.Visibility = type is StepKind.OpenExe or StepKind.CloseExe ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility = type is StepKind.Music or StepKind.Call or StepKind.StartGame ? Visibility.Visible : Visibility.Collapsed;
            choices.ItemsSource = type switch
            {
                StepKind.Music => MusicPlayer.LibraryFolders.Select(folder => folder.Label).ToArray(),
                StepKind.Call => VisibleAppCommands().Select(command => command.Name).ToArray(),
                StepKind.StartGame => SteamGames.ListInstalled().Select(game => game.Name).ToArray(),
                _ => null
            };
            argument.AcceptsReturn = type is StepKind.Speak or StepKind.ShowNotification;
            argument.MinHeight = argument.AcceptsReturn ? 78 : 30;
            hint.Text = type switch
            {
                StepKind.Speak => "По одной реплике на строку. Ника произнесёт одну случайную.",
                StepKind.ShowNotification => "Текст уведомления. Можно использовать {запрос}.",
                StepKind.Wait => "Секунды от 0 до 3600, например 1,5",
                StepKind.SaveReplay => "Пусто — весь буфер. Можно указать «30 секунд», «2 минуты» или {запрос}.",
                StepKind.Call => "Выбери команду или впиши её вместе с параметрами",
                StepKind.Volume => "Громкость музыки от 0 до 100 %",
                StepKind.Music => "Категория музыки. Пустое поле — текущая.",
                StepKind.StartGame => "Выбери установленную игру Steam или укажи название. Можно использовать {запрос}.",
                StepKind.Tab => "Адрес сайта или поисковый запрос",
                StepKind.OpenExe or StepKind.CloseExe => "Путь к приложению",
                StepKind.Video or StepKind.SearchWeb => "Поисковый запрос",
                StepKind.SearchMusic => "Название, исполнитель или {запрос}. Пустое поле открывает поиск.",
                StepKind.PlayTrack => "Название трека из библиотеки или {запрос}.",
                _ => "Название или текст команды"
            };
            Update();
        };
        kind.SelectedItem = StepOptions.First(option => option.Kind == step.Kind);
        CommandSteps.Children.Add(box);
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

    private CommandStep[] ReadCommandSteps() => CommandSteps.Children.OfType<Border>()
        .Select(box => (CommandStep)box.Tag).ToArray();

    private static bool TrySeconds(string input, out double seconds) =>
        double.TryParse(input.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out seconds) && seconds is >= 0 and <= 3600;

    private static bool ValidStep(CommandStep step) => step.Kind switch
    {
        StepKind.Wait => TrySeconds(step.Argument, out _),
        StepKind.SaveReplay => step.Argument == "{запрос}" || InstantReplay.ParseDuration(step.Argument) is not null,
        StepKind.OpenExe or StepKind.CloseExe => Path.IsPathFullyQualified(step.Argument) &&
            Path.GetExtension(step.Argument).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(step.Argument),
        StepKind.Volume => step.Argument == "{запрос}" || MusicCommand.ReadPercent(step.Argument.ToLowerInvariant()) is not null,
        _ => HasNoArgument(step.Kind) || step.Kind is StepKind.Music or StepKind.Video or StepKind.SearchMusic || step.Argument.Length > 0
    };

    private (AppCommand Command, string Argument)? FindCommandSequence(string input)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        var commands = (settings.AppCommands ?? []).Where(item => item.Steps is { Length: > 0 }).ToArray();
        string? open = CommandText.GetExplicitOpenTarget(input);
        var exact = commands.FirstOrDefault(item => NormalizeAppName(item.Name) == NormalizeAppName(input) ||
            (open is not null && NormalizeAppName(item.Name) == NormalizeAppName(open)));
        if (exact is not null)
            return (exact, "");
        var parsedMusic = MusicCommand.Parse(input);
        foreach (var item in commands.OrderByDescending(item => item.Name.Length))
        {
            if (item.BuiltInCommand == "включи музыку" && parsedMusic is { Action: MusicAction.Category or MusicAction.Play })
                continue;
            if ((IsMediaPrefix(item.BuiltInCommand) || item.Steps!.Any(step => step.Argument.Contains("{запрос}", StringComparison.Ordinal))) &&
                TryCommandTail(input, item.Name, out string tail))
                return (item, tail);
        }
        if (TryRecordingCommand(input, out var recordAction, out string recordArgument))
        {
            string? canonical = recordAction switch
            {
                StepKind.StartRecording => "начни запись",
                StepKind.StopRecording => "останови запись",
                StepKind.StartReplay => "включи мгновенный повтор",
                StepKind.StopReplay => "выключи мгновенный повтор",
                StepKind.SaveReplay => "сохрани повтор",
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
            !MusicAndVideoCommands.Contains(name) && CommandText.Parse(name) == parsed);
        if (builtIn is not null)
            return (builtIn, parsed.Argument);
        var generic = commands.FirstOrDefault(item => item.BuiltInCommand is { } name &&
            !MusicAndVideoCommands.Contains(name) && CommandText.Parse(name) == new CommandText(parsed.Kind, ""));
        if (generic is not null && parsed.Argument.Length > 0)
            return (generic, parsed.Argument);
        return null;
    }

    private bool IsRecognizedMediaOrSequence(string input) =>
        FindCommandSequence(input) is not null || MusicCommand.Parse(input) is not null || TryVideoQuery(input, out _) ||
        TryMusicSearchQuery(input, out _) || TryRecordingCommand(input, out _, out _) || IsHideOverlayCommand(input);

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
        return VisibleAppCommands().Where(item => NormalizeAppName(item.Name).StartsWith(prefix, StringComparison.Ordinal))
            .Take(4).Select(item => new CommandSuggestion(item.Name, item.Name, !IsMediaPrefix(item.BuiltInCommand))).ToArray();
    }

    private static bool IsMediaPrefix(string? command) => command is "видео" or "найди музыку" or "включи трек"
        or "включи песню" or "включи музыку" or "включи категорию" or "громкость музыки" or "включи музыку из папки"
        or "сохрани повтор";

    private static bool TryRecordingCommand(string input, out StepKind kind, out string argument)
    {
        if (CommandText.TryStripWake(input, out string spoken))
            input = spoken;
        if (CommandText.TryPhrase(input, "сохрани мгновенный повтор", out argument) ||
            CommandText.TryPhrase(input, "сохрани повтор", out argument) ||
            CommandText.TryPhrase(input, "сохранить мгновенный повтор", out argument) ||
            CommandText.TryPhrase(input, "сохранить повтор", out argument))
        {
            kind = StepKind.SaveReplay;
            return true;
        }
        kind = CommandText.PhraseKey(input) switch
        {
            "начни запись" or "начать запись" or "включи запись" or "запусти запись" => StepKind.StartRecording,
            "останови запись" or "остановить запись" or "выключи запись" or "стоп запись" => StepKind.StopRecording,
            "включи мгновенный повтор" or "включи повтор" => StepKind.StartReplay,
            "выключи мгновенный повтор" or "выключи повтор" => StepKind.StopReplay,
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
            string argument = step.Argument.Replace("{запрос}", query, StringComparison.Ordinal);
            string? error;
            try
            {
                error = await RunCommandStepAsync(step.Kind, argument, query, step.ShowPlayer, step.Notification);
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

    private async Task<string?> RunCommandStepAsync(StepKind kind, string argument, string query, bool showPlayer,
        NoticeOptions? notice = null)
    {
        switch (kind)
        {
            case StepKind.StartRecording: return SetRecording(true);
            case StepKind.StopRecording: return SetRecording(false);
            case StepKind.ToggleRecording: return SetRecording(recording is null);
            case StepKind.StartReplay: return SetReplay(true);
            case StepKind.StopReplay: return SetReplay(false);
            case StepKind.ToggleReplay: return SetReplay(replayCapture is null);
            case StepKind.SaveReplay: return await SaveReplayAsync(argument);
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
                return MusicPlayer.Run(MusicAction.Volume, argument.ToLowerInvariant());
            case StepKind.Music:
            case StepKind.PlayTrack:
                var action = kind == StepKind.PlayTrack ? MusicAction.Track
                    : argument.Length == 0 ? MusicAction.Play : MusicAction.Category;
                var playbackError = MusicPlayer.Run(action, argument);
                if (playbackError is null && showPlayer)
                    ShowMusicPlayer();
                return playbackError;
            case StepKind.Speak:
                if (!nikaVoice.Available)
                    return "Голос Ники недоступен.";
                var lines = argument.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length == 0)
                    return "Нет текста для озвучки.";
                await nikaVoice.SpeakAsync(lines[Random.Shared.Next(lines.Length)], NikaVoiceVolume.Value, duration => voice?.IgnorePlayback(duration));
                return null;
            case StepKind.ShowNotification:
                if (string.IsNullOrWhiteSpace(argument))
                    return "Нет текста для уведомления.";
                notifications.Show(argument, notice ?? new NoticeOptions());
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
