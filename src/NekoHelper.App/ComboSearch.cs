using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NekoHelper.App;

public static class ComboSearch
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(ComboSearch), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ComboBox combo)
            return;
        if ((bool)e.NewValue)
            combo.DropDownOpened += OpenSearch;
        else
            combo.DropDownOpened -= OpenSearch;
    }

    private static void OpenSearch(object? sender, EventArgs e)
    {
        var combo = (ComboBox)sender!;
        if (combo.Template.FindName("DropDownSearch", combo) is not TextBox input)
            return;

        input.Clear();
        input.TextChanged += Filter;
        input.PreviewKeyDown += Choose;
        combo.DropDownClosed += CloseSearch;
        combo.Dispatcher.InvokeAsync(() =>
        {
            if (combo.IsDropDownOpen)
                input.Focus();
        }, DispatcherPriority.Input);

        void Filter(object sender, TextChangedEventArgs args)
        {
            string query = input.Text.Trim();
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem row)
                    row.Visibility = Matches(combo, combo.Items[i], query) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (combo.Template.FindName("DropDownScroll", combo) is ScrollViewer scroll)
                scroll.ScrollToTop();
        }

        void Choose(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Enter)
            {
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (!Matches(combo, combo.Items[i], input.Text.Trim()))
                        continue;
                    combo.SelectedIndex = i;
                    combo.IsDropDownOpen = false;
                    break;
                }
            }
            else if (args.Key == Key.Escape)
                combo.IsDropDownOpen = false;
            else if (args.Key == Key.Down)
            {
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (combo.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem { Visibility: Visibility.Visible } row)
                    {
                        row.Focus();
                        break;
                    }
                }
            }
            else
                return;
            if (!combo.IsDropDownOpen)
                combo.Focus();
            args.Handled = true;
        }

        void CloseSearch(object? sender, EventArgs args)
        {
            input.Clear();
            input.TextChanged -= Filter;
            input.PreviewKeyDown -= Choose;
            combo.DropDownClosed -= CloseSearch;
        }
    }

    private static bool Matches(ComboBox combo, object item, string query)
    {
        string? label = combo.DisplayMemberPath.Length == 0 ? item.ToString() :
            TypeDescriptor.GetProperties(item)[combo.DisplayMemberPath]?.GetValue(item)?.ToString();
        return query.Length == 0 || label?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
    }
}
