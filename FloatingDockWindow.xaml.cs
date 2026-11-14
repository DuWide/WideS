using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace DevCockpit;

public partial class FloatingDockWindow : Window
{
    private readonly MediaService _mediaService;
    private readonly Action _onNewTask;
    private readonly Action _onNewNote;
    private readonly Action _onOpenMain;
    private readonly DispatcherTimer _mediaTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private IReadOnlyList<ConnectionItem> _connections = [];
    private Action<ConnectionItem>? _onConnect;
    private Action<ConnectionItem>? _onShowPassword;
    private string _dockPosition = "Center";
    private bool _autoHide;
    private bool _showMedia = true;

    public FloatingDockWindow(
        MediaService mediaService,
        Action onNewTask,
        Action onNewNote,
        Action onOpenMain)
    {
        InitializeComponent();
        _mediaService = mediaService;
        _onNewTask = onNewTask;
        _onNewNote = onNewNote;
        _onOpenMain = onOpenMain;

        TaskButton.Content = UiIconFactory.CreateInherit("task", 18);
        NoteButton.Content = UiIconFactory.CreateInherit("note", 18);
        OpenButton.Content = UiIconFactory.CreateInherit("open", 18);
        HideButton.Content = UiIconFactory.CreateInherit("close", 16);
        ServerSearchIcon.Content = UiIconFactory.Create("search", 16, "MutedBrush");
        DockArtPlaceholder.Content = UiIconFactory.Create("music", 14, "MutedBrush");
        DockNpPrev.Content = UiIconFactory.CreateInherit("prev", 14);
        DockNpPlay.Content = UiIconFactory.CreateInherit("play", 16);
        DockNpNext.Content = UiIconFactory.CreateInherit("next", 14);

        Deactivated += (_, _) =>
        {
            CloseResults();
            if (_autoHide && !_closing) HideDock();
        };
        Closing += (_, e) => { if (!e.Cancel) _closing = true; };
        Loaded += (_, _) => PositionDock();
        RefreshHotkeyHints();
        // Окно растёт вверх при раскрытии результатов: низ панели остаётся на месте.
        SizeChanged += (_, _) => { if (IsVisible) PositionDock(); };

        _mediaTimer.Tick += async (_, _) => await UpdateNowPlaying();
        _rootShadow = Root.Effect;
        ApplyPerformanceProfile();
    }

    private readonly System.Windows.Media.Effects.Effect? _rootShadow;

    /// <summary>В экономичном режиме убираем тень дока: окно прозрачное (layered) и тень пересчитывается программно.</summary>
    public void ApplyPerformanceProfile()
    {
        Root.Effect = PerformanceProfile.ReducedEffects ? null : _rootShadow;
    }

    public void Configure(string dockPosition, bool autoHide, bool showMedia = true)
    {
        _dockPosition = dockPosition;
        _autoHide = autoHide;
        _showMedia = showMedia;
    }

    public void RefreshTheme()
    {
        Root.SetResourceReference(Border.BackgroundProperty, "SurfaceSolidBrush");
        Root.SetResourceReference(Border.BorderBrushProperty, "HairlineStrongBrush");
        InvalidateVisual();
        UpdateLayout();
    }

