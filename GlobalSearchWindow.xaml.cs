using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DevCockpit;

public partial class GlobalSearchWindow : Window
{
    public sealed record SearchHit(string Kind, string Title, string Subtitle, Action Open, bool IsConnection = false);

    private readonly Func<string, IReadOnlyList<SearchHit>> _search;
    private IReadOnlyList<SearchHit> _hits = [];

    public GlobalSearchWindow(Func<string, IReadOnlyList<SearchHit>> search)
    {
        InitializeComponent();
        _search = search;
        Loaded += (_, _) =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            // Сразу показываем избранные и частые серверы — Enter подключает первый.
            _hits = _search("");
            RenderResults();
        };
        // Закрытие при потере фокуса — отложенно и только один раз: иначе Close() во время закрытия
        // (Esc/Enter → окно закрывается → теряет активность → Deactivated → Close()) бросал
        // InvalidOperationException «Во время закрытия окна нельзя … вызвать Close».
        Deactivated += (_, _) => Dispatcher.BeginInvoke(new Action(SafeClose), System.Windows.Threading.DispatcherPriority.Background);
    }

    private bool _closing;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            _closing = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        base.OnClosed(e);
    }

    private void SafeClose()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        Close();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => SafeClose();

    private void RenderResults()
    {
        ResultsList.Items.Clear();
        var empty = string.IsNullOrWhiteSpace(SearchBox.Text);
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SectionLabel.Text = empty
            ? (_hits.Count > 0 ? "Избранные и частые серверы — Enter подключает" : "Начните вводить имя сервера, проекта, заметки или задачи")
            : (_hits.Count > 0 ? $"Найдено: {_hits.Count}" : "Ничего не найдено");
        foreach (var hit in _hits)
        {
            var grid = new Grid { Margin = new Thickness(6, 4, 6, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = hit.Title,
                Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(hit.Subtitle))
            {
                text.Children.Add(new TextBlock
                {
                    Text = hit.Subtitle,
                    Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            grid.Children.Add(text);
            var kind = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = hit.Kind,
                    FontSize = 11,
                    Foreground = (System.Windows.Media.Brush)FindResource(hit.IsConnection ? "TextBrush" : "MutedBrush")
                }
            };
            kind.SetResourceReference(Border.BackgroundProperty, hit.IsConnection ? "AccentSoftBgBrush" : "GhostButtonBgBrush");
            Grid.SetColumn(kind, 1);
            grid.Children.Add(kind);

            var item = new ListBoxItem { Content = grid, Tag = hit, Padding = new Thickness(6, 4, 6, 4) };
            ResultsList.Items.Add(item);
        }

        if (ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = 0;
        }
    }

    private void OpenSelected()
    {
        if (ResultsList.SelectedItem is not ListBoxItem { Tag: SearchHit hit })
        {
            return;
        }

        SafeClose();
        hit.Open();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _hits = _search(SearchBox.Text.Trim());
        RenderResults();
    }

    private void SearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up)
        {
            // Стрелки двигают выделение, фокус остаётся в поле — можно продолжать печатать.
            if (ResultsList.Items.Count > 0)
            {
                var index = ResultsList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                ResultsList.SelectedIndex = Math.Clamp(index, 0, ResultsList.Items.Count - 1);
                ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OpenSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
        }
    }

    private void ResultsList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelected();
    }
}
