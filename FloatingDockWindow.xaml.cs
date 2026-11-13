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

        TaskButton.Content = DockContent("task", "Задача");
        NoteButton.Content = DockContent("note", "Заметка");
        OpenButton.Content = DockContent("open", "Открыть");
        ServerSearchIcon.Content = MakeIcon("search", 14);
        DockNpPrev.Content = MakeIcon("prev", 14);
        DockNpPlay.Content = MakeIcon("play", 15);
        DockNpNext.Content = MakeIcon("next", 14);
        HideButton.Content = MakeIcon("close", 14);

        Deactivated += (_, _) =>
        {
            ServerPopup.IsOpen = false;
            if (_autoHide && !_closing) HideDock();
        };
        Closing += (_, e) => { if (!e.Cancel) _closing = true; };
        Loaded += (_, _) => PositionDock();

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
        Root.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        Root.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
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
        foreach (var item in pinned)
        {
            var label = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            label.Children.Add(MakeIcon("server", 16));
            var text = new TextBlock
            {
                Text = item.Name,
                FontSize = 10,
                MaxWidth = 72,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            label.Children.Add(text);
            var button = new WpfButton
            {
                Content = label,
                ToolTip = string.IsNullOrWhiteSpace(item.Hotkey)
                    ? $"Подключиться: {item.Name} ({item.Type} {item.Address})"
                    : $"Подключиться: {item.Name} ({item.Type} {item.Address}) — {item.Hotkey}"
            };
            button.SetResourceReference(StyleProperty, "DockButton");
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
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock
            {
                Text = (item.IsFavorite ? "★ " : "") + item.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            grid.Children.Add(name);
            var meta = new TextBlock
            {
                Text = item.Type,
                FontSize = 11,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Grid.SetColumn(meta, 1);
            grid.Children.Add(meta);
            ServerList.Items.Add(new ListBoxItem { Content = grid, Tag = item, Padding = new Thickness(10, 6, 10, 6) });
        }

        ServerPopupTitle.Text = _filtered.Count == 0
            ? "Ничего не найдено"
            : query.Length == 0 ? "Избранные и частые" : $"Найдено: {_filtered.Count}";
        if (ServerList.Items.Count > 0) ServerList.SelectedIndex = 0;
        ServerSearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ServerSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        RenderServerList();
        ServerPopup.IsOpen = true;
    }

    private void ServerSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderServerList();
        ServerPopup.IsOpen = true;
    }

    private void ServerSearch_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when ServerList.Items.Count > 0:
                ServerList.SelectedIndex = Math.Clamp(ServerList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, ServerList.Items.Count - 1);
                ServerList.ScrollIntoView(ServerList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                if (ServerList.SelectedItem is ListBoxItem { Tag: ConnectionItem item })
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
                if (ServerPopup.IsOpen || ServerSearchBox.Text.Length > 0)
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
        ServerPopup.IsOpen = false;
        ServerSearchBox.Text = "";
        Keyboard.ClearFocus();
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
            Left = area.Right - ActualWidth - 18;
            Top = area.Bottom - ActualHeight - 18;
        }
        else
        {
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 18;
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
        ServerPopup.IsOpen = false;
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
            MediaSeparator.Visibility = Visibility.Collapsed;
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
        MediaSeparator.Visibility = visible;
        if (!snap.HasSession) return;

        UiHelpers.SetAlbumArt(DockAlbumArt, snap.AlbumArt);
        DockNpTitle.Text = snap.Title;
        DockNpArtist.Text = string.IsNullOrWhiteSpace(snap.Source)
            ? snap.Artist
            : $"{snap.Artist} · {snap.Source}".Trim(' ', '·');
        DockNpPlay.Content = MakeIcon(snap.IsPlaying ? "pause" : "play", 15);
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
}
