using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;

namespace DevCockpit;

public partial class MainWindow
{
    /// <summary>
    /// Подключения: поиск сразу в фокусе (ввод → Enter подключает первый результат), группы
    /// «Избранные / Серверы компании / Клиенты», сортировка по частоте, недавним или имени.
    /// Двойной клик по строке — подключиться, звёздочка — избранное, «⋮» — остальные действия.
    /// </summary>
    private void ShowConnections()
    {
        EnterView("connections");
        _viewScope = "connections";
        SetTitle("Подключения", "Серверы компании и клиенты: двойной клик или Enter — подключиться");
        var root = new DockPanel();
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var list = new StackPanel { Margin = new Thickness(0) };
        WpfTextBox search = null!;
        List<ConnectionItem> visible = [];
        void Render()
        {
            list.Children.Clear();
            var query = UiHelpers.EffectiveText(search);
            var items = SortConnections(_connections.Connections
                         .Where(c => c.WorkspaceId is null || c.IsFavorite)
                         .Where(c => _connectionTypeFilter == "Все" || c.Type.Equals(_connectionTypeFilter, StringComparison.OrdinalIgnoreCase))
                         .Where(c => MatchesConnection(c, query)))
                         .ToList();
            if (items.Count == 0)
            {
                visible = [];
                list.Children.Add(string.IsNullOrWhiteSpace(query) && _connectionTypeFilter == "Все"
                    ? UiHelpers.EmptyState("Подключений нет", "Добавьте сервер или AnyDesk — потом он будет в поиске (Ctrl+K), в трее и на значке панели задач.", "Новое подключение", () => AddConnection())
                    : UiHelpers.EmptyState("Ничего не найдено", "Измените запрос или фильтр.", null, null));
                return;
            }

            var favorites = items.Where(c => c.IsFavorite).ToList();
            var company = items.Where(c => !c.IsFavorite && IsCompanyServer(c)).ToList();
            var clients = items.Where(c => !c.IsFavorite && !IsCompanyServer(c)).ToList();
            visible = favorites.Concat(company).Concat(clients).ToList();
            AddConnectionGroup(list, "Избранные", favorites, Render);
            AddConnectionGroup(list, "Серверы компании", company, Render);
            AddConnectionGroup(list, "Клиенты", clients, Render);
        }
        search = SearchBox("Сервер или адрес — Enter подключает", Render);
        search.MinWidth = 320;
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Render();
                if (visible.FirstOrDefault() is { } first)
                {
                    e.Handled = true;
                    Connect(first);
                }
            }
        };
        top.Children.Add(search);
        void AddTypeFilter(string value)
        {
            top.Children.Add(FilterButton(value, _connectionTypeFilter == value, () =>
            {
                _connectionTypeFilter = value;
                ShowConnections();
            }));
        }
        AddTypeFilter("Все");
        AddTypeFilter("RDP");
        AddTypeFilter("AnyDesk");
        top.Children.Add(ToolbarGap(16));
        void AddSort(string value, string label, string tip)
        {
            var button = FilterButton(label, _settings.ConnectionsSort == value, () =>
            {
                _settings.ConnectionsSort = value;
                _settingsStore.Save(_settings);
                ShowConnections();
            });
            button.ToolTip = tip;
            top.Children.Add(button);
        }
        AddSort("frequent", "Частые", "Сначала те, к которым подключаетесь чаще");
        AddSort("recent", "Недавние", "Сначала последние подключения");
        AddSort("name", "А–Я", "По имени");
        top.Children.Add(ToolbarGap(16));
        top.Children.Add(ActionButton("Новое подключение", AddConnection));
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        Render();
        root.Children.Add(list);
        ContentHost.Content = root;
        Dispatcher.BeginInvoke(new Action(() => search.Focus()), DispatcherPriority.Input);
    }

    private static bool MatchesConnection(ConnectionItem c, string? query) =>
        string.IsNullOrWhiteSpace(query) ||
        c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Comment.Contains(query, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<ConnectionItem> SortConnections(IEnumerable<ConnectionItem> items) => _settings.ConnectionsSort switch
    {
        "name" => items.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        "recent" => items.OrderByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
                         .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => items.OrderByDescending(c => c.ConnectCount)
                  .ThenByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
                  .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
    };

    private void AddConnectionGroup(System.Windows.Controls.Panel list, string title, List<ConnectionItem> items, Action render)
    {
        if (items.Count == 0) return;
        var header = new DockPanel { Margin = new Thickness(4, list.Children.Count == 0 ? 0 : 14, 4, 6) };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = DesignTokens.FontSmall,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("MutedBrush")
        });
        header.Children.Add(new TextBlock
        {
            Text = items.Count.ToString(),
            FontSize = DesignTokens.FontSmall,
            Margin = new Thickness(8, 0, 0, 0),
            Foreground = (WpfBrush)FindResource("SubtleBrush")
        });
        list.Children.Add(header);
        foreach (var item in items)
        {
            list.Children.Add(ConnectionRaycastRow(item, render));
        }
    }
    private void AddConnection()
    {
        var source = _viewScope == "project-detail" && _selectedProject is not null
            ? new ConnectionItem { WorkspaceId = _selectedProject.Id }
            : null;
        var win = new ConnectionEditorWindow(_projects.Projects, source) { Owner = this };
        EditorWindowHelper.Register(win.Connection.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            _connections.Connections.Add(win.Connection);
            _connectionsStore.Save(_connections);
            AddLog("OK", $"Подключение добавлено: {win.Connection.Name}");
            RefreshAfterConnectionChange(win.Connection);
        };
        EditorWindowHelper.ShowNearOwner(win);
    }
    private void EditConnection(ConnectionItem item)
    {
        if (EditorWindowHelper.TryActivate(item.Id)) return;

        var win = new ConnectionEditorWindow(_projects.Projects, item) { Owner = this };
        EditorWindowHelper.Register(item.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            var index = _connections.Connections.FindIndex(c => c.Id == item.Id);
            if (index >= 0) _connections.Connections[index] = win.Connection;
            _connectionsStore.Save(_connections);
            AddLog("OK", $"Подключение изменено: {win.Connection.Name}");
            RefreshAfterConnectionChange(win.Connection);
        };
        EditorWindowHelper.ShowNearOwner(win);
    }
    private void RefreshAfterConnectionChange(ConnectionItem connection)
    {
        RefreshQuickAccess();
        var project = connection.WorkspaceId is { } id ? _projects.Projects.FirstOrDefault(p => p.Id == id) : null;
        if (project is not null)
        {
            ShowProjectDetail(project);
            return;
        }

        ShowConnections();
    }
    private void Connect(ConnectionItem item)
    {
        try
        {
            AddLog("OK", ConnectionService.Connect(item, _settings));
            RecordConnectionUse(item);
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"Подключение: {ex.Message}");
        }
    }
    private void DeleteSavedRdpCredentials(ConnectionItem item)
    {
        try
        {
            AddLog("OK", ConnectionService.DeleteRdpCredentials(item));
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"RDP credentials: {ex.Message}");
        }
    }
    /// <summary>Компактная строка подключения (40 px): звезда, имя, тип, адрес, когда подключались, горячая клавиша.</summary>
    private Border ConnectionRaycastRow(ConnectionItem item, Action render)
    {
        var row = new Border
        {
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(DesignTokens.RadiusControl),
            Padding = new Thickness(4, 3, 6, 3),
            Margin = new Thickness(0, 0, 0, 2),
            MinHeight = DesignTokens.RowHeight,
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            ToolTip = string.IsNullOrWhiteSpace(item.Comment)
                ? $"{item.Type}: {item.Address}\nДвойной клик — подключиться"
                : $"{item.Type}: {item.Address}\n{item.Comment}\nДвойной клик — подключиться"
        };
        row.SetResourceReference(Border.BackgroundProperty, "GhostButtonBgBrush");
        AttachRowHover(row);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star), MinWidth = 90 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var star = FavoriteStarButton(item, render);
        Grid.SetColumn(star, 0);
        grid.Children.Add(star);

        var name = new TextBlock
        {
            Text = item.Name,
            FontSize = DesignTokens.FontBodyLarge,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 0, 12, 0)
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var type = UiHelpers.TypeBadge(item.Type);
        type.VerticalAlignment = VerticalAlignment.Center;
        type.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(type, 2);
        grid.Children.Add(type);

        var address = new TextBlock
        {
            Text = item.Address,
            FontSize = DesignTokens.FontSmall,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
            Foreground = (WpfBrush)FindResource("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetColumn(address, 3);
        grid.Children.Add(address);

        var meta = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(item.Hotkey))
        {
            meta.Children.Add(KeyHintElement(item.Hotkey));
        }
        meta.Children.Add(new TextBlock
        {
            Text = item.LastConnectedAt is null ? "" : UiHelpers.RelativeDays(item.LastConnectedAt),
            FontSize = DesignTokens.FontCaption,
            Foreground = (WpfBrush)FindResource("SubtleBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 76,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(8, 0, 8, 0)
        });
        Grid.SetColumn(meta, 4);
        grid.Children.Add(meta);

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(CompactActionButton("Подключиться", () => Connect(item)));
        actions.Children.Add(RowOverflowButton(ConnectionMenuItems(item, render)));
        Grid.SetColumn(actions, 5);
        grid.Children.Add(actions);

        row.Child = grid;
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && !IsInsideButton(e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
                Connect(item);
            }
        };
        return row;
    }

    private (string Label, Action Run)[] ConnectionMenuItems(ConnectionItem item, Action render)
    {
        var items = new List<(string, Action)>
        {
            ("Подключиться", () => Connect(item)),
            (item.IsFavorite ? "Убрать из избранного" : "В избранное", () => { ToggleFavorite(item); render(); }),
            (string.IsNullOrWhiteSpace(item.Hotkey) ? "Назначить горячую клавишу…" : $"Горячая клавиша: {item.Hotkey}…", () => { EditConnectionHotkey(item); render(); }),
            ("Изменить", () => EditConnection(item)),
            ("Копировать адрес", () => Copy(item.Address, $"Адрес скопирован: {item.Name}"))
        };
        if (!string.IsNullOrEmpty(item.EncryptedPassword))
        {
            items.Add(("Показать пароль", () => ShowConnectionPassword(item)));
        }
        items.Add(("Удалить…", () => DeleteConnection(item)));
        return items.ToArray();
    }

    private WpfButton FavoriteStarButton(ConnectionItem item, Action render)
    {
        var icon = UiIconFactory.Create(item.IsFavorite ? "star-filled" : "star", 15, item.IsFavorite ? "AccentBrush" : "SubtleBrush");
        var button = new WpfButton
        {
            Style = RequireStyle("IconButton"),
            Content = icon,
            Width = 30,
            Height = 30,
            Margin = new Thickness(0),
            ToolTip = item.IsFavorite ? "Убрать из избранного" : "В избранное — будет наверху, в трее, на значке панели задач и в Dock"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, item.IsFavorite ? $"Убрать {item.Name} из избранного" : $"Добавить {item.Name} в избранное");
        button.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleFavorite(item);
            render();
        };
        return button;
    }

    private Border KeyHintElement(string text)
    {
        var hint = new Border { Style = RequireStyle("KeyHint"), Margin = new Thickness(0) };
        hint.Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = (WpfBrush)FindResource("MutedBrush")
        };
        return hint;
    }

    private void DeleteConnection(ConnectionItem item)
    {
        if (WpfMessageBox.Show(this, $"Удалить подключение «{item.Name}»?\nЛогин и пароль этого подключения тоже будут удалены из WideS.",
                "Удаление подключения", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _connections.Connections.RemoveAll(c => c.Id == item.Id);
        _connectionsStore.Save(_connections);
        AddLog("OK", $"Подключение удалено: {item.Name}");
        RefreshAfterConnectionChange(item);
    }
}