    /// <param name="connections">Все подключения в порядке «избранные → частые → остальные».</param>
    /// <param name="pinned">Избранные (или самые частые) — кнопки в один клик прямо на панели.</param>
    public void SetConnections(
        IReadOnlyList<ConnectionItem> connections,
        IReadOnlyList<ConnectionItem> pinned,
        Action<ConnectionItem> onConnect,
        Action<ConnectionItem> onShowPassword)
    {
        _connections = connections;
        _onConnect = onConnect;
        _onShowPassword = onShowPassword;
        PinnedPanel.Children.Clear();
        // На панели — до 4 избранных «чипов»: красная точка + имя. Остальные — в результатах поиска.
        foreach (var item in pinned.Take(4))
        {
            var label = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, item.IsFavorite ? "AccentBrush" : "SubtleBrush");
            label.Children.Add(dot);
            label.Children.Add(new TextBlock
            {
                Text = item.Name,
                MaxWidth = 96,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            var button = new WpfButton
            {
                Content = label,
                ToolTip = string.IsNullOrWhiteSpace(item.Hotkey)
                    ? $"Подключиться: {item.Name} ({item.Type})"
                    : $"Подключиться: {item.Name} ({item.Type}) — {item.Hotkey}"
            };
            button.SetResourceReference(StyleProperty, "DockChipButton");
            System.Windows.Automation.AutomationProperties.SetName(button, "Подключиться: " + item.Name);
            var captured = item;
            button.Click += (_, _) => ConnectTo(captured);
            PinnedPanel.Children.Add(button);
        }

        if (IsVisible) RenderServerList();
    }

    private List<ConnectionItem> _filtered = [];

    private void RenderServerList()
    {
        var query = ServerSearchBox.Text.Trim();
        _filtered = _connections
            .Where(c => query.Length == 0 ||
                        c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Address.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => query.Length > 0 && c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();
        ServerList.Items.Clear();
        foreach (var item in _filtered)
        {
            // Строка результата: плитка типа | имя + адрес | тип и клавиша.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = UiIconFactory.Create(item.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? "server" : "nav-connections", 16,
                    item.IsFavorite ? "AccentBrush" : "IconBrush"),
                Margin = new Thickness(0, 0, 12, 0)
            };
            tile.SetResourceReference(Border.BackgroundProperty, item.IsFavorite ? "AccentSoftBgBrush" : "SurfaceRaisedBrush");
            tile.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
            grid.Children.Add(tile);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var address = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.Comment) ? item.Address : $"{item.Address}  ·  {item.Comment}",
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            address.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            texts.Children.Add(address);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            var meta = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            if (!string.IsNullOrWhiteSpace(item.Hotkey))
            {
                var key = new TextBlock { Text = item.Hotkey, FontSize = 11, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                key.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
                meta.Children.Add(key);
            }

            var type = new Border { Padding = new Thickness(7, 1, 7, 1), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            type.SetResourceReference(Border.BackgroundProperty, "SurfaceRaisedBrush");
            type.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
            var typeText = new TextBlock { Text = item.Type, FontSize = 11 };
            typeText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            type.Child = typeText;
            meta.Children.Add(type);
            Grid.SetColumn(meta, 2);
            grid.Children.Add(meta);
            var listItem = new ListBoxItem { Content = grid, Tag = item, Padding = new Thickness(10, 6, 10, 6) };
            System.Windows.Automation.AutomationProperties.SetName(listItem, $"{item.Name}, {item.Type}");
            ServerList.Items.Add(listItem);
        }

        ServerPopupTitle.Text = _filtered.Count == 0
            ? "Ничего не найдено — проверьте имя или адрес"
            : query.Length == 0 ? "Избранные и частые" : "Результаты";
        ServerPopupCount.Text = _filtered.Count == 0 ? "" : $"{_filtered.Count} из {_connections.Count}";
        ServerList.Visibility = _filtered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ServerList.Items.Count > 0) ServerList.SelectedIndex = 0;
        ServerSearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // 2.1.1: фокус в поле при открытии Dock НЕ раскрывает список — можно сразу печатать, а список
    // появляется, когда начали вводить текст, щёлкнули по полю или нажали ↓.
    private void ServerSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        RenderServerList();
    }

