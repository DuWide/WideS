using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using WpfButton = System.Windows.Controls.Button;

namespace DevCockpit;

public partial class MainWindow
{
    /// <summary>Общая компактная кнопка-пилюля фильтра со счётчиком.</summary>
    private WpfButton MakeFilterPill(string label, int? count, bool active, Action onClick)
    {
        var text = count is int c ? $"{label} ({c})" : label;
        var btn = new WpfButton
        {
            Content = text,
            Height = 27,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = RequireStyle(active ? "PrimaryButton" : "GhostButton")
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>
    /// 3.0.3: компактный выпадающий фильтр групп вместо многорядной стены пилюль.
    /// Кнопка «Все группы (N) ▾» в строке поиска; при выбранной группе — её имя и крестик сброса.
    /// </summary>
    private FrameworkElement MakeGroupDropdown(
        string allKey,
        string currentKey,
        IReadOnlyList<(string Key, string Label, int Count)> options,
        Action<string> select)
    {
        var current = options.FirstOrDefault(o => string.Equals(o.Key, currentKey, StringComparison.OrdinalIgnoreCase));
        var isAll = current.Key is null || string.Equals(current.Key, allKey, StringComparison.OrdinalIgnoreCase);
        var caption = current.Key is null ? options.FirstOrDefault().Label ?? "Все группы" : current.Label;
        var count = current.Key is null ? options.FirstOrDefault().Count : current.Count;

        var host = new Border
        {
            Height = 30,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
            MaxWidth = 230,
            ToolTip = "Фильтр по группе"
        };
        host.SetResourceReference(Border.BackgroundProperty, isAll ? "FilterBgBrush" : "AccentSoftBgBrush");
        host.SetResourceReference(Border.BorderBrushProperty, isAll ? "FilterBorderBrush" : "AccentBrush");

        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock
        {
            Text = $"{caption} ({count})",
            FontSize = 12,
            MaxWidth = 160,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, isAll ? "TextBrush" : "AccentBrush");
        row.Children.Add(label);

        if (!isAll)
        {
            var clear = new WpfButton
            {
                Content = "×",
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                FontSize = 13,
                Margin = new Thickness(6, 0, 0, 0),
                Style = RequireStyle("GhostButton"),
                ToolTip = "Сбросить фильтр группы",
                Cursor = System.Windows.Input.Cursors.Hand
            };
            clear.Click += (_, e) =>
            {
                e.Handled = true;
                select(allKey);
            };
            row.Children.Add(clear);
        }

        var chevron = new TextBlock
        {
            Text = "▾",
            FontSize = 11,
            Margin = new Thickness(6, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        row.Children.Add(chevron);
        host.Child = row;

        var list = new StackPanel();
        foreach (var option in options)
        {
            var key = option.Key;
            var active = string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase) ||
                         (current.Key is null && string.Equals(key, allKey, StringComparison.OrdinalIgnoreCase));
            var item = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(2, 1, 2, 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = System.Windows.Media.Brushes.Transparent
            };
            if (active) item.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
            var itemRow = new DockPanel();
            var cnt = new TextBlock { Text = option.Count.ToString(), FontSize = 11.5, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            cnt.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
            DockPanel.SetDock(cnt, Dock.Right);
            var name = new TextBlock { Text = option.Label, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentBrush" : "TextBrush");
            itemRow.Children.Add(cnt);
            itemRow.Children.Add(name);
            item.Child = itemRow;
            item.MouseEnter += (_, _) => { if (!active) item.SetResourceReference(Border.BackgroundProperty, "CardHoverBrush"); };
            item.MouseLeave += (_, _) => { if (!active) item.Background = System.Windows.Media.Brushes.Transparent; };
            item.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                select(key);
            };
            list.Children.Add(item);
        }

        var scroll = new ScrollViewer
        {
            Content = list,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var popupBorder = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            MinWidth = 220,
            MaxWidth = 340,
            Child = scroll,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
        };
        popupBorder.SetResourceReference(Border.BackgroundProperty, "ElevatedBgBrush");
        popupBorder.SetResourceReference(Border.BorderBrushProperty, "BorderMainBrush");

        var popup = new Popup
        {
            PlacementTarget = host,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            VerticalOffset = 4,
            Child = popupBorder
        };
        host.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInsideButton(d, host)) return;
            popup.IsOpen = !popup.IsOpen;
            e.Handled = true;
        };
        var container = new Grid();
        container.Children.Add(host);
        container.Children.Add(popup);
        return container;
    }

    private static bool IsInsideButton(DependencyObject d, DependencyObject stop)
    {
        while (d is not null && !ReferenceEquals(d, stop))
        {
            if (d is WpfButton) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    /// <summary>Ставит элемент в правую часть строки поиска/фильтров.</summary>
    private static void AddToolbarItem(Border toolbar, FrameworkElement item, bool first = true)
    {
        if (toolbar.Child is not Grid grid) return;
        var right = grid.Children.OfType<WrapPanel>().FirstOrDefault();
        if (right is null) return;
        item.Margin = new Thickness(6, 0, 0, 0);
        item.VerticalAlignment = VerticalAlignment.Center;
        if (first) right.Children.Insert(0, item);
        else right.Children.Add(item);
    }
}
