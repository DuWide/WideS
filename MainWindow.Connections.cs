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
    private Guid? _selectedConnectionId;
    private string _connectionGroupFilter = "__all__";

    /// <summary>
    /// Подключения 2.1 — «список + карточка»:
    /// слева поиск и фильтры в одной полосе и сгруппированный список (Избранные / Серверы компании / Клиенты),
    /// справа карточка выбранного подключения со всеми данными и большой кнопкой «Подключиться».
    /// Ввод в поиске сразу фильтрует; ↑↓ — выбор, Enter — подключиться, двойной щелчок — подключиться.
    /// </summary>
    private void ShowConnections()
    {
        EnterView("connections");
        _viewScope = "connections";
        var all = _connections.Connections.ToList();
        SetTitle("Подключения", ConnectionsSubtitle(all));
        SetHeaderActions(PrimaryAction("Новое подключение", "plus", AddConnection, "Добавить сервер RDP или AnyDesk"));
        UseFixedContentLayout();

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 360 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        var inspectorColumn = new ColumnDefinition { Width = new GridLength(340) };
        root.ColumnDefinitions.Add(inspectorColumn);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var list = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
        var listScroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, -8, 0)
        };
        Grid.SetRow(listScroll, 2);
        root.Children.Add(listScroll);

        var inspectorHost = new ContentControl { Focusable = false };
        var inspectorScroll = new ScrollViewer
        {
            Content = inspectorHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(inspectorScroll, 2);
        Grid.SetRowSpan(inspectorScroll, 3);
        root.Children.Add(inspectorScroll);

        // Узкое окно: карточка прячется, список занимает всю ширину (щелчок по строке тогда открывает «Изменить» через меню).
        root.SizeChanged += (_, _) =>
        {
            var narrow = root.ActualWidth < 820;
            inspectorColumn.Width = new GridLength(narrow ? 0 : 340);
            inspectorScroll.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            root.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 16);
        };

        WpfTextBox search = null!;
        List<ConnectionItem> visible = [];

        void Select(ConnectionItem? item, bool rerender = true)
        {
            _selectedConnectionId = item?.Id;
            inspectorHost.Content = item is null ? ConnectionInspectorEmpty() : ConnectionInspector(item, () => Render());
            if (rerender) Render();
        }

        void Render()
        {
            list.Children.Clear();
            var query = UiHelpers.EffectiveText(search);
            var items = SortConnections(all
                         .Where(c => _connectionTypeFilter == "Все" || c.Type.Equals(_connectionTypeFilter, StringComparison.OrdinalIgnoreCase))
                         .Where(MatchesConnectionGroup)
                         .Where(c => MatchesConnection(c, query)))
                         .ToList();
            if (items.Count == 0)
            {
                visible = [];
                list.Children.Add(string.IsNullOrWhiteSpace(query) && _connectionTypeFilter == "Все"
                    ? EmptyState("nav-connections", "Подключений пока нет",
                        $"Добавьте сервер RDP или AnyDesk — он появится в поиске ({AppHotkeys.Text("global.search")}), в Dock, в трее и на значке панели задач.",
                        PrimaryAction("Новое подключение", "plus", AddConnection))
                    : EmptyState("search", "Ничего не найдено", "Измените запрос или выберите другой тип подключения."));
                inspectorHost.Content = ConnectionInspectorEmpty();
                return;
            }

            var favorites = items.Where(c => c.IsFavorite).ToList();
            var company = items.Where(c => !c.IsFavorite && IsCompanyServer(c)).ToList();
            var clients = items.Where(c => !c.IsFavorite && !IsCompanyServer(c)).ToList();
            visible = favorites.Concat(company).Concat(clients).ToList();
            if (_selectedConnectionId is null || visible.All(c => c.Id != _selectedConnectionId))
            {
                _selectedConnectionId = visible[0].Id;
            }

            AddGroup("Избранные", favorites);
            AddGroup("Серверы компании", company);
            AddGroup("Клиенты", clients);
            var selected = visible.First(c => c.Id == _selectedConnectionId);
            inspectorHost.Content = ConnectionInspector(selected, () => Render());
        }

        void AddGroup(string title, List<ConnectionItem> items)
        {
            if (items.Count == 0) return;
            list.Children.Add(SectionHeader(title, items.Count, first: list.Children.Count == 0));
            list.Children.Add(GroupPanel(items.Select(item => (UIElement)ConnectionRow(item, Render, () => Select(item), item.Id == _selectedConnectionId))));
        }

        search = SearchBox("Сервер, адрес или комментарий  ·  ↑↓ выбрать, Enter — подключиться", Render);
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && visible.Count > 0)
            {
                var index = visible.FindIndex(c => c.Id == _selectedConnectionId);
                index = e.Key == Key.Down ? Math.Min(visible.Count - 1, index + 1) : Math.Max(0, index - 1);
                Select(visible[index]);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Render();
                var target = visible.FirstOrDefault(c => c.Id == _selectedConnectionId) ?? visible.FirstOrDefault();
                if (target is not null)
                {
                    e.Handled = true;
                    Connect(target);
                }
            }
        };

        int CountOf(string type) => type == "Все" ? all.Count : all.Count(c => c.Type.Equals(type, StringComparison.OrdinalIgnoreCase));
        SegmentItem TypeItem(string value, string label) => new(label, _connectionTypeFilter == value, () =>
        {
            _connectionTypeFilter = value;
            ShowConnections();
        }, Count: CountOf(value));
        SegmentItem SortItem(string value, string label, string icon, string tip) => new("", _settings.ConnectionsSort == value, () =>
        {
            _settings.ConnectionsSort = value;
            _settingsStore.Save(_settings);
            ShowConnections();
        }, Icon: icon, Tooltip: tip);

        var toolbar = Toolbar(search,
            Segmented([TypeItem("Все", "Все"), TypeItem("RDP", "RDP"), TypeItem("AnyDesk", "AnyDesk")], "Тип подключения"),
            Segmented([
                SortItem("frequent", "Частые", "zap", "Сортировка: сначала частые"),
                SortItem("recent", "Недавние", "clock", "Сортировка: сначала недавние"),
                SortItem("name", "А–Я", "list", "Сортировка: по имени"),
                SortItem("group", "Группа", "folder", "Сортировка: по группе"),
                SortItem("dock", "В Dock", "dock", "Сортировка: сначала показанные в Dock")
            ], "Сортировка"));
        toolbar.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(toolbar);

        var groupPills = BuildConnectionGroupPills(all);
        Grid.SetRow(groupPills, 1);
        root.Children.Add(groupPills);

        Render();
        ContentHost.Content = root;
        Dispatcher.BeginInvoke(new Action(() => search.Focus()), DispatcherPriority.Input);
    }

    private static string ConnectionsSubtitle(IReadOnlyCollection<ConnectionItem> all)
    {
        if (all.Count == 0) return "Серверы компании и клиенты";
        var favorites = all.Count(c => c.IsFavorite);
        var rdp = all.Count(c => c.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase));
        return $"{all.Count} {Plural(all.Count, "подключение", "подключения", "подключений")} · RDP {rdp} · AnyDesk {all.Count - rdp}" +
               (favorites > 0 ? $" · в избранном {favorites}" : "");
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var mod100 = n % 100;
        var mod10 = n % 10;
        if (mod100 is >= 11 and <= 14) return many;
        return mod10 == 1 ? one : mod10 is >= 2 and <= 4 ? few : many;
    }

    /// <summary>Страница с собственной прокруткой внутри (списки + боковая карточка): внешняя прокрутка выключена.</summary>
    private void UseFixedContentLayout()
    {
        ContentScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ContentScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ContentScrollViewer.Padding = DesignTokens.PagePadding;
        ContentScrollViewer.VerticalContentAlignment = System.Windows.VerticalAlignment.Stretch;
        ContentHost.VerticalContentAlignment = System.Windows.VerticalAlignment.Stretch;
    }

    private static string ConnectionIcon(ConnectionItem item) =>
        item.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? "server" : "nav-connections";

    private bool MatchesConnectionGroup(ConnectionItem c) => _connectionGroupFilter switch
    {
        "__all__" => true,
        "__dock__" => c.ShowInDock,
        "__fav__" => c.IsFavorite,
        "__none__" => string.IsNullOrWhiteSpace(c.Group),
        _ => string.Equals(c.Group?.Trim(), _connectionGroupFilter, StringComparison.OrdinalIgnoreCase)
    };

    private WrapPanel BuildConnectionGroupPills(List<ConnectionItem> all)
    {
        var wrap = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        wrap.Children.Add(MakeFilterPill("Все", all.Count, _connectionGroupFilter == "__all__", () => { _connectionGroupFilter = "__all__"; ShowConnections(); }));
        wrap.Children.Add(MakeFilterPill("В Dock", all.Count(c => c.ShowInDock), _connectionGroupFilter == "__dock__", () => { _connectionGroupFilter = "__dock__"; ShowConnections(); }));
        var favCount = all.Count(c => c.IsFavorite);
        if (favCount > 0)
            wrap.Children.Add(MakeFilterPill("Избранные", favCount, _connectionGroupFilter == "__fav__", () => { _connectionGroupFilter = "__fav__"; ShowConnections(); }));
        var groups = all.Where(c => !string.IsNullOrWhiteSpace(c.Group))
            .GroupBy(c => c.Group.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (groups.Count > 0)
        {
            var noneCount = all.Count(c => string.IsNullOrWhiteSpace(c.Group));
            if (noneCount > 0)
                wrap.Children.Add(MakeFilterPill("Без группы", noneCount, _connectionGroupFilter == "__none__", () => { _connectionGroupFilter = "__none__"; ShowConnections(); }));
            foreach (var g in groups)
            {
                var key = g.Key;
                wrap.Children.Add(MakeFilterPill(key, g.Count(), string.Equals(_connectionGroupFilter, key, StringComparison.OrdinalIgnoreCase), () => { _connectionGroupFilter = key; ShowConnections(); }));
            }
        }
        return wrap;
    }

    private static bool MatchesConnection(ConnectionItem c, string? query) =>
        string.IsNullOrWhiteSpace(query) ||
        c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Tags.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        c.Comment.Contains(query, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<ConnectionItem> SortConnections(IEnumerable<ConnectionItem> items) => _settings.ConnectionsSort switch
    {
        "name" => items.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        "group" => items.OrderBy(c => string.IsNullOrWhiteSpace(c.Group) ? "яяя" : c.Group, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        "dock" => items.OrderByDescending(c => c.ShowInDock)
                       .ThenByDescending(c => c.ConnectCount)
                       .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        "recent" => items.OrderByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
                         .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => items.OrderByDescending(c => c.ConnectCount)
                  .ThenByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
                  .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
    };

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
    /// <summary>
    /// Строка подключения: плитка типа (избранные — красная), имя и адрес, справа клавиша и «когда»,
    /// при наведении — «Подключиться», звезда и «⋮». Двойной щелчок — подключиться.
    /// </summary>
    private Border ConnectionRow(ConnectionItem item, Action render, Action? select = null, bool selected = false)
    {
        var tile = IconTile(ConnectionIcon(item), 36,
            item.IsFavorite ? "AccentSoftBgBrush" : "SurfaceRaisedBrush",
            item.IsFavorite ? "AccentBrush" : "IconBrush");

        var meta = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (!string.IsNullOrWhiteSpace(item.Hotkey))
        {
            var key = KeyHintElement(item.Hotkey);
            key.Margin = new Thickness(0, 0, 10, 0);
            meta.Children.Add(key);
        }

        meta.Children.Add(Chip(item.Type));
        var when = MetaText(item.LastConnectedAt is null ? "не подключались" : UiHelpers.RelativeDays(item.LastConnectedAt));
        when.MinWidth = 88;
        when.TextAlignment = TextAlignment.Right;
        when.Margin = new Thickness(10, 0, 0, 0);
        meta.Children.Add(when);

        var connect = IconButton("connect", () => Connect(item), $"Подключиться к {item.Name}", 28);
        var dockToggle = new WpfButton
        {
            Content = item.ShowInDock ? "Dock ✓" : "Dock",
            Height = 24,
            Padding = new Thickness(7, 0, 7, 0),
            FontSize = 10.5,
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = RequireStyle(item.ShowInDock ? "PrimaryButton" : "GhostButton"),
            ToolTip = item.ShowInDock ? "Показывается в Dock (нажмите, чтобы убрать)" : "Не в Dock (нажмите, чтобы показывать в Dock)"
        };
        dockToggle.Click += (_, e) => { e.Handled = true; ToggleShowInDock(item); render(); };
        var groupPrefix = string.IsNullOrWhiteSpace(item.Group) ? "" : $"[{item.Group}]  ";
        var subtitle = groupPrefix + (string.IsNullOrWhiteSpace(item.Comment) ? item.Address : $"{item.Address}  ·  {item.Comment}");
        var row = EntityRow(tile, item.Name, subtitle, meta,
            [dockToggle, connect, FavoriteStarButton(item, render), RowOverflowButton(ConnectionMenuItems(item, render))],
            select ?? (() => EditConnection(item)),
            () => Connect(item),
            selected);
        row.ToolTip = "Щелчок — подробности · двойной щелчок — подключиться";
        return row;
    }

    /// <summary>Совместимость: строка подключения в карточке проекта.</summary>
    private Border ConnectionRaycastRow(ConnectionItem item, Action render) => ConnectionRow(item, render);

    private FrameworkElement ConnectionInspectorEmpty() =>
        new Border
        {
            Style = RequireStyle("Card"),
            Child = EmptyState("nav-connections", "Выберите подключение", "Щелчок по строке — подробности. Двойной щелчок или Enter — подключиться.")
        };

    /// <summary>Карточка выбранного подключения: всё о сервере и действия в одном месте.</summary>
    private FrameworkElement ConnectionInspector(ConnectionItem item, Action render)
    {
        var stack = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = IconTile(ConnectionIcon(item), 48, "AccentSoftBgBrush", "AccentBrush");
        tile.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = System.Windows.Media.Color.FromRgb(0xE1, 0x1D, 0x2E),
            BlurRadius = 24,
            ShadowDepth = 0,
            Opacity = 0.4
        };
        head.Children.Add(tile);
        var titles = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("DisplayFont"),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var chips = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        chips.Children.Add(Chip(item.Type));
        if (IsCompanyServer(item))
        {
            var company = Chip("Компания");
            company.Margin = new Thickness(6, 0, 0, 0);
            chips.Children.Add(company);
        }

        titles.Children.Add(chips);
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        var star = FavoriteStarButton(item, render);
        star.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(star, 2);
        head.Children.Add(star);
        stack.Children.Add(head);

        var connect = PrimaryAction("Подключиться", "connect", () => Connect(item), "Enter в поиске или двойной щелчок по строке");
        connect.Height = 40;
        connect.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        connect.Margin = new Thickness(0, 20, 0, 0);
        stack.Children.Add(connect);

        // Поля: подпись слева, значение и «копировать» справа.
        var fields = new StackPanel { Margin = new Thickness(0, 20, 0, 0) };
        var dockCheck = new System.Windows.Controls.CheckBox
        {
            Content = "Показывать в Dock",
            IsChecked = item.ShowInDock,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 10),
            ToolTip = "Выводить это подключение в радиальном и плавающем Dock"
        };
        dockCheck.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextBrush");
        dockCheck.Click += (_, _) => { ToggleShowInDock(item); render(); };
        fields.Children.Add(dockCheck);
        if (!string.IsNullOrWhiteSpace(item.Group))
        {
            fields.Children.Add(InspectorField("Группа", item.Group));
        }
        fields.Children.Add(InspectorField("Адрес", item.Address, mono: true, copy: () => Copy(item.Address, $"Адрес скопирован: {item.Name}")));
        if (!string.IsNullOrWhiteSpace(item.Login))
        {
            fields.Children.Add(InspectorField("Логин", item.Login, mono: true, copy: () => Copy(item.Login, $"Логин скопирован: {item.Name}")));
        }

        if (!string.IsNullOrEmpty(item.EncryptedPassword))
        {
            fields.Children.Add(PasswordInspectorField(item));
        }

        if (!string.IsNullOrWhiteSpace(item.Comment))
        {
            fields.Children.Add(InspectorField("Комментарий", item.Comment, wrap: true));
        }

        var stats = item.ConnectCount == 0
            ? "Ещё не подключались"
            : $"{item.ConnectCount} {Plural(item.ConnectCount, "раз", "раза", "раз")} · последний — {UiHelpers.RelativeDays(item.LastConnectedAt).ToLowerInvariant()}";
        fields.Children.Add(InspectorField("Подключения", stats));

        var hotkey = string.IsNullOrWhiteSpace(item.Hotkey)
            ? (UIElement)LinkAction("Назначить…", () => { EditConnectionHotkey(item); render(); })
            : KeyHintElement(item.Hotkey);
        fields.Children.Add(InspectorField("Горячая клавиша", null, extra: hotkey));

        var reach = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        reach.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        reach.Text = "Не проверялась";
        var reachRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        reachRow.Children.Add(reach);
        reachRow.Children.Add(LinkAction("Проверить", () => StartReachabilityIndicator(item, reach)));
        fields.Children.Add(InspectorField("Доступность", null, extra: reachRow));
        stack.Children.Add(fields);

        var footer = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var edit = SecondaryAction("Изменить", "edit", () => EditConnection(item));
        edit.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        footer.Children.Add(edit);
        var more = RowOverflowButton(ConnectionMenuItems(item, render));
        more.Width = 32;
        more.Height = 32;
        more.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(more, 1);
        footer.Children.Add(more);
        stack.Children.Add(footer);

        return new Border { Style = RequireStyle("Card"), Padding = new Thickness(20), Child = stack };
    }

    /// <summary>Строка поля карточки: подпись сверху, значение (моноширинное для адресов) и действие справа.</summary>
    private Guid? _revealPasswordFor;

    /// <summary>
    /// 2.1.1: пароль в карточке — точки; «глаз» показывает его прямо в поле (повторно — скрывает),
    /// через 30 секунд пароль снова прячется. Копирование — рядом, без отдельного окна.
    /// </summary>
    private FrameworkElement PasswordInspectorField(ConnectionItem item)
    {
        const string Mask = "••••••••••";
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 2), MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
        var caption = new TextBlock { Text = "Пароль", FontSize = 11.5 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        texts.Children.Add(caption);
        var value = new TextBlock
        {
            Text = Mask,
            FontSize = 13,
            Margin = new Thickness(0, 2, 0, 0),
            FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        texts.Children.Add(value);
        grid.Children.Add(texts);

        var revealed = false;
        var hideTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        var eye = new WpfButton { Style = RequireStyle("IconButtonSmall") };
        void Apply()
        {
            value.Text = revealed ? SecretService.Unprotect(item.EncryptedPassword) : Mask;
            eye.Content = UiIconFactory.CreateInherit(revealed ? "eye-off" : "eye", 14);
            eye.ToolTip = revealed ? "Скрыть пароль" : "Показать пароль (скроется через 30 с)";
            System.Windows.Automation.AutomationProperties.SetName(eye, revealed ? "Скрыть пароль" : "Показать пароль");
            if (revealed) hideTimer.Start(); else hideTimer.Stop();
        }

        hideTimer.Tick += (_, _) => { revealed = false; Apply(); };
        value.Unloaded += (_, _) => hideTimer.Stop();
        eye.Click += (_, _) => { revealed = !revealed; Apply(); };
        revealed = _revealPasswordFor == item.Id;
        _revealPasswordFor = null;
        Apply();

        var right = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(eye);
        right.Children.Add(IconButton("copy", () =>
        {
            ClipboardSecretService.CopySecret(SecretService.Unprotect(item.EncryptedPassword));
            AddLog("OK", $"Пароль скопирован: {item.Name}");
        }, "Копировать пароль", 28));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var wrapBorder = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
        wrapBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        return wrapBorder;
    }

    private FrameworkElement InspectorField(string label, string? value, bool mono = false, bool wrap = false, Action? copy = null, UIElement? extra = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 2), MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 4) };
        var caption = new TextBlock { Text = label, FontSize = 11.5 };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        texts.Children.Add(caption);
        if (!string.IsNullOrEmpty(value))
        {
            var text = new TextBlock
            {
                Text = value,
                FontSize = 13,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
            };
            if (mono) text.FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont");
            texts.Children.Add(text);
        }

        grid.Children.Add(texts);
        var right = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (extra is not null) right.Children.Add(extra);
        if (copy is not null) right.Children.Add(IconButton("copy", copy, $"Копировать: {label.ToLowerInvariant()}", 28));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var wrapBorder = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
        wrapBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        return wrapBorder;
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
            items.Add(("Показать пароль", () =>
            {
                if (_currentViewKey == "connections")
                {
                    _selectedConnectionId = item.Id;
                    _revealPasswordFor = item.Id;
                    ShowConnections();
                }
                else
                {
                    ShowConnectionPassword(item);
                }
            }));
        }
        items.Add(("Удалить…", () => DeleteConnection(item)));
        return items.ToArray();
    }

    private WpfButton FavoriteStarButton(ConnectionItem item, Action render)
    {
        var button = new WpfButton
        {
            Style = RequireStyle("IconButton"),
            Content = UiIconFactory.Create(item.IsFavorite ? "star-filled" : "star", 16, item.IsFavorite ? "AccentBrush" : "SubtleBrush"),
            Width = 28,
            Height = 28,
            ToolTip = item.IsFavorite ? "Убрать из избранного" : "В избранное — наверху списка, в боковой панели, Dock, трее и на значке панели задач"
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
        var label = new TextBlock { Text = text, FontSize = 11, FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont") };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        hint.Child = label;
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
