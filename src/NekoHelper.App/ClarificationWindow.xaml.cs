using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NekoHelper.App;

public partial class ClarificationWindow : Window
{
    internal const int MaxOptions = 5;
    private readonly TaskCompletionSource<int?> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(25) };
    private readonly int optionCount;
    private readonly IReadOnlyList<(string Title, string Detail)> items;
    private readonly Func<string, IEnumerable<int>>? searchItems;
    private SearchRow[] visibleRows = [];
    private sealed record SearchRow(int Index, string Label, string Detail);
    private int? selected;

    internal ClarificationWindow(IReadOnlyList<(string Title, string Detail)> items, bool voiceActive,
        Func<string, IEnumerable<int>>? searchItems = null, bool hasSuggestions = true)
    {
        InitializeComponent();
        this.items = items;
        this.searchItems = searchItems;
        optionCount = items.Count;
        if (searchItems is not null)
        {
            ChoiceScroll.Visibility = Visibility.Collapsed;
            Search.Visibility = SearchResults.Visibility = Visibility.Visible;
            UpdateSearchResults();
            if (!hasSuggestions)
                SearchResults.SelectedIndex = -1;
            Loaded += (_, _) => Search.Focus();
            return;
        }
        Question.Text = items.Count == 2 ? "Первый или второй?" : "Какой вариант выбрать?";
        Hint.Text = items.Count > MaxOptions
            ? voiceActive ? "Можно нажать любой вариант или назвать номер от 1 до 5." : "Нажми на нужный вариант."
            : voiceActive ? "Нажми на вариант или скажи его номер." : "Нажми на вариант или его номер.";
        for (int index = 0; index < items.Count; index++)
        {
            int choice = index;
            var item = items[index];
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = $"{index + 1}. {item.Title}", TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                label.Children.Add(new TextBlock
                {
                    Text = item.Detail,
                    Foreground = Brushes.LightGray,
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 0, 5), ToolTip = item.Detail };
            button.Click += (_, _) => Select(choice);
            Options.Children.Add(button);
        }

        Loaded += (_, _) => timer.Start();
        timer.Tick += (_, _) => Close();
    }

    internal Task<int?> Selection => selection.Task;

    internal void AcceptVoice(string text)
    {
        if (CommandText.TryStripWake(text, out string spoken))
            text = spoken;
        if (AppCommandNames.Normalize(text) is "отмена" or "отмени" or "стоп" or "стой" or "закрой")
            Close();
        else
            SelectVisible(ParseNumber(text));
    }

    internal static int ParseNumber(string text)
    {
        string key = AppCommandNames.Normalize(text);
        foreach (string word in new[] { "выбери", "вариант", "номер" })
            key = key.Replace(word, "", StringComparison.Ordinal);
        return key switch
        {
            "первый" or "первую" or "первая" or "первое" => 0,
            "второй" or "вторую" or "вторая" or "второе" => 1,
            "третий" or "третью" or "третья" or "третье" => 2,
            "четвертый" or "четвертую" or "четвертая" or "четвертое" => 3,
            "пятый" or "пятую" or "пятая" or "пятое" => 4,
            _ when SpokenNumber.Read(key) is int number and >= 1 and <= 5 => number - 1,
            _ => -1
        };
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (searchItems is not null)
            UpdateSearchResults();
    }

    private void UpdateSearchResults()
    {
        visibleRows = searchItems!(Search.Text).Select((item, position) =>
            new SearchRow(item, position < MaxOptions ? $"{position + 1}. {items[item].Title}" : items[item].Title,
                items[item].Detail)).ToArray();
        SearchResults.ItemsSource = visibleRows;
        SearchResults.SelectedIndex = visibleRows.Length == 0 ? -1 : 0;
        Hint.Text = visibleRows.Length == 0 ? "По этому названию ничего не нашлось. Очисти поиск, чтобы увидеть все треки."
            : "Enter — включить · Esc — закрыть";
    }

    private void PickSearchResult(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { Content: SearchRow row })
            Select(row.Index);
    }

    private void SelectVisible(int index)
    {
        if (searchItems is null)
            Select(index);
        else if (index >= 0 && index < Math.Min(MaxOptions, visibleRows.Length))
            Select(visibleRows[index].Index);
    }

    private void Select(int index)
    {
        if (index < 0 || index >= optionCount)
            return;
        selected = index;
        Close();
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Close();
        else if (searchItems is not null && e.Key == Key.Enter && SearchResults.SelectedItem is SearchRow row)
            Select(row.Index);
        else if (searchItems is not null && Search.IsKeyboardFocused && (e.Key is Key.Up or Key.Down) && visibleRows.Length > 0)
        {
            SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, visibleRows.Length - 1);
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }
        else if (!Search.IsKeyboardFocused && e.Key is >= Key.D1 and <= Key.D5)
            SelectVisible(e.Key - Key.D1);
        else if (!Search.IsKeyboardFocused && e.Key is >= Key.NumPad1 and <= Key.NumPad5)
            SelectVisible(e.Key - Key.NumPad1);
        else
            return;
        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        selection.TrySetResult(selected);
        base.OnClosed(e);
    }
}
