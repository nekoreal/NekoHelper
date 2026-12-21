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
    private int? selected;

    internal ClarificationWindow(IReadOnlyList<(string Title, string Detail)> items, bool voiceActive)
    {
        InitializeComponent();
        optionCount = items.Count;
        Question.Text = items.Count == 2 ? "Первый или второй?" : "Какой вариант выбрать?";
        Hint.Text = voiceActive ? "Нажми на вариант или скажи его номер." : "Нажми на вариант или его номер.";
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
            Select(ParseNumber(text));
    }

    internal static int ParseNumber(string text)
    {
        string key = AppCommandNames.Normalize(text);
        foreach (string word in new[] { "выбери", "вариант", "номер" })
            key = key.Replace(word, "", StringComparison.Ordinal);
        return key switch
        {
            "1" or "один" or "первый" or "первую" or "первая" => 0,
            "2" or "два" or "второй" or "вторую" or "вторая" => 1,
            "3" or "три" or "третий" or "третью" or "третья" => 2,
            "4" or "четыре" or "четвертый" or "четвертую" or "четвертая" => 3,
            "5" or "пять" or "пятый" or "пятую" or "пятая" => 4,
            _ => -1
        };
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
        else if (e.Key is >= Key.D1 and <= Key.D5)
            Select(e.Key - Key.D1);
        else if (e.Key is >= Key.NumPad1 and <= Key.NumPad5)
            Select(e.Key - Key.NumPad1);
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