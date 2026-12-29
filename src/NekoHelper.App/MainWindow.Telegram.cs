using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using TL;
using WTelegram;

namespace NekoHelper.App;

public partial class MainWindow
{
    private const string TelegramCommand = "напиши в телеграм";
    private const string TelegramFormat = "Укажи @имя: сообщение или «Избранное: сообщение».";
    private static readonly string TelegramFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoHelper", "Telegram");
    private static readonly string TelegramProfilePath = Path.Combine(TelegramFolder, "profile.dat");
    private static readonly string TelegramSessionPath = Path.Combine(TelegramFolder, "session.dat");

    private sealed record TelegramProfile(string ApiId, string ApiHash, string Phone, string SessionKey);
    private Client? telegram;
    private string? telegramLoginStep;
    private bool telegramAuthenticated;
    private bool telegramBusy;
    private Task<string?>? telegramResume;
    private bool telegramConfirmWhitespace;
    private string? telegramPasswordHint;

    private void OpenTelegramCredentials(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://my.telegram.org/apps") { UseShellExecute = true });

    private void TelegramPanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue)
        {
            TelegramLoginValue.Clear();
            return;
        }
        try { ShowTelegramProfile(ReadTelegramProfile()); }
        catch (Exception error) when (error is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            TelegramCredentials.Visibility = Visibility.Collapsed;
            TelegramStatus.Text = "Не удалось прочитать сохранённый профиль Telegram. Проверь доступ к нему.";
        }
    }

    private void ShowTelegramProfile(TelegramProfile? profile)
    {
        TelegramCredentials.Visibility = profile is null ? Visibility.Visible : Visibility.Collapsed;
        TelegramSavedAccount.Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible;
        TelegramSavedAccount.Text = profile?.Phone is { Length: >= 7 } phone
            ? $"Сохранён номер •••• {phone[^4..]}. Для смены аккаунта нажми «Сбросить подключение»."
            : "";
        if (profile is null)
            return;
        TelegramApiHash.Clear();
        TelegramPhone.Clear();
        TelegramApiId.Clear();
    }

    private void TelegramPreviewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ((TextBlock)sender).Text = (bool)e.NewValue && telegramLoginStep == "password"
            ? TelegramLoginValue.Password : "";

    private void TelegramAnswerChanged(object sender, RoutedEventArgs e)
    {
        telegramConfirmWhitespace = false;
        if (TelegramPreview?.IsVisible == true)
            TelegramPreview.Text = TelegramLoginValue.Password;
    }

    private void TelegramLoginFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        InputLanguageManager.Current.InputLanguageChanged -= TelegramLanguageChanged;
        if ((bool)e.NewValue && telegramLoginStep == "password")
        {
            InputLanguageManager.Current.InputLanguageChanged += TelegramLanguageChanged;
            UpdateTelegramKeyboard();
        }
        else
            TelegramKeyboard.Visibility = Visibility.Collapsed;
    }

    private void TelegramLanguageChanged(object sender, InputLanguageEventArgs e) => UpdateTelegramKeyboard();

    private void TelegramLoginKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.CapsLock && telegramLoginStep == "password")
            UpdateTelegramKeyboard();
    }

    private void UpdateTelegramKeyboard()
    {
        string layout = InputLanguageManager.Current.CurrentInputLanguage.Name;
        TelegramKeyboard.Text = $"Раскладка {layout}" + (Keyboard.IsKeyToggled(Key.CapsLock) ? " · Caps Lock включён" : "");
        TelegramKeyboard.Visibility = Visibility.Visible;
    }

    private void SubmitTelegramLoginValue(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (!e.IsRepeat)
            ConnectTelegram(sender, e);
    }

    private async void ConnectTelegram(object sender, RoutedEventArgs e)
    {
        if (telegramBusy || telegramResume is { IsCompleted: false })
            return;
        try
        {
            if (telegramAuthenticated)
            {
                TelegramStatus.Text = "Аккаунт подключён.";
                return;
            }
            string answer;
            if (telegramLoginStep is null)
            {
                var profile = ReadTelegramProfile();
                if (profile is null)
                {
                    string phone = Regex.Replace(TelegramPhone.Text, @"[ ()-]", "");
                    string hash = TelegramApiHash.Password.Trim();
                    if (!int.TryParse(TelegramApiId.Text, out int apiId) || apiId <= 0 ||
                        !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{32}\z") || !Regex.IsMatch(phone, @"\A\+[1-9][0-9]{6,14}\z"))
                    {
                        TelegramStatus.Text = "Проверь API ID, API hash и номер в международном формате.";
                        return;
                    }
                    profile = new(apiId.ToString(System.Globalization.CultureInfo.InvariantCulture), hash, phone,
                        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
                    Directory.CreateDirectory(TelegramFolder);
                    WriteTelegramProfile(profile);
                }
                ShowTelegramProfile(profile);
                telegram ??= CreateTelegramClient(profile);
                answer = profile.Phone;
            }
            else
            {
                answer = TelegramLoginValue.Password;
                if (answer.Length == 0)
                {
                    TelegramStatus.Text = "Введи значение в поле входа и нажми «Продолжить».";
                    return;
                }
                if (telegramLoginStep == "password" && !telegramConfirmWhitespace &&
                    (IsInvisibleEdge(answer[0]) || IsInvisibleEdge(answer[^1])))
                {
                    telegramConfirmWhitespace = true;
                    TelegramStatus.Text = "На краю пароля есть пробел или невидимый символ. Удали его или нажми «Продолжить» ещё раз, чтобы отправить как есть.";
                    return;
                }
                TelegramLoginValue.Clear();
            }

            SetTelegramBusy(true);
            TelegramStatus.Text = "Проверяю данные входа в Telegram…";
            await AdvanceTelegramLoginAsync(answer);
        }
        catch (Exception error) when (error is TL.RpcException or WTelegram.WTException or IOException or
                                      CryptographicException or JsonException or System.Net.Sockets.SocketException or
                                      TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            TelegramStatus.Text = error is TL.RpcException rpc ? TelegramError(rpc) :
                "Не удалось подключить Telegram. Проверь соединение и нажми «Подключить».";
        }
        finally
        {
            SetTelegramBusy(false);
            if (TelegramLoginPanel.IsVisible)
                TelegramLoginValue.Focus();
        }
    }

    private static bool IsInvisibleEdge(char c) => char.IsWhiteSpace(c) ||
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;

    private async Task AdvanceTelegramLoginAsync(string answer)
    {
        string? next;
        try { next = await telegram!.Login(answer); }
        catch
        {
            // WTelegram keeps the faulted login task. Only a fresh client can start another attempt.
            ResetTelegramLogin();
            throw;
        }
        ApplyTelegramLoginStep(next);
    }

    private void ResetTelegramLogin()
    {
        telegram?.Dispose();
        telegram = null;
        telegramAuthenticated = false;
        telegramLoginStep = null;
        telegramPasswordHint = null;
        TelegramLoginValue.Clear();
        TelegramLoginPanel.Visibility = TelegramLoginLabel.Visibility = Visibility.Collapsed;
        TelegramLoginLabel.Text = "";
        TelegramConnectButton.Content = "Подключить";
    }

    private async void DisconnectTelegram(object sender, RoutedEventArgs e)
    {
        if (telegramBusy || telegramResume is { IsCompleted: false })
            return;
        SetTelegramBusy(true);
        try
        {
            var profile = ReadTelegramProfile();
            if (profile is not null)
            {
                telegram ??= CreateTelegramClient(profile);
                if (!telegramAuthenticated && telegramLoginStep is null && telegram.UserId != 0)
                    await telegram.LoginUserIfNeeded(reloginOnFailedResume: false);
                if (telegramAuthenticated || telegram.User is not null)
                    await telegram.Auth_LogOut();
            }
            TelegramStatus.Text = "Telegram отключён.";
        }
        catch (Exception)
        {
            TelegramStatus.Text = "Локальное подключение удалено. Активную сессию можно завершить в Telegram → Устройства.";
        }
        finally
        {
            ResetTelegramLogin();
            try
            {
                File.Delete(TelegramSessionPath);
                File.Delete(TelegramProfilePath);
                ShowTelegramProfile(null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                TelegramStatus.Text = "Не удалось удалить файлы подключения Telegram.";
            }
            SetTelegramBusy(false);
        }
    }

    private static TelegramProfile? ReadTelegramProfile() => File.Exists(TelegramProfilePath)
        ? JsonSerializer.Deserialize<TelegramProfile>(
            ProtectedData.Unprotect(File.ReadAllBytes(TelegramProfilePath), null, DataProtectionScope.CurrentUser))
        : null;

    private static void WriteTelegramProfile(TelegramProfile profile)
    {
        string temporaryPath = TelegramProfilePath + ".tmp";
        File.WriteAllBytes(temporaryPath, ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(profile), null, DataProtectionScope.CurrentUser));
        File.Move(temporaryPath, TelegramProfilePath, overwrite: true);
    }

    private Client CreateTelegramClient(TelegramProfile profile)
    {
        Helpers.Log = (_, _) => { };
        var client = new Client(key => key switch
        {
            "api_id" => profile.ApiId,
            "api_hash" => profile.ApiHash,
            "phone_number" => profile.Phone,
            "session_pathname" => TelegramSessionPath,
            "session_key" => profile.SessionKey,
            _ => null!
        });
        client.OnOther += update =>
        {
            if (update is Account_Password password)
                telegramPasswordHint = password.hint;
            return Task.CompletedTask;
        };
        return client;
    }

    private void SetTelegramBusy(bool busy)
    {
        telegramBusy = busy;
        TelegramLoginPanel.IsEnabled = !busy;
        TelegramConnectButton.IsEnabled = !busy;
        TelegramDisconnectButton.IsEnabled = !busy;
    }

    private void ApplyTelegramLoginStep(string? step)
    {
        string? previous = telegramLoginStep;
        telegramLoginStep = step;
        telegramAuthenticated = step is null;
        string? prompt = step switch
        {
            "verification_code" => "Код входа из Telegram",
            "password" => "Облачный пароль Telegram (двухэтапная защита)",
            "email" => "Адрес e-mail для входа",
            "email_verification_code" => "Код из письма Telegram",
            _ => null
        };
        if (step != "password")
            telegramPasswordHint = null;
        TelegramLoginLabel.Text = string.IsNullOrWhiteSpace(telegramPasswordHint) ? prompt :
            $"{prompt}\nПодсказка Telegram · {telegramPasswordHint}";
        TelegramLoginLabel.Visibility = prompt is null ? Visibility.Collapsed : Visibility.Visible;
        TelegramLoginPanel.Visibility = TelegramLoginLabel.Visibility;
        TelegramReveal.Visibility = step == "password" ? Visibility.Visible : Visibility.Collapsed;
        TelegramConnectButton.Content = prompt is null ? "Подключить" : "Продолжить";
        TelegramStatus.Text = step switch
        {
            null => "Аккаунт подключён.",
            "password" when previous == step => "Telegram отклонил пароль (PASSWORD_HASH_INVALID). Проверь номер, раскладку и введённые символы, удерживая «Показать».",
            "password" => "Код принят. Введи облачный пароль. Чтобы проверить ввод, удерживай «Показать».",
            "verification_code" when previous == step => "Telegram не принял код. Проверь последний код входа.",
            _ when prompt is null => "Telegram запросил неподдерживаемый шаг входа. Используй существующий аккаунт.",
            _ => "Заполни поле и нажми «Продолжить»."
        };
    }

    private static bool TryTelegramCommand(string input, out string argument)
    {
        argument = "";
        return NormalizeAppName(input) == NormalizeAppName(TelegramCommand) ||
            TryCommandTail(input, TelegramCommand, out argument);
    }

    private static bool TryTelegramMessage(string input, out string recipient, out string message)
    {
        var match = Regex.Match(input.Trim(),
            @"\A(?<recipient>@[a-z0-9_]{1,32}|избранное)(?:\s*:\s*|\s+)(?<message>[\s\S]+)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        recipient = match.Groups["recipient"].Value;
        message = match.Groups["message"].Value.Trim();
        return match.Success && message.Length is > 0 and <= 4096;
    }

    private Task<string?> EnsureTelegramConnectedAsync(bool reconnect = false)
    {
        if (telegramResume is { IsCompleted: false })
            return telegramResume;
        if (!reconnect && telegramAuthenticated && telegram is { Disconnected: false })
            return Task.FromResult<string?>(null);
        if (telegramLoginStep is not null || !File.Exists(TelegramSessionPath) || !File.Exists(TelegramProfilePath))
            return Task.FromResult<string?>("Сначала подключи аккаунт в настройках Telegram.");
        return telegramResume = ResumeTelegramSessionAsync();
    }

    private async Task<string?> ResumeTelegramSessionAsync()
    {
        TelegramConnectButton.IsEnabled = TelegramDisconnectButton.IsEnabled = false;
        TelegramStatus.Text = "Восстанавливаю подключение к Telegram…";
        try
        {
            if (telegram is { } previous)
            {
                telegram = null;
                telegramAuthenticated = false;
                await previous.DisposeAsync();
            }
            var profile = await Task.Run(ReadTelegramProfile);
            if (scenarioLifetime.IsCancellationRequested)
                return "Выполнение отменено.";
            if (profile is null)
                return TelegramStatus.Text = "Сначала подключи аккаунт в настройках Telegram.";
            telegram ??= CreateTelegramClient(profile);
            // LoginUserIfNeeded starts a new login when the session has no authorized user.
            if (telegram.UserId == 0)
                return TelegramStatus.Text = "Заверши вход в настройках Telegram.";
            await telegram.LoginUserIfNeeded(reloginOnFailedResume: false);
            if (scenarioLifetime.IsCancellationRequested)
                return "Выполнение отменено.";
            ApplyTelegramLoginStep(null);
            return null;
        }
        catch (Exception error)
        {
            if (scenarioLifetime.IsCancellationRequested)
                return "Выполнение отменено.";
            ResetTelegramLogin();
            return TelegramStatus.Text = error is TL.RpcException rpc ? TelegramError(rpc) :
                "Не удалось восстановить сеанс Telegram. Проверь соединение и нажми «Подключить».";
        }
        finally
        {
            TelegramConnectButton.IsEnabled = TelegramDisconnectButton.IsEnabled = !telegramBusy;
        }
    }

    private static bool IsTelegramGroup(ChatBase chat) => chat.IsActive && !chat.IsChannel && chat is Chat or Channel;

    private async Task<ChatBase[]> GetTelegramGroupsAsync()
    {
        var dialogs = await telegram!.Messages_GetAllDialogs();
        return dialogs.chats.Values.Where(IsTelegramGroup).ToArray();
    }

    private sealed record TelegramGroupOption(TelegramGroupTarget Target, string Label);

    private async Task<TelegramGroupTarget?> PickTelegramGroupAsync(Action<string> status)
    {
        if (telegramBusy)
        {
            status("Telegram уже выполняет другое действие.");
            return null;
        }
        SetTelegramBusy(true);
        try
        {
            status("Загружаю группы Telegram…");
            if (await EnsureTelegramConnectedAsync() is { } problem)
            {
                status(problem);
                return null;
            }

            long account = telegram!.UserId;
            var groups = await GetTelegramGroupsAsync();
            if (groups.Length == 0)
            {
                status("В этом аккаунте нет доступных групп.");
                return null;
            }
            var options = groups.GroupBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase)
                .SelectMany(group => group.Select(chat => new TelegramGroupOption(
                    new TelegramGroupTarget(account, chat.ID, chat is Channel, chat.Title),
                    group.Count() == 1 ? chat.Title : $"{chat.Title} · ID {chat.ID}")))
                .OrderBy(group => group.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            status("");
            var select = new Button { Content = "Выбрать", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Отмена", IsCancel = true };
            var search = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
            var list = new ListBox { ItemsSource = options, DisplayMemberPath = nameof(TelegramGroupOption.Label) };
            var footer = new StackPanel { Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            footer.Children.Add(select);
            footer.Children.Add(cancel);
            var panel = new DockPanel { Margin = new Thickness(14) };
            var label = new TextBlock { Text = "Название группы", Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(label, Dock.Top);
            DockPanel.SetDock(search, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(label);
            panel.Children.Add(search);
            panel.Children.Add(footer);
            panel.Children.Add(list);

            var window = new Window
            {
                Title = "Выбрать группу Telegram", Width = 460, Height = 360, Owner = IsVisible ? this : null,
                ShowInTaskbar = false, Topmost = true, Content = panel,
                WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = Background, Foreground = Foreground
            };
            search.TextChanged += (_, _) => list.ItemsSource = options.Where(
                option => option.Label.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
            list.SelectionChanged += (_, _) => select.IsEnabled = list.SelectedItem is TelegramGroupOption;
            select.Click += (_, _) => window.DialogResult = true;
            list.MouseDoubleClick += (_, e) =>
            {
                if ((e.OriginalSource as DependencyObject) is { } source &&
                    ItemsControl.ContainerFromElement(list, source) is ListBoxItem)
                    window.DialogResult = true;
            };
            window.Loaded += (_, _) => search.Focus();
            if (window.ShowDialog() == true && list.SelectedItem is TelegramGroupOption choice)
                return choice.Target;
            status("Выбор группы отменён.");
            return null;
        }
        catch (TL.RpcException error)
        {
            if (error.Code == 401)
                ResetTelegramLogin();
            status(TelegramError(error));
            return null;
        }
        catch (Exception)
        {
            status("Не удалось загрузить группы. Проверь сеть и подключение Telegram.");
            return null;
        }
        finally { SetTelegramBusy(false); }
    }

    private sealed record TelegramSelection(AnswerWindow Card, string Text, string[] Files, BitmapSource? Image);

    private async Task<string?> SendTelegramSelectionAsync(string recipient, TelegramGroupTarget? group, bool confirm)
    {
        if (telegramBusy)
            return "Telegram уже выполняет другое действие.";
        var context = focusedCommandWindow.Value;
        var target = context.IsRequest ? context.Target : CaptureFocusedWindow();
        string? text = null;
        if (target is not null)
        {
            try
            {
                text = await Task.Run(() => ReadTelegramSelection(target)).WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (TimeoutException) { }
        }

        string[] files = [];
        BitmapSource? image = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (files.Length == 0 || files.Any(path => !Path.IsPathFullyQualified(path) || !File.Exists(path)))
                        return "В буфере обмена есть папка или недоступный файл.";
                }
                else
                {
                    image = TelegramImages.ReadPng(Clipboard.GetDataObject())
                        ?? TelegramImages.NormalizeBitmap(Clipboard.GetImage());
                    if (image is null)
                        text = Clipboard.GetText();
                }
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return "Буфер обмена занят. Попробуй ещё раз.";
            }
        }
        if (files.Length == 0 && image is null && string.IsNullOrWhiteSpace(text))
            return "Выдели текст или скопируй текст, фото либо файл.";
        if (telegramBusy || scenarioLifetime.IsCancellationRequested)
            return "Отправка отменена.";
        recipient = recipient.Trim();
        if (recipient.Length == 0)
            recipient = "Избранное";
        string preview = files.Length > 0 ? string.Join(Environment.NewLine, files.Select(Path.GetFileName)) : text ?? "";
        answerWindow?.Close();
        var card = new AnswerWindow(null, initialText: preview)
        {
            Title = "Telegram · Ника", SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Min(430, SystemParameters.WorkArea.Height - 24)
        };
        if (image is not null)
            card.AddPreviewImage(image);
        card.SetStatus("Telegram · Готовлю отправку…");
        answerWindow = card;
        card.Closed += (_, _) =>
        {
            if (answerWindow == card)
                answerWindow = null;
        };
        card.Show();
        var selection = new TelegramSelection(card, text ?? "", files, image);
        string? error = await SendTelegramAsync(recipient, group, confirm, selection);
        if (card.IsVisible)
        {
            if (error is not null)
                card.SetStatus(error);
            card.CloseAfter(TimeSpan.FromSeconds(6));
        }
        return error;
    }

    private static async Task<bool> ConfirmTelegramPreviewAsync(AnswerWindow card, string destination)
    {
        if (!card.IsVisible)
            return false;
        card.SetStatus($"Telegram · Отправить в {destination}?");
        var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Cancel(object? sender, EventArgs e) => choice.TrySetResult(false);
        card.Closed += Cancel;
        var send = card.AddSecondaryAction(_ => choice.TrySetResult(true));
        send.Content = "Отправить";
        var cancel = card.AddSecondaryAction(_ => card.Close());
        cancel.Content = "Отмена";
        bool accepted = await choice.Task;
        card.Closed -= Cancel;
        send.Visibility = cancel.Visibility = Visibility.Collapsed;
        return accepted && card.IsVisible;
    }

    private static string? ReadTelegramSelection(FocusedWindow target)
    {
        try
        {
            if (GetWindowThreadProcessId(target.Handle, out uint pid) == 0 || pid != target.ProcessId)
                return null;
            var root = System.Windows.Automation.AutomationElement.FromHandle(target.Handle);
            var focus = System.Windows.Automation.AutomationElement.FocusedElement;
            if (focus?.Current.ProcessId == target.ProcessId && Read(focus) is { } selected)
                return selected;
            var document = root.FindFirst(System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ControlTypeProperty,
                    System.Windows.Automation.ControlType.Document));
            return Read(root) ?? Read(document);
        }
        catch (Exception error) when (error is System.Windows.Automation.ElementNotAvailableException
            or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        static string? Read(System.Windows.Automation.AutomationElement? element)
        {
            if (element is null || !element.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out object pattern))
                return null;
            return ((System.Windows.Automation.TextPattern)pattern).GetSelection()
                .Select(range => range.GetText(4097)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        }
    }

    private async Task<string?> SendTelegramAsync(string input, TelegramGroupTarget? group = null, bool confirm = false,
        TelegramSelection? selection = null)
    {
        var card = selection?.Card;
        var files = selection?.Files;
        var image = selection?.Image;
        string recipient = "";
        bool attachment = files is { Length: > 0 } || image is not null;
        string message = selection?.Text ?? input.Trim();
        if (card is not null && group is null)
        {
            if (!Regex.IsMatch(input, @"\A(?:@[a-z0-9_]{1,32}|избранное)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return "Укажи @username, Избранное или выбери группу.";
            recipient = input;
        }
        else if (group is null && !TryTelegramMessage(input, out recipient, out message))
            return TelegramFormat + " До 4096 символов.";
        if (!attachment && (message.Length is 0 or > 4096))
            return "Введи текст сообщения до 4096 символов.";
        if (telegramBusy)
            return "Telegram уже выполняет другое действие.";

        SetTelegramBusy(true);
        var delivery = new TelegramDelivery(scenarioLifetime.Token);
        try
        {
            if (selection is { Files.Length: > 0 })
            {
                var photos = selection.Files.Where(TelegramImages.IsPhotoFile).Take(4).ToArray();
                foreach (string path in photos)
                {
                    var preview = await Task.Run(() => TelegramImages.FilePreview(path));
                    if (!selection.Card.IsVisible)
                        break;
                    if (preview is not null)
                        selection.Card.AddPreviewImage(preview, thumbnail: photos.Length > 1);
                }
            }
            if (scenarioLifetime.IsCancellationRequested || (confirm && card is { IsVisible: false }))
                return "Отправка отменена.";
            if (await EnsureTelegramConnectedAsync() is { } problem)
                return problem;

            InputPeer peer = new InputPeerSelf();
            string destination = "Избранное";
            if (group is not null)
            {
                if (group.AccountId != telegram!.UserId)
                    return "Группа выбрана для другого аккаунта Telegram. Выбери её заново в действии.";
                var chats = await GetTelegramGroupsAsync();
                var chat = chats.FirstOrDefault(chat => chat.ID == group.Id && (chat is Channel) == group.IsSupergroup);
                if (chat is null)
                    return "Группа больше недоступна. Проверь участие в ней или выбери другую группу.";
                peer = chat;
                destination = "Группа «" + chat.Title + "»";
                if (chats.Count(other => string.Equals(other.Title, chat.Title, StringComparison.CurrentCultureIgnoreCase)) > 1)
                    destination += $" · ID {chat.ID}";
            }
            else if (recipient.StartsWith('@'))
            {
                var resolved = await telegram!.Contacts_ResolveUsername(recipient[1..]);
                if (resolved.User is not { } user)
                    return "По этому имени не найден личный чат.";
                peer = user;
                destination = $"{user.first_name} {user.last_name}".Trim() + $" ({recipient})";
            }

            if (confirm)
            {
                bool accepted = card is null ? ConfirmTelegramMessage(destination, message)
                    : await ConfirmTelegramPreviewAsync(card, destination);
                if (!accepted)
                    return "Отправка отменена.";
            }

            long account = telegram!.UserId;
            async Task<string?> ReconnectAsync()
            {
                card?.SetStatus("Telegram · Связь прервалась. Повторяю загрузку…");
                if (await EnsureTelegramConnectedAsync(reconnect: true) is { } problem)
                    return problem;
                return telegram!.UserId == account ? null : "Аккаунт Telegram изменился. Отправка отменена.";
            }

            card?.SetStatus($"Telegram · Отправляю в {destination}…");
            if (image is not null)
            {
                delivery.BeginEncoding();
                if (!image.IsFrozen && image.CanFreeze)
                    image.Freeze();
                byte[] png = image.IsFrozen ? await Task.Run(() => TelegramImages.EncodePng(image)) : TelegramImages.EncodePng(image);
                var error = await delivery.SendAttachmentAsync(
                    () => telegram!.UploadFileAsync(new MemoryStream(png, writable: false), "clipboard.png"),
                    ReconnectAsync, upload => telegram!.SendMediaAsync(peer, "", upload, "photo"));
                if (error is not null)
                    return error;
            }
            else if (files is { Length: > 0 })
            {
                foreach (string path in files)
                {
                    var error = await delivery.SendAttachmentAsync(() => telegram!.UploadFileAsync(path),
                        ReconnectAsync, upload => telegram!.SendMediaAsync(peer, "", upload, "application/octet-stream"));
                    if (error is not null)
                        return error;
                }
            }
            else if (await delivery.SendAsync(() => telegram!.SendMessageAsync(peer, message)) is { } textError)
                return textError;
            card?.SetStatus($"Telegram · Отправлено в {destination}");
            return null;
        }
        catch (TL.RpcException error)
        {
            if (error.Code == 401)
                ResetTelegramLogin();
            return delivery.WithCount(TelegramError(error));
        }
        catch (Exception error)
        {
            if (!scenarioLifetime.IsCancellationRequested && TelegramDelivery.IsConnectionFailure(error))
                telegramAuthenticated = false;
            return delivery.DescribeFailure(error);
        }
        finally { SetTelegramBusy(false); }
    }

    private static bool ConfirmTelegramMessage(string recipient, string message)
    {
        var close = new System.Windows.Controls.Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var send = new System.Windows.Controls.Button { Content = "Отправить" };
        var footer = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        footer.Children.Add(close);
        footer.Children.Add(send);
        var panel = new System.Windows.Controls.DockPanel { Margin = new Thickness(16) };
        var title = new System.Windows.Controls.TextBlock
        {
            Text = recipient, FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        System.Windows.Controls.DockPanel.SetDock(title, System.Windows.Controls.Dock.Top);
        System.Windows.Controls.DockPanel.SetDock(footer, System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(title);
        panel.Children.Add(footer);
        panel.Children.Add(new System.Windows.Controls.TextBox
        {
            Text = message, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        });
        var window = new Window
        {
            Title = "Отправить сообщение в Telegram?", Width = 460, Height = 300, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel,
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#272930")!,
            Foreground = System.Windows.Media.Brushes.White
        };
        send.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => close.Focus();
        return window.ShowDialog() == true;
    }

    private static string TelegramError(TL.RpcException error) => error.Message switch
    {
        "API_ID_INVALID" => "Telegram не принял API ID или API hash. Сбрось подключение и проверь данные.",
        "PHONE_NUMBER_INVALID" => "Telegram не принял номер. Сбрось подключение и проверь номер.",
        "PHONE_CODE_INVALID" or "CODE_INVALID" => "Telegram не принял код. Начни новый вход кнопкой «Подключить».",
        "PHONE_CODE_EXPIRED" or "EMAIL_VERIFY_EXPIRED" => "Код входа истёк. Нажми «Подключить», чтобы запросить новый.",
        "PASSWORD_HASH_INVALID" => "Telegram отклонил пароль (PASSWORD_HASH_INVALID). Попытки в этом сеансе закончились. Для нового входа нажми «Подключить».",
        "SRP_ID_INVALID" or "SRP_PASSWORD_CHANGED" => "Проверка пароля устарела. Начни вход заново кнопкой «Подключить».",
        "USERNAME_INVALID" or "USERNAME_NOT_OCCUPIED" => "Telegram не нашёл этот @username.",
        "PHOTO_INVALID_DIMENSIONS" or "PHOTO_EXT_INVALID" or "IMAGE_PROCESS_FAILED" =>
            "Telegram не смог обработать фото. Попробуй скопировать его как файл.",
        "CHAT_SEND_PHOTOS_FORBIDDEN" or "CHAT_SEND_MEDIA_FORBIDDEN" or "CHAT_SEND_DOCS_FORBIDDEN" =>
            "В этом чате Telegram запрещены такие вложения.",
        "CHAT_WRITE_FORBIDDEN" or "CHAT_SEND_PLAIN_FORBIDDEN" or "USER_BANNED_IN_CHANNEL" => "Telegram не разрешает отправлять сообщения в эту группу.",
        _ when error.Code == 401 => "Сессия Telegram недействительна. Подключи аккаунт заново.",
        _ when error.Code == 420 => "Telegram ограничил частоту запросов. Попробуй позже.",
        _ => "Telegram отклонил запрос. Проверь аккаунт и разрешения чата."
    };
}