    private void ServerSearch_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RenderServerList();
        OpenResults();
    }

    private void ServerSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderServerList();
        if (ServerSearchBox.Text.Length > 0) OpenResults();
    }

    /// <summary>Раскрыть результаты внутри панели (плавное появление, без отдельного всплывающего окна).</summary>
    private void OpenResults()
    {
        if (ResultsPanel.Visibility == Visibility.Visible) return;
        ResultsPanel.Visibility = Visibility.Visible;
        SearchShell.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
        if (PerformanceProfile.ReducedEffects) return;
        ResultsPanel.Opacity = 0;
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };
        ResultsPanel.BeginAnimation(OpacityProperty, fade);
    }

    private void CloseResults()
    {
        ResultsPanel.BeginAnimation(OpacityProperty, null);
        ResultsPanel.Opacity = 1;
        ResultsPanel.Visibility = Visibility.Collapsed;
        SearchShell.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
    }

    private void ServerSearch_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when ResultsPanel.Visibility != Visibility.Visible:
                RenderServerList();
                OpenResults();
                e.Handled = true;
                break;
            case Key.Down or Key.Up when ServerList.Items.Count > 0:
                ServerList.SelectedIndex = Math.Clamp(ServerList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, ServerList.Items.Count - 1);
                ServerList.ScrollIntoView(ServerList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                if (ResultsPanel.Visibility == Visibility.Visible && ServerList.SelectedItem is ListBoxItem { Tag: ConnectionItem item })
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    {
                        CloseServerPopup();
                        _onShowPassword?.Invoke(item);
                    }
                    else
                    {
                        ConnectTo(item);
                    }
                }

                e.Handled = true;
                break;
            case Key.Escape:
                if (ResultsPanel.Visibility == Visibility.Visible || ServerSearchBox.Text.Length > 0)
                {
                    CloseServerPopup();
                }
                else
                {
                    HideDock();
                }

                e.Handled = true;
                break;
        }
    }

    private void ServerList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source is not null and not ListBoxItem) source = VisualTreeHelper.GetParent(source);
        if (source is ListBoxItem { Tag: ConnectionItem item })
        {
            ConnectTo(item);
        }
    }

    private void ConnectTo(ConnectionItem item)
    {
        CloseServerPopup();
        _onConnect?.Invoke(item);
        if (_autoHide) HideDock();
    }

    private void CloseServerPopup()
    {
        ServerSearchBox.Text = "";
        CloseResults();
    }

    public async void ShowDock()
    {
        if (_closing)
        {
            return;
        }

        Opacity = 0;
        Show();
        PositionDock();
        Activate();
        // Можно сразу печатать имя сервера: Ctrl+Alt+Space → «ws2» → Enter.
        ServerSearchBox.Text = "";
        ServerSearchBox.Focus();
        _mediaTimer.Start();
        await UpdateNowPlaying();
        var anim = new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(150));
        BeginAnimation(OpacityProperty, anim);
    }

    private void PositionDock()
    {
        var area = SystemParameters.WorkArea;
        if (_dockPosition.Equals("Tray", StringComparison.OrdinalIgnoreCase))
        {
            // Окно имеет поле 16 px под тень — визуальный отступ от края экрана ≈ 18 px.
            Left = area.Right - ActualWidth - 2;
            Top = area.Bottom - ActualHeight - 2;
        }
        else
        {
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 2;
        }
    }

    private bool _closing;

    public void HideDock()
    {
        if (_closing)
        {
            return;
        }

        _mediaTimer.Stop();
        CloseResults();
        Hide();
    }

    public bool IsShown => IsVisible;

    private void PositionBottomCenter()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 18;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && !IsInsideButton(e.OriginalSource as DependencyObject) &&
            !IsInsideTextBox(e.OriginalSource as DependencyObject))
        {
            DragMove();
        }
    }

    private void Task_Click(object sender, RoutedEventArgs e) => _onNewTask();
    private void Note_Click(object sender, RoutedEventArgs e) => _onNewNote();
    private void Open_Click(object sender, RoutedEventArgs e) => _onOpenMain();
    private void Hide_Click(object sender, RoutedEventArgs e) => HideDock();

    private async void NpPlay_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.TogglePlayPauseAsync();
        await Task.Delay(250);
        await UpdateNowPlaying();
    }

    private async void NpNext_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.NextAsync();
        await Task.Delay(400);
        await UpdateNowPlaying();
    }

    private async void NpPrev_Click(object sender, RoutedEventArgs e)
    {
        await _mediaService.PreviousAsync();
        await Task.Delay(400);
        await UpdateNowPlaying();
    }

    private async Task UpdateNowPlaying()
    {
        if (!_showMedia)
        {
            MediaPanel.Visibility = Visibility.Collapsed;
            return;
        }

        // Док скрыт — опрос и перерисовка не нужны; при показе док обновится сам.
        if (!IsVisible)
        {
            return;
        }

        var snap = await _mediaService.GetSnapshotAsync();
        var visible = snap.HasSession ? Visibility.Visible : Visibility.Collapsed;
        MediaPanel.Visibility = visible;
        if (!snap.HasSession) return;

        UiHelpers.SetAlbumArt(DockAlbumArt, snap.AlbumArt);
        DockNpTitle.Text = snap.Title;
        DockNpArtist.Text = string.IsNullOrWhiteSpace(snap.Source)
            ? snap.Artist
            : $"{snap.Artist} · {snap.Source}".Trim(' ', '·');
        DockNpPlay.Content = UiIconFactory.CreateInherit(snap.IsPlaying ? "pause" : "play", 16);
    }

    private FrameworkElement DockContent(string icon, string label)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(MakeIcon(icon, 18));
        var text = new TextBlock
        {
            Text = label,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        stack.Children.Add(text);
        return stack;
    }

    private FrameworkElement MakeIcon(string iconName, double size)
    {
        return UiIconFactory.Create(iconName, size);
    }

    private static bool IsInsideTextBox(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.TextBoxBase) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is WpfButton) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    /// <summary>2.1.1: подсказки с сочетаниями из настроек «Горячие клавиши».</summary>
    public void RefreshHotkeyHints()
    {
        TaskButton.ToolTip = $"Новая задача ({AppHotkeys.Text("global.task")})";
        NoteButton.ToolTip = $"Новая заметка ({AppHotkeys.Text("global.note")})";
        HideButton.ToolTip = $"Скрыть панель ({AppHotkeys.Text("global.dock")})";
    }
}
