using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NekoHelper.App;

internal partial class SteamGamePicker : Window
{
    private IReadOnlyList<SteamGames.InstalledGame>? games;
    private readonly string? heard;
    private readonly IReadOnlyList<SteamGames.InstalledGame> suggestions;

    internal SteamGames.InstalledGame? SelectedGame { get; private set; }

    internal SteamGamePicker(IReadOnlyList<SteamGames.InstalledGame>? installed = null, string? heard = null,
        IReadOnlyList<SteamGames.InstalledGame>? suggestions = null)
    {
        this.heard = heard;
        this.suggestions = suggestions ?? [];
        games = installed;
        InitializeComponent();
    }

    private async void LoadGames(object sender, RoutedEventArgs e)
    {
        GameSearch.Focus();
        try
        {
            var installed = games ?? await Task.Run(SteamGames.ListInstalled);
            if (IsLoaded)
            {
                games = installed;
                FilterGames();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (IsLoaded)
                GameStatus.Text = "Не удалось прочитать библиотеки Steam.";
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => FilterGames();

    private void FilterGames()
    {
        if (games is null)
            return;
        bool initial = string.IsNullOrWhiteSpace(GameSearch.Text);
        var matches = initial
            ? suggestions.Concat(games).DistinctBy(game => game.Id).ToArray()
            : SteamGames.SearchInstalled(games, GameSearch.Text);
        GamesList.ItemsSource = matches;
        GamesList.SelectedIndex = matches.Length > 0 && (!initial || suggestions.Count > 0 || heard is null) ? 0 : -1;
        GameStatus.Text = games.Count == 0 ? "Установленные игры Steam не найдены." :
            matches.Length == 0 ? "По этому названию ничего не нашлось. Очисти поиск, чтобы увидеть все игры." :
            initial && heard is not null ? (suggestions.Count > 0
                ? $"Услышала «{heard}». Похожие игры вверху. Ника запомнит выбор."
                : $"Не нашла «{heard}». Выбери игру, и Ника запомнит это название.")
            : "Enter — запустить · Esc — закрыть";
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close();
        else if (e.Key == Key.Enter && GamesList.SelectedItem is SteamGames.InstalledGame game)
            SelectGame(game);
        else if ((e.Key is Key.Up or Key.Down) && GameSearch.IsKeyboardFocused && GamesList.Items.Count > 0)
        {
            GamesList.SelectedIndex = Math.Clamp(GamesList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, GamesList.Items.Count - 1);
            GamesList.ScrollIntoView(GamesList.SelectedItem);
        }
        else
            return;
        e.Handled = true;
    }

    private void ChooseGame(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(GamesList, source) is ListBoxItem { Content: SteamGames.InstalledGame game })
            SelectGame(game);
    }

    private void SelectGame(SteamGames.InstalledGame game)
    {
        SelectedGame = game;
        Close();
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
