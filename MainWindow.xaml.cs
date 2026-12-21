using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DevCockpit;

public partial class MainWindow : Window
{
    private const int HotkeyNewNote = 1001;
    private const int HotkeyNewTask = 1002;
    private const int HotkeyDock = 1003;
    private const int HotkeySearch = 1004;
    private const int HotkeyScreenshot = 1005;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;

    private readonly ProjectStore _projectStore = new();
    private readonly JsonFileStore<NotesStoreData> _notesStore = new(AppPaths.NotesJson);
    private readonly JsonFileStore<ConnectionsStoreData> _connectionsStore = new(AppPaths.ConnectionsJson);
    private readonly JsonFileStore<AppSettingsData> _settingsStore = new(AppPaths.SettingsJson);
    private readonly JsonFileStore<TasksStoreData> _tasksStore = new(AppPaths.TasksJson);
    private readonly JsonFileStore<ActivityStoreData> _activityStore = new(AppPaths.ActivityJson);
    private readonly JsonFileStore<ProjectTemplatesStoreData> _templatesStore = new(AppPaths.ProjectTemplatesJson);
    private readonly JsonFileStore<MediaShelfStoreData> _mediaShelfStore = new(AppPaths.MediaShelfJson);

    private ProjectStoreData _projects = new();
    private NotesStoreData _notes = new();
    private ConnectionsStoreData _connections = new();
    private AppSettingsData _settings = new();
    private TasksStoreData _tasks = new();
    private ActivityStoreData _activity = new();
    private ProjectTemplatesStoreData _templates = new();
    private MediaShelfStoreData _mediaShelf = new();
    private DynamicIslandWindow? _dynamicIsland;
    private ProjectProfile? _selectedProject;
    private ProjectProfile? _focusProject;
    private DateTime? _focusStartedAt;
    private readonly Dictionary<string, ViewDisplayMode> _viewModes = new();
    private string _viewScope = "hub";
    private string _projectDetailTab = "notes";
    private readonly Dictionary<string, WpfButton> _sideNavButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Badge, TextBlock Text)> _navBadges = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeSideNavKey = "hub";
    private string _connectionTypeFilter = "Все";
    private readonly Stack<string> _backStack = new();
    private readonly Stack<string> _forwardStack = new();
    private string? _currentViewKey;
    private bool _isHistoryNavigation;
    private readonly DispatcherTimer _taskTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _pillTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly MediaService _mediaService = new();
    private readonly DispatcherTimer _mediaTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _telegramTimer = new() { Interval = TimeSpan.FromSeconds(45) };
    // Журнал пишется на диск не на каждое действие (fsync + .bak на UI-потоке), а не чаще раза в 2 с.
    private readonly DispatcherTimer _activitySaveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _lastNowPlayingKey;
    private byte[]? _lastNowPlayingArt;
    private readonly TelegramTaskService _telegramTaskService = new();
    private DateTime _lastTelegramDesktopWriteUtc = DateTime.MinValue;
    private TaskReminderWindow? _activeReminderWindow;
    private Guid? _activeTaskPillId;
    private Guid? _trackedTaskId;
    private Forms.NotifyIcon? _trayIcon;
    private bool _allowExit;
    private HwndSource? _hwndSource;
    private FloatingDockWindow? _dockWindow;
    private GlobalSearchWindow? _globalSearchWindow;

    public MainWindow()
    {
        InitializeComponent();
        AppPaths.EnsureDataDirectory();
        InitializeWindowIcons();
        LoadData();
        if (WindowBoundsService.IsPlacementMaximized(_settings.MainWindowPlacement))
        {
            WindowState = WindowState.Maximized;
        }
        AfterLoadData();
        BuildNavGrouped();
        SetupTrayIcon();
        _taskTimer.Tick += (_, _) => CheckTaskReminders();
        _taskTimer.Start();
        _pillTimer.Tick += (_, _) =>
        {
            // Секундомер задачи в заголовке не нужен, пока окно в трее или свёрнуто.
            if (IsVisible && WindowState != WindowState.Minimized) UpdateActiveTaskPill();
        };
        _activitySaveTimer.Tick += (_, _) => FlushActivityLog();
        Dispatcher.ShutdownStarted += (_, _) => FlushPendingSaves();
        IsVisibleChanged += (_, _) => OnWindowVisibilityChanged();
        StateChanged += (_, _) => OnWindowVisibilityChanged();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PreviewMouseMove += OnGlowMouseMove;
        Loaded += (_, _) =>
        {
            SingleInstanceService.StartActivationListener(this, HandleExternalCommand);
            RefreshQuickAccess();
            ScheduleMessengerPreload();
            if (App.PendingCommand is { } pending)
            {
                App.PendingCommand = null;
                Dispatcher.BeginInvoke(() => HandleExternalCommand(pending), DispatcherPriority.ApplicationIdle);
            }
            CheckTaskReminders();
            UpdateActiveTaskPill();
            UpdateResponsiveSidebar();
        };
        SizeChanged += (_, _) => UpdateResponsiveSidebar();
        ContentChromeGrid.SizeChanged += (_, _) => UpdateMessengerHeaderDensity();
        TaskNotificationService.NotificationActivated += OnTaskNotificationActivated;
        ShowHub();
        InitializeNowPlaying();
        ApplyDynamicIslandSetting();
        InitializeTelegramPolling();
        AddLog("OK", "WideS запущен.");
    }

    private void InitializeTelegramPolling()
    {
        _telegramTimer.Tick += async (_, _) => await PollTelegramTasksAsync();
        if (CanPollTelegram())
        {
            _telegramTimer.Start();
            _ = PollTelegramTasksAsync();
        }
    }

    private async void InitializeNowPlaying()
    {
        NpPrev.Content = UiIconFactory.CreateInherit("prev", 14);
        NpPlay.Content = UiIconFactory.CreateInherit("play", 16);
        NpNext.Content = UiIconFactory.CreateInherit("next", 14);
        try
        {
            await _mediaService.InitializeAsync();
            _mediaTimer.Tick += async (_, _) => await UpdateNowPlaying();
            _mediaTimer.Start();
            await UpdateNowPlaying();
        }
        catch
        {
            NowPlayingPanel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task UpdateNowPlaying()
    {
        if (!WorkModeService.ShowMedia(_settings.WorkMode))
        {
            NowPlayingPanel.Visibility = Visibility.Collapsed;
            _lastNowPlayingKey = null;
            return;
        }

        var islandActive = _dynamicIsland is { IsVisible: true };
        // Окно в трее или свёрнуто и Dynamic Island выключен — не опрашиваем систему.
        if ((!IsVisible || WindowState == WindowState.Minimized) && !islandActive)
        {
            return;
        }

        var snap = await _mediaService.GetSnapshotAsync();
        _dynamicIsland?.UpdateMedia(snap);
        ApplyMediaToHubCard(snap);
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }

        if (!snap.HasSession)
        {
            NowPlayingPanel.Visibility = Visibility.Collapsed;
            _lastNowPlayingKey = null;
            return;
        }

        // Раньше каждые 2 с заново декодировалась обложка и пересоздавались иконки, даже без изменений.
        var key = $"{snap.Source}\n{snap.Title}\n{snap.Artist}\n{snap.IsPlaying}";
        if (key == _lastNowPlayingKey && ReferenceEquals(snap.AlbumArt, _lastNowPlayingArt) &&
            (NowPlayingPanel.Visibility == Visibility.Visible || _compactSidebarApplied == true))
        {
            return;
        }

        _lastNowPlayingKey = key;
        _lastNowPlayingArt = snap.AlbumArt;
        NowPlayingPanel.Visibility = _compactSidebarApplied == true ? Visibility.Collapsed : Visibility.Visible;
        NpTitle.Text = snap.Title;
        NpArtist.Text = snap.Artist;
        var source = string.IsNullOrWhiteSpace(snap.Source) ? "Сейчас играет" : snap.Source;
        NowPlayingPanel.ToolTip = string.IsNullOrWhiteSpace(snap.Artist)
            ? $"{source}: {snap.Title}"
            : $"{source}: {snap.Title} — {snap.Artist}";
        NpPlay.Content = UiIconFactory.CreateInherit(snap.IsPlaying ? "pause" : "play", 16);
        UiHelpers.SetAlbumArt(NpAlbumArt, snap.AlbumArt);
    }

    private void NowPlayingPanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Клики по плееру не должны начинать перетаскивание окна.
        e.Handled = true;
    }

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

    private void ToggleDock()
    {
        if (UseRadialDock)
        {
            ToggleRadialMenu();
            return;
        }

        _dockWindow ??= new FloatingDockWindow(
            _mediaService,
            () => AddTask(forceCommon: true),
            () => AddNote(forceCommon: true),
            ShowFromTray);

        RefreshDockConnections();

        if (_dockWindow.IsShown)
        {
            _dockWindow.HideDock();
        }
        else
        {
            _dockWindow.Configure(_settings.DockPosition, _settings.DockAutoHide, WorkModeService.ShowMedia(_settings.WorkMode));
            _dockWindow.ShowDock();
        }
    }

    private void RefreshDockConnections()
    {
        if (_dockWindow is null) return;
        var dockList = DockConnections();
        _dockWindow.SetConnections(dockList, dockList.Take(5).ToList(), Connect, ShowConnectionPassword);
    }

    private void ApplyDynamicIslandSetting()
    {
        if (_settings.DynamicIslandEnabled)
        {
            if (_dynamicIsland is null)
            {
                _dynamicIsland = new DynamicIslandWindow(
                    () => _ = _mediaService.PreviousAsync(),
                    () => _ = ToggleHubMediaAsync(),
                    () => _ = _mediaService.NextAsync(),
                    ShowFromTray);
                _dynamicIsland.ApplyAccent(ThemeService.GlowPrimaryColor(_settings.AccentTheme));
                WireDynamicIsland(_dynamicIsland);
            }
            _dynamicIsland.ShowIsland();
        }
        else
        {
            _dynamicIsland?.HideIsland();
        }
    }

    private void ShowConnectionPassword(ConnectionItem item)
    {
        var password = SecretService.Unprotect(item.EncryptedPassword);
        var win = new ConnectionPasswordWindow(item.Name, password) { Owner = this };
        WindowPlacementService.PlaceOnPrimary(win);
        win.Show();
    }

    private bool UsesTelegramDesktopExport() =>
        !_settings.TelegramSource.Equals("BotApi", StringComparison.OrdinalIgnoreCase);

    private bool CanPollTelegram()
    {
        if (!_settings.TelegramEnabled) return false;
        return UsesTelegramDesktopExport()
            ? !string.IsNullOrWhiteSpace(_settings.TelegramDesktopExportPath)
            : !string.IsNullOrWhiteSpace(SecretService.Unprotect(_settings.TelegramBotTokenEncrypted));
    }

    private async Task PollTelegramTasksAsync(bool force = false, bool showSummary = false)
    {
        if (!force && !_settings.TelegramEnabled) return;

        TelegramPollResult result;
        if (UsesTelegramDesktopExport())
        {
            var path = _settings.TelegramDesktopExportPath;
            if (!force && File.Exists(path))
            {
                var writeUtc = File.GetLastWriteTimeUtc(path);
                if (writeUtc == _lastTelegramDesktopWriteUtc) return;
            }

            result = await _telegramTaskService.ImportDesktopExportAsync(path);
            if (result.Success && File.Exists(path))
            {
                _lastTelegramDesktopWriteUtc = File.GetLastWriteTimeUtc(path);
            }
        }
        else
        {
            result = await _telegramTaskService.PollAsync(_settings);
        }

        if (!result.Success)
        {
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                AddLog("ERR", $"Telegram: {result.Error}");
                if (showSummary) WpfMessageBox.Show(this, result.Error, "Импорт Telegram");
            }
            return;
        }

        if (!UsesTelegramDesktopExport() && result.LastUpdateId > _settings.TelegramLastUpdateId)
        {
            _settings.TelegramLastUpdateId = result.LastUpdateId;
            _settingsStore.Save(_settings);
        }

        var added = ImportTelegramTasks(result.Tasks);
        if (showSummary)
        {
            var source = UsesTelegramDesktopExport() ? "экспорте Telegram Desktop" : "Bot API";
            WpfMessageBox.Show(this,
                $"Проверка завершена.\n\nНайдено задач в {source}: {result.Tasks.Count}\nДобавлено новых: {added}",
                "Импорт Telegram");
        }
    }

    private int ImportTelegramTasks(IEnumerable<TelegramIncomingTask> incomingTasks)
    {
        var added = 0;
        foreach (var incoming in incomingTasks)
        {
            if (_tasks.Tasks.Any(t =>
                    (!string.IsNullOrWhiteSpace(t.TelegramKey) && t.TelegramKey == incoming.TelegramKey) ||
                    (!string.IsNullOrWhiteSpace(t.TelegramExternalId) && t.TelegramExternalId == incoming.Parsed.ExternalId)))
            {
                continue;
            }

            var parsed = incoming.Parsed;
            var startAt = parsed.StartAt.Year >= 2000 ? parsed.StartAt : DateTime.Now;
            var endAt = startAt.AddHours(2);

            var task = new TaskItem
            {
                Title = parsed.Title,
                Description = parsed.Description,
                Status = "Выполняется",
                StartAt = startAt,
                EndAt = endAt,
                ReminderAt = null,
                TelegramKey = incoming.TelegramKey,
                TelegramExternalId = parsed.ExternalId,
                CreatedAt = DateTime.Now
            };
            _tasks.Tasks.Add(task);
            added++;
        }

        if (added <= 0) return 0;

        _tasksStore.Save(_tasks);
        AddLog("OK", $"Telegram: добавлено задач {added}.");
        if (_currentViewKey == "tasks") ShowTasks();
        return added;
    }

    private void RestartTelegramPolling()
    {
        _telegramTimer.Stop();
        _lastTelegramDesktopWriteUtc = DateTime.MinValue;
        if (CanPollTelegram())
        {
            _telegramTimer.Start();
            _ = PollTelegramTasksAsync();
        }
    }




    private void LoadData()
    {
        _projects = _projectStore.Load();
        _notes = _notesStore.Load();
        _connections = _connectionsStore.Load();
        _settings = _settingsStore.Load();
        _settings.Hotkeys ??= new();
        AppHotkeys.Load(_settings.Hotkeys);
        _tasks = _tasksStore.Load();
        _activity = _activityStore.Load();
        _templates = _templatesStore.Load();
        try
        {
            _mediaShelf = _mediaShelfStore.Load();
        }
        catch (Exception ex)
        {
            // Полка — личные хотелки; битый файл не должен мешать запуску. Сам файл JsonFileStore не трогает.
            _mediaShelf = new MediaShelfStoreData();
            AddLog("ERR", "Не удалось прочитать media-shelf.json: " + ex.Message);
        }
        _mediaShelf.Items ??= [];
        _mediaShelf.Items.RemoveAll(i => i is null);
        foreach (var i in _mediaShelf.Items)
        {
            i.Title ??= ""; i.Category ??= "Игры"; i.Status ??= "Хочу"; i.Url ??= ""; i.CoverUrl ??= ""; i.CoverLocalPath ??= ""; i.Note ??= "";
        }
        EnsureProjectTemplateDefaults();
        MigrateCreatedAtDefaults();
        RunProjectsV3Migration();
        _selectedProject = _projects.Projects.FirstOrDefault();
    }

    private void RunProjectsV3Migration()
    {
        var report = ProjectMigrationService.MigrateIfNeeded(
            AppPaths.DataDirectory, _projects, _notes, _tasks, _connections, _activity, _settings);
        if (!report.Changed) return;
        _notesStore.Save(_notes);
        _tasksStore.Save(_tasks);
        _connectionsStore.Save(_connections);
        _settingsStore.Save(_settings);
        if (report.NotesMigrated + report.TasksMigrated + report.ConnectionsMigrated > 0)
        {
            AddLog("OK", $"Миграция 3.0: перенесено из проектов — заметок {report.NotesMigrated}, задач {report.TasksMigrated}, подключений {report.ConnectionsMigrated}.");
        }
    }

    private Style RequireStyle(string key)
    {
        if (TryFindResource(key) is Style style) return style;
        if (System.Windows.Application.Current.TryFindResource(key) is Style appStyle) return appStyle;
        throw new InvalidOperationException($"Стиль '{key}' не найден в ресурсах приложения.");
    }

    private void MigrateCreatedAtDefaults()
    {
        var migrated = false;
        foreach (var item in _projects.Projects.Where(p => p.CreatedAt.Year < 2000))
        {
            item.CreatedAt = DateTime.Now;
            migrated = true;
        }
        foreach (var item in _notes.Notes.Where(n => n.CreatedAt.Year < 2000))
        {
            item.CreatedAt = DateTime.Now;
            migrated = true;
        }
        foreach (var item in _connections.Connections.Where(c => c.CreatedAt.Year < 2000))
        {
            item.CreatedAt = DateTime.Now;
            migrated = true;
        }
        foreach (var item in _tasks.Tasks.Where(t => t.CreatedAt.Year < 2000))
        {
            item.CreatedAt = DateTime.Now;
            migrated = true;
        }
        if (migrated)
        {
            _projectStore.Save(_projects);
            _notesStore.Save(_notes);
            _connectionsStore.Save(_connections);
            _tasksStore.Save(_tasks);
        }
    }

    private static string NavIconKey(string key) => key switch
    {
        "hub" => "home",
        "inbox" => "plus",
        "media" => "manga",
        "projects" => "nav-projects",
        "tasks" => "nav-tasks",
        "notes" => "nav-notes",
        "connections" => "nav-connections",
        "messengers" => "nav-messengers",
        "music" => "music",
        "tiktok" => "nav-tiktok",
        "manga" => "nav-manga",
        "settings" => "nav-settings",
        _ => "nav-projects"
    };

    private void AddNav(string text, string key, Action action, System.Windows.Controls.Panel? target = null)
    {
        _navActions.Add(action);
        var hotkey = _navActions.Count <= 9 ? $"Ctrl+{_navActions.Count}" : "";
        // Строка раздела: иконка 18 | подпись | счётчик (или подсказка клавиши при наведении).
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconHost = new Grid { Width = 20, Height = 20 };
        var icon = UiIconFactory.CreateInherit(NavIconKey(key), 18);
        icon.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        iconHost.Children.Add(icon);
        grid.Children.Add(iconHost);
        _navIcons[key] = iconHost;

        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        _navLabels[key] = label;

        var badgeText = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = WpfBrushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Border
        {
            Style = RequireStyle("CountBadge"),
            Child = badgeText,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(badge, 2);
        grid.Children.Add(badge);
        _navBadges[key] = (badge, badgeText);

        var button = new WpfButton
        {
            Content = grid,
            Tag = key,
            ToolTip = string.IsNullOrEmpty(hotkey) ? text : $"{text}  ·  {hotkey}",
            Style = RequireStyle("NavButton")
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        _sideNavButtons[key] = button;
        (target ?? NavPanel).Children.Add(button);
    }

    private readonly Dictionary<string, FrameworkElement> _navIcons = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateNavHighlight(string? viewKey = null)
    {
        var key = viewKey ?? _currentViewKey ?? "projects";
        string? sideKey = key switch
        {
            "hub" or "inbox" or "media" or "notes" or "connections" or "tasks" or "messengers" or "music" or "tiktok" or "manga" or "settings" => key,
            _ => key.StartsWith("project:", StringComparison.OrdinalIgnoreCase) ? "projects" : null
        };
        if (sideKey is not null)
        {
            _activeSideNavKey = sideKey;
        }

        var activeStyle = _compactSidebarApplied == true ? "NavButtonActiveCompact" : "NavButtonActive";
        foreach (var (navKey, button) in _sideNavButtons)
        {
            var active = navKey.Equals(_activeSideNavKey, StringComparison.OrdinalIgnoreCase);
            button.Style = RequireStyle(active ? activeStyle : "NavButton");
            // Активный раздел: иконка красная — главный акцент панели.
            if (_navIcons.TryGetValue(navKey, out var iconHost))
            {
                if (active) iconHost.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush");
                else iconHost.ClearValue(System.Windows.Documents.TextElement.ForegroundProperty);
            }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            RestoreFromMaximizedForDrag(e.GetPosition(this));
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove может бросить, если кнопка мыши уже отпущена.
        }
    }

    /// <summary>Как в Windows: при перетаскивании развёрнутого окна — свернуть и держать курсор на title bar.</summary>
    private void RestoreFromMaximizedForDrag(System.Windows.Point mouseInWindow)
    {
        // Общая реализация учитывает DPI и монитор под курсором (см. EditorWindowHelper).
        EditorWindowHelper.RestoreFromMaximizedForDrag(this, mouseInWindow);
        SyncMaximizeButtonIcon();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void GlobalSearch_Click(object sender, RoutedEventArgs e) => ShowGlobalSearch();

    private void DockToggle_Click(object sender, RoutedEventArgs e) => ToggleDock();

    private void Journal_Click(object sender, RoutedEventArgs e)
    {
        _logSessionCount = 0;
        _logSessionErrorCount = 0;
        UpdateLogPreview();
        ShowLogView();
    }

    private void ActiveTaskPill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Не начинать DragMove окна при клике по pill задачи.
        e.Handled = true;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => HideToTray();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _hwndSource?.AddHook(WndProc);
        // Разворачивание строго в рабочую область монитора (панель задач, разные DPI и размеры мониторов).
        WindowBoundsService.Attach(this);
        // Положение с прошлого запуска (монитор, размер); ниже EnsureVisible зажимает его в видимый экран.
        WindowBoundsService.RestorePlacement(this, _settings.MainWindowPlacement);
        // 1360×860 DIP при масштабе 150% на ноутбуке 1920×1080 больше экрана — ужимаем до рабочей области.
        WindowBoundsService.EnsureVisible(this);
        RegisterAppGlobalHotkeys();
        RefreshHotkeyHints();
        InitDockTrigger();
        InitClipboardHistory();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_allowExit)
        {
            SingleInstanceService.Release();
        }

        if (!_allowExit)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        UnregisterAppGlobalHotkeys(handle);
        UnregisterConnectionHotkeys(handle);
        _hwndSource?.RemoveHook(WndProc);
        SaveWindowPlacement();
        FlushPendingSaves();
        _dockWindow?.Close();
        _dynamicIsland?.Close();
        _dynamicIsland = null;
        DisposeDock231();
        _trayIcon?.Dispose();
        DisposeWebApps();
        base.OnClosing(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmEnterSizeMove)
        {
            OnEnterSizeMove();
        }
        else if (msg == WmExitSizeMove)
        {
            OnExitSizeMove();
        }

        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyNewNote)
            {
                ShowFromTray();
                AddNote(true);
                handled = true;
            }
            else if (id == HotkeyNewTask)
            {
                ShowFromTray();
                AddTask(true);
                handled = true;
            }
            else if (id == HotkeyDock)
            {
                ToggleDock();
                handled = true;
            }
            else if (id == HotkeyScreenshot)
            {
                StartScreenshot();
                handled = true;
            }
            else if (id == HotkeySearch)
            {
                ShowFromTray();
                ShowGlobalSearch();
                handled = true;
            }
            else if (TryHandleConnectionHotkey(id))
            {
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void OnWindowVisibilityChanged()
    {
        UpdateGlowAnimationState();
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            _ = UpdateNowPlaying();
            UpdateActiveTaskPill();
        }
    }

    private void ScheduleActivitySave()
    {
        if (!_activitySaveTimer.IsEnabled)
        {
            _activitySaveTimer.Start();
        }
    }

    private void FlushActivityLog()
    {
        _activitySaveTimer.Stop();
        try
        {
            _activityStore.Save(_activity);
        }
        catch
        {
            // Журнал действий не критичен: следующая запись повторит сохранение.
        }
    }

    private void FlushPendingSaves()
    {
        if (_activitySaveTimer.IsEnabled)
        {
            FlushActivityLog();
        }

        FlushMangaLastUrl();
    }

    private void SetupTrayIcon()
    {
        // Меню трея: избранные серверы в один клик + поиск; пересобирается при каждом открытии.
        var menu = CreateTrayMenuShell();
        BuildTrayMenu(menu);
        menu.Opening += (_, _) => BuildTrayMenu(menu);

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "WideS",
            Icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? ""),
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowFromTray();
        };
    }

    private void InitializeWindowIcons()
    {
        // Единый размер иконок хрома: 16 px (кнопки окна — 14 px, как в Windows 11).
        // CreateInherit: иконка берёт цвет из Foreground кнопки — hover и disabled меняют и её.
        MinimizeButton.Content = UiIconFactory.CreateInherit("minus", 14);
        MaximizeButton.Content = UiIconFactory.CreateInherit("maximize", 14);
        CloseButton.Content = UiIconFactory.CreateInherit("close", 14);
        BackButton.Content = UiIconFactory.CreateInherit("back", 16);
        ForwardButton.Content = UiIconFactory.CreateInherit("forward", 16);
        GlobalSearchIcon.Content = UiIconFactory.Create("search", 16, "MutedBrush");
        DockToggleButton.Content = UiIconFactory.CreateInherit("dock", 16);
        JournalButton.Content = UiIconFactory.CreateInherit("journal", 16);
        WebZoomOutButton.Content = UiIconFactory.CreateInherit("minus", 14);
        WebZoomInButton.Content = UiIconFactory.CreateInherit("plus", 14);
        WebHomeButton.Content = UiIconFactory.CreateInherit("home", 16);
        WebReloadButton.Content = UiIconFactory.CreateInherit("reload", 16);
        WebReaderButton.Content = UiIconFactory.CreateInherit("fullscreen", 16);
        NpArtPlaceholder.Content = UiIconFactory.Create("music", 16, "MutedBrush");
        BrandVersionText.Text = $"версия {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(2) ?? "2.1"}";
        StateChanged += (_, _) => ApplyWindowStateChrome();
        ApplyWindowStateChrome();
    }

    private void StyleQuietIconButton(WpfButton button)
    {
        button.Padding = new Thickness(0);
    }

    private void HideToTray()
    {
        SaveWindowPlacement();
        Hide();
    }

    private void SaveWindowPlacement()
    {
        var placement = WindowBoundsService.CapturePlacement(this);
        if (string.IsNullOrEmpty(placement) || placement == _settings.MainWindowPlacement)
        {
            return;
        }

        _settings.MainWindowPlacement = placement;
        try
        {
            _settingsStore.Save(_settings);
        }
        catch
        {
            // Положение окна не критично.
        }
    }

    private void ShowFromTray()
    {
        SingleInstanceService.ActivateWindow(this);
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        ApplyWindowStateChrome();
    }

    private void SyncMaximizeButtonIcon()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = UiIconFactory.CreateInherit(maximized ? "restore" : "maximize", 14);
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Восстановить" : "Развернуть");
    }

    private void ApplyWindowStateChrome()
    {
        SyncMaximizeButtonIcon();
        var maximized = WindowState == WindowState.Maximized;
        var radius = maximized ? new CornerRadius(0) : new CornerRadius(8);
        var titleRadius = maximized ? new CornerRadius(0) : new CornerRadius(0, 7, 0, 0);
        RootChromeBorder.CornerRadius = radius;
        TitleBarBorder.CornerRadius = titleRadius;
        if (WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.CornerRadius = radius;
        }
    }

    private void EnterView(string key)
    {
        if (_immersiveMode && key != "manga")
        {
            SetImmersiveMode(false);
        }

        if (_currentViewKey == key)
        {
            return;
        }

        if (!_isHistoryNavigation && _currentViewKey is not null)
        {
            _backStack.Push(_currentViewKey);
            _forwardStack.Clear();
        }

        _currentViewKey = key;
        UpdateNavHighlight(key);
        UpdateNavigationButtons();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentWebNavigation?.CanGoBack == true)
        {
            CurrentWebNavigation.GoBack();
            return;
        }

        if (_backStack.Count == 0 || _currentViewKey is null) return;
        _forwardStack.Push(_currentViewKey);
        ActivateView(_backStack.Pop(), true);
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentWebNavigation?.CanGoForward == true)
        {
            CurrentWebNavigation.GoForward();
            return;
        }

        if (_forwardStack.Count == 0 || _currentViewKey is null) return;
        _backStack.Push(_currentViewKey);
        ActivateView(_forwardStack.Pop(), true);
    }

    private void ActivateView(string key, bool historyNavigation = false)
    {
        // 2.3.0: выключенный в настройках раздел не открывается (история, Jump List, Ctrl+цифра).
        if (!SectionEnabled(key)) key = "hub";
        _isHistoryNavigation = historyNavigation;
        try
        {
            if (key.StartsWith("project:", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(key["project:".Length..], out var projectId))
            {
                var project = _projects.Projects.FirstOrDefault(p => p.Id == projectId);
                if (project is not null)
                {
                    ShowProjectDetail(project);
                    return;
                }
            }

            switch (key)
            {
                case "hub": ShowHub(); break;
                case "inbox": ShowInbox(); break;
                case "media": ShowMediaShelf(); break;
                case "notes": ShowNotes(); break;
                case "connections": ShowConnections(); break;
                case "projects": ShowHub(); break;
                case "tasks": ShowTasks(); break;
                case "messengers": ShowMessengers(); break;
                case "music": ShowMusic(); break;
                case "tiktok": ShowTikTok(); break;
                case "manga": ShowManga(); break;
                case "history": ShowHistory(); break;
                case "settings": ShowSettings(); break;
                default: ShowHub(); break;
            }
        }
        finally
        {
            _isHistoryNavigation = false;
        }
    }

    private string TabTitle(string key)
    {
        if (key.StartsWith("project:", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(key["project:".Length..], out var projectId))
        {
            return _projects.Projects.FirstOrDefault(p => p.Id == projectId)?.Name ?? "Проект";
        }

        return key switch
        {
            "hub" => "Личный Хаб",
            "inbox" => "Инбокс",
            "media" => "Медиа и хотелки",
            "notes" => "Заметки",
            "connections" => "Подключения",
            "projects" => "Личный Хаб",
            "tasks" => "Задачи",
            "history" => "История",
            "manga" => "Манга",
            "settings" => "Настройки",
            _ => key
        };
    }

















    private static bool ProjectHasWorkspace(ProjectProfile project)
    {
        if (!string.IsNullOrWhiteSpace(project.EditorPath) && File.Exists(project.EditorPath))
        {
            return true;
        }

        return FindWorkspaceFile(project) is not null;
    }















    private void EnsureProjectTemplateDefaults()
    {
        if (_templates.Templates.Count > 0) return;

        _templates.Templates.Add(new ProjectTemplateItem
        {
            Name = "Стандартный проект WideS",
            Folders = ["Docs", "Source", "Tests", "Releases", "_Inbox"],
            NoteTitles = ["README проекта", "Контекст проекта", "Решения и договоренности"]
        });
        _templatesStore.Save(_templates);
    }










 

 




 







    private void AddNote_Click(object sender, RoutedEventArgs e) => AddNote();
    private void AddConnection_Click(object sender, RoutedEventArgs e) => AddConnection();
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenSelectedFolder();































    private void OpenWorkspace()
    {
        var project = RequireProject();
        if (project is null) return;
        OpenWorkspace(project);
    }



    private void ShowGlobalSearch()
    {
        if (_globalSearchWindow is { IsVisible: true })
        {
            _globalSearchWindow.Activate();
            return;
        }

        _globalSearchWindow = new GlobalSearchWindow(SearchAll) { Owner = this };
        _globalSearchWindow.Closed += (_, _) => _globalSearchWindow = null;
        WindowPlacementService.PlaceOnPrimary(_globalSearchWindow);
        _globalSearchWindow.Show();
    }

    private GlobalSearchWindow.SearchHit ConnectionHit(ConnectionItem connection) =>
        new(connection.IsFavorite ? "★ " + connection.Type : connection.Type,
            connection.Name,
            string.IsNullOrWhiteSpace(connection.Hotkey) ? connection.Address : $"{connection.Address}   ·   {connection.Hotkey}",
            () => Connect(connection),
            IsConnection: true);

    private IReadOnlyList<GlobalSearchWindow.SearchHit> SearchAll(string query)
    {
        // Пустой запрос — избранные и частые серверы: Ctrl+K → Enter подключает самый частый.
        if (string.IsNullOrWhiteSpace(query))
        {
            return RankedConnections().Take(8).Select(ConnectionHit).ToList();
        }

        // Серверы — первыми: совпадение с начала имени, затем по частоте подключений.
        var connectionHits = _connections.Connections
            .Where(c => MatchesConnection(c, query))
            .OrderByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.IsFavorite)
            .ThenByDescending(c => c.ConnectCount)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(8)
            .Select(ConnectionHit)
            .ToList();

        var hits = new List<(DateTime SortAt, GlobalSearchWindow.SearchHit Hit)>();

        foreach (var project in _projects.Projects.Where(p =>
                     p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     p.ProjectFolder.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            hits.Add((project.LastOpenedAt ?? project.CreatedAt,
                new GlobalSearchWindow.SearchHit("Проект", project.Name, project.ProjectFolder, () => ShowProjectDetail(project))));
        }

        foreach (var note in _notes.Notes.Where(n =>
                     n.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     n.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            hits.Add((note.UpdatedAt,
                new GlobalSearchWindow.SearchHit("Заметка", note.Title, Preview(note.Text, 80), () => ViewNote(note))));
        }

        foreach (var task in _tasks.Tasks.Where(t =>
                     t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     t.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            hits.Add((task.StartAt,
                new GlobalSearchWindow.SearchHit("Задача", task.Title, TaskStatusText(task), () => EditTask(task))));
        }

        return connectionHits
            .Concat(hits.OrderByDescending(x => x.SortAt).Select(x => x.Hit).Take(14))
            .ToList();
    }






    private ProjectProfile? RequireProject()
    {
        _selectedProject ??= _projects.Projects.FirstOrDefault();
        if (_selectedProject is not null) return _selectedProject;
        WpfMessageBox.Show(this, "Сначала добавьте проект.", "WideS");
        return null;
    }

    private string PromptText(string title, string placeholder)
    {
        var box = new WpfTextBox { MinWidth = 320, Margin = new Thickness(0, 8, 0, 14) };
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = 420,
            Height = 170,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (WpfBrush)FindResource("AppBgBrush"),
            Foreground = (WpfBrush)FindResource("TextBrush")
        };
        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(Text(placeholder, 14, (WpfBrush)FindResource("MutedBrush"), new Thickness()));
        stack.Children.Add(box);
        var buttons = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        buttons.Children.Add(ActionButton("OK", () => { dialog.Tag = box.Text.Trim(); dialog.Close(); }));
        buttons.Children.Add(ActionButton("Отмена", () => dialog.Close(), false));
        stack.Children.Add(buttons);
        dialog.Content = stack;
        dialog.Loaded += (_, _) => box.Focus();
        dialog.ShowDialog();
        return dialog.Tag as string ?? "";
    }

    private void Copy(string value, string message)
    {
        WpfClipboard.SetText(value ?? "");
        AddLog("OK", message);
    }

    private void AddLog(string status, string message)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {status}  {message}{Environment.NewLine}");
        LogBox.ScrollToEnd();
        _logSessionCount++;
        if (string.Equals(status, "ERR", StringComparison.OrdinalIgnoreCase))
        {
            _logSessionErrorCount++;
        }
        UpdateLogPreview();
        _activity.Entries.Add(new ActivityEntry
        {
            At = DateTime.Now,
            Status = status,
            Message = message,
            WorkspaceId = _selectedProject?.Id
        });
        if (_activity.Entries.Count > 1000)
        {
            _activity.Entries = _activity.Entries.OrderByDescending(x => x.At).Take(1000).OrderBy(x => x.At).ToList();
        }
        ScheduleActivitySave();
    }

    private WpfBrush ThemeBorderMain() => (WpfBrush)FindResource("BorderMainBrush");

    private void RefreshCurrentView()
    {
        if (!string.IsNullOrWhiteSpace(_currentViewKey))
        {
            ActivateView(_currentViewKey, true);
            return;
        }

        ShowProjects();
    }

    private Border Card(string title)
    {
        var card = new Border { Style = (Style)FindResource("Card"), Width = 352, MinHeight = 148 };
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "HairlineStrongBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        return card;
    }

    private Border CardText(string title, string text)
    {
        var card = Card(title);
        card.Child = WithTitle(title, Text(text, 14, (WpfBrush)FindResource("MutedBrush"), new Thickness()));
        return card;
    }

    private Border CardText(string title, string text, Action action)
    {
        var card = CardText(title, text);
        card.Cursor = System.Windows.Input.Cursors.Hand;
        card.ToolTip = "Нажмите, чтобы открыть";
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsInsideButton(e.OriginalSource as DependencyObject))
            {
                action();
            }
        };
        return card;
    }

    private DockPanel SectionWithActions(Action<WrapPanel> buildActions, out System.Windows.Controls.Panel contentPanel)
    {
        var root = new DockPanel();
        var actions = new WrapPanel { Margin = new Thickness(0) };
        buildActions(actions);

        var actionShell = new Border { Style = (Style)FindResource("SectionToolbar"), Child = actions };
        DockPanel.SetDock(actionShell, Dock.Top);
        root.Children.Add(actionShell);

        contentPanel = ItemsPanel();
        root.Children.Add(contentPanel);
        return root;
    }

    private System.Windows.Controls.Panel ItemsPanel()
    {
        return IsTileView(_viewScope)
            ? new WrapPanel { Margin = new Thickness(0) }
            : new StackPanel { Margin = new Thickness(0) };
    }

    private ViewDisplayMode GetViewMode(string scope) =>
        _viewModes.TryGetValue(scope, out var mode) ? mode : ViewDisplayMode.Tile;

    private bool IsTileView(string scope) => GetViewMode(scope) == ViewDisplayMode.Tile;

    private bool IsListView(string scope) => GetViewMode(scope) == ViewDisplayMode.List;

    private bool IsTableView(string scope) => GetViewMode(scope) == ViewDisplayMode.Table;

    private void AddViewModeButtons(System.Windows.Controls.Panel target, Action refresh)
    {
        target.Children.Add(ViewModeSegment(refresh, includeTable: true));
    }

    private WpfButton ViewModeButton(ViewDisplayMode mode, Action refresh)
    {
        var scope = _viewScope;
        var selected = GetViewMode(scope) == mode;
        var (icon, tip) = mode switch
        {
            ViewDisplayMode.List => ("list", "Список"),
            ViewDisplayMode.Table => ("table", "Таблица"),
            _ => ("grid", "Плитки")
        };
        var button = new WpfButton
        {
            Style = RequireStyle(selected ? "SegmentButtonActive" : "SegmentButton"),
            Content = UiIconFactory.CreateInherit(icon, 14),
            Width = 30,
            Padding = new Thickness(0),
            ToolTip = tip
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) =>
        {
            _viewModes[scope] = mode;
            _viewScope = scope;
            refresh();
        };
        return button;
    }

    /// <summary>Переключатель вида «Список / Плитки» одной капсулой.</summary>
    private Border ViewModeSegment(Action refresh, bool includeTable = false)
    {
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        stack.Children.Add(ViewModeButton(ViewDisplayMode.List, refresh));
        stack.Children.Add(ViewModeButton(ViewDisplayMode.Tile, refresh));
        if (includeTable) stack.Children.Add(ViewModeButton(ViewDisplayMode.Table, refresh));
        return new Border { Style = RequireStyle("SegmentHost"), Child = stack };
    }

    private WpfButton ViewButton(string text, bool listView, Action refresh)
    {
        var scope = _viewScope;
        var selected = IsListView(scope) == listView;
        var button = IconButton(listView ? "list" : "grid", () =>
        {
            _viewModes[scope] = listView ? ViewDisplayMode.List : ViewDisplayMode.Tile;
            _viewScope = scope;
            refresh();
        }, text, 32);
        if (selected)
        {
            button.SetResourceReference(BackgroundProperty, "ElevatedBgBrush");
        }
        button.ToolTip = text;
        return button;
    }

    private bool IsRaycastUi => ThemeService.UsesAmbientGlow(_settings.AccentTheme);

    private WpfButton FilterButton(string text, bool selected, Action action)
    {
        // Фильтры и переключатели — сегменты дизайн-системы: выбранный светлый, остальные тихие.
        var button = new WpfButton
        {
            Content = text,
            Style = RequireStyle(selected ? "SegmentButtonActive" : "SegmentButton"),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        System.Windows.Automation.AutomationProperties.SetName(button, selected ? $"{text} (выбрано)" : text);
        button.Click += (_, _) => action();
        return button;
    }

    private Border ToolbarGap(double width = 8)
    {
        return new Border { Width = width, Height = 1, Margin = new Thickness(2, 0, 2, 0) };
    }

    private void ApplyCardView(Border card, double tileWidth = 340)
    {
        var mode = GetViewMode(_viewScope);
        card.Width = mode == ViewDisplayMode.Tile ? tileWidth : double.NaN;
        card.HorizontalAlignment = mode == ViewDisplayMode.Tile
            ? System.Windows.HorizontalAlignment.Left
            : System.Windows.HorizontalAlignment.Stretch;
        card.MinHeight = mode == ViewDisplayMode.Tile ? 200 : 44;
    }

    private Border ListRow(string title, Action action, WpfBrush? marker = null, params UIElement[] actions)
    {
        var row = new Border
        {
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(DesignTokens.RadiusControl),
            Padding = new Thickness(12, 6, 8, 6),
            Margin = new Thickness(0, 1, 0, 1),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            MinHeight = DesignTokens.RowHeight,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        AttachRowHover(row, null);

        var panel = new DockPanel();
        if (actions.Length > 0)
        {
            var actionPanel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            foreach (var item in actions)
            {
                actionPanel.Children.Add(item);
            }
            DockPanel.SetDock(actionPanel, Dock.Right);
            panel.Children.Add(actionPanel);
        }

        if (marker is not null)
        {
            panel.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = marker,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left
            });
        }

        var titleText = Text(title, DesignTokens.FontBody, (WpfBrush)FindResource("TextBrush"), new Thickness(), FontWeights.SemiBold);
        titleText.TextWrapping = TextWrapping.NoWrap;
        titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        titleText.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(titleText);
        row.Child = panel;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsInsideButton(e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
                action();
            }
        };
        return row;
    }

    /// <summary>
    /// Строка списка в стиле Raycast: одна поверхность, радиус 10, подсветка при наведении.
    /// allowTile — в режиме «Плитки» строки встают сеткой фиксированной ширины (только для WrapPanel).
    /// </summary>
    private Border RaycastRowShell(bool allowTile = false)
    {
        // 2.1: строка — прозрачная, подложка только при наведении; группы строк лежат на общей панели.
        var row = new Border
        {
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 8, 8),
            Margin = new Thickness(0, 0, allowTile ? 8 : 0, allowTile && IsTileView(_viewScope) ? 8 : 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = WpfBrushes.Transparent
        };
        if (allowTile && IsTileView(_viewScope))
        {
            row.Width = 360;
            row.SetResourceReference(Border.BackgroundProperty, "CardBrush");
            row.Padding = new Thickness(14, 12, 10, 12);
            row.CornerRadius = new CornerRadius(12);
            AttachRowHover(row, "CardBrush");
            return row;
        }

        AttachRowHover(row, null);
        return row;
    }

    /// <summary>Тихая подсветка строки при наведении (null — прозрачный фон в покое).</summary>
    private void AttachRowHover(Border row, string? normalKey = null)
    {
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        row.MouseLeave += (_, _) =>
        {
            if (normalKey is null) row.Background = WpfBrushes.Transparent;
            else row.SetResourceReference(Border.BackgroundProperty, normalKey);
        };
    }

    private Border ProjectEntityRow(string title, Action open, WpfBrush? marker, Action edit, Action delete)
    {
        var row = ListRow(
            title,
            open,
            marker,
            RowActionButton("edit", "Изменить", edit),
            RowActionButton("delete", "Удалить", delete));
        row.Padding = new Thickness(10, 5, 10, 5);
        row.MinHeight = 34;
        return row;
    }

    private WpfButton RowActionButton(string icon, string tooltip, Action action)
    {
        var button = IconButton(icon, action, tooltip, 26);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Margin = new Thickness(2, 0, 0, 0);
        return button;
    }

    private WpfBrush ImportanceBrush(string importance)
    {
        return importance.Equals("Red", StringComparison.OrdinalIgnoreCase)
            ? (WpfBrush)FindResource("DangerBrush")
            : importance.Equals("Yellow", StringComparison.OrdinalIgnoreCase)
                ? (WpfBrush)FindResource("WarnBrush")
                : (WpfBrush)FindResource("SuccessBrush");
    }

    private static string ImportanceText(string importance)
    {
        return importance.Equals("Red", StringComparison.OrdinalIgnoreCase) ? "Срочно"
            : importance.Equals("Yellow", StringComparison.OrdinalIgnoreCase) ? "Средне"
            : "Не срочно";
    }

    private static string TaskStatusText(TaskItem task)
    {
        if (!string.IsNullOrWhiteSpace(task.Status))
        {
            return task.Status;
        }

        return task.IsDone ? "Архив" : "Новая";
    }


    private ProjectProfile? GetCreationContextProject(bool forceCommon)
    {
        if (!forceCommon && _selectedProject is not null &&
            (_viewScope is "project-detail" or "project-notes"))
        {
            return _selectedProject;
        }

        if (_focusProject is not null)
        {
            return _focusProject;
        }

        return null;
    }

    private bool ShouldUseToastReminder() =>
        !IsVisible || WindowState == WindowState.Minimized || !IsActive;

    private void OnTaskNotificationActivated(TaskNotificationAction action)
    {
        Dispatcher.Invoke(() => HandleTaskNotificationAction(action));
    }

    private void HandleTaskNotificationAction(TaskNotificationAction action)
    {
        if (action.Action == "activate")
        {
            ShowFromTray();
            return;
        }

        if (action.Action.StartsWith("messenger:", StringComparison.Ordinal))
        {
            ShowFromTray();
            ShowMessengers();
            _messengerWebApps?.ActivateApp(action.Action["messenger:".Length..]);
            return;
        }

        var task = _tasks.Tasks.FirstOrDefault(t => t.Id == action.TaskId);
        if (task is null)
        {
            ShowFromTray();
            return;
        }

        switch (action.Action)
        {
            case "start":
                StartTask(task, openEditor: false);
                break;
            case "snooze":
                SnoozeTask(task, TimeSpan.FromMinutes(action.SnoozeMinutes));
                break;
            default:
                ShowFromTray();
                EditTask(task);
                break;
        }
    }

    private void SnoozeTask(TaskItem task, TimeSpan snooze)
    {
        var duration = task.EndAt > task.StartAt
            ? task.EndAt - task.StartAt
            : TimeSpan.FromHours(1);
        task.StartAt = DateTime.Now.Add(snooze);
        task.EndAt = task.StartAt.Add(duration);
        task.ReminderAt = task.StartAt;
        task.LastNotifiedAt = null;
        task.Status = $"Отложено до {task.StartAt:dd.MM.yyyy HH:mm}";
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Задача отложена: {task.Title}");
        TaskNotificationService.ClearReminder(task.Id);
        RefreshTasksView();
    }

    private static bool IsTaskRunning(TaskItem task) =>
        task.Status.Equals("Выполняется", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaskPaused(TaskItem task) =>
        task.Status.Equals("На паузе", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldRemindTask(TaskItem task, DateTime now)
    {
        if (task.IsDone || IsTaskRunning(task) || IsTaskPaused(task)) return false;

        var remindAt = task.ReminderAt ?? task.StartAt;
        if (remindAt > now) return false;

        return task.LastNotifiedAt is null || task.LastNotifiedAt.Value.AddMinutes(1) <= now;
    }


    private StackPanel BaseCardStack(string title)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(title, 16, (WpfBrush)FindResource("TextBrush"), new Thickness(0, 0, 0, 10), FontWeights.SemiBold));
        return stack;
    }

    private StackPanel WithTitle(string title, UIElement content)
    {
        var stack = BaseCardStack(title);
        stack.Children.Add(content);
        return stack;
    }

    private WpfButton ActionButton(string text, Action action, bool primary = true)
    {
        // 2.1: тон кнопки задаёт только стиль дизайн-системы — главная (красная), обычная или опасная.
        var lower = text.ToLowerInvariant();
        var danger = lower.Contains("удал") || lower.Contains("очист");
        var button = new WpfButton
        {
            Content = text,
            Style = RequireStyle(danger ? "DangerButton" : primary ? "PrimaryButton" : "GhostButton"),
            MinWidth = 72,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        button.Click += (_, _) => action();
        return button;
    }

    private WpfButton LinkAction(string text, Action action)
    {
        var button = new WpfButton
        {
            Content = text,
            Style = RequireStyle("SubtleButton"),
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 0, 4, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        button.Click += (_, _) => action();
        return button;
    }

    private WpfButton EditIconButton(Action action)
    {
        var button = IconButton("edit", action, "Редактировать", 30);
        button.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.Margin = new Thickness(0);
        return button;
    }

    private WpfButton IconButton(string iconName, Action action, string tooltip, double size = 32)
    {
        // Кнопка-иконка: подложка только при наведении; иконка 16 px (в мелких кнопках строк — 14 px)
        // и цвета текста кнопки, поэтому при наведении светлеет вместе с ней.
        var button = new WpfButton
        {
            Style = RequireStyle("IconButton"),
            Content = UiIconFactory.CreateInherit(iconName, size >= 30 ? 16 : 14),
            Width = size,
            Height = size,
            MinWidth = size,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            ToolTip = tooltip,
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => action();
        return button;
    }

    private FrameworkElement MakeIcon(string iconName, double size)
    {
        return UiIconFactory.Create(iconName, size);
    }

    private WpfTextBox SearchBox(string hint, Action render) => UiHelpers.CreateSearchBox(hint, render);

    private TextBlock Muted(string text) => Text(text, 13, (WpfBrush)FindResource("MutedBrush"), new Thickness());

    private TextBlock Text(string text, double size, WpfBrush brush, Thickness margin, FontWeight? weight = null)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = brush,
            Margin = margin,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = weight ?? FontWeights.Normal
        };
    }

    private static string Preview(string text, int length)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(пусто)";
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= length ? text : text[..length] + "...";
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is WpfButton)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static string? FindWorkspaceFile(ProjectProfile project)
    {
        if (!string.IsNullOrWhiteSpace(project.WorkspacePath) && File.Exists(project.WorkspacePath))
        {
            return project.WorkspacePath;
        }

        if (!Directory.Exists(project.ProjectFolder))
        {
            return null;
        }

        var direct = Directory.EnumerateFiles(project.ProjectFolder, "*.code-workspace", SearchOption.TopDirectoryOnly)
            .OrderBy(File.GetLastWriteTime)
            .LastOrDefault();
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        return Directory.EnumerateFiles(project.ProjectFolder, "*", SearchOption.TopDirectoryOnly)
            .Where(IsLikelyWorkspaceFile)
            .OrderBy(File.GetLastWriteTime)
            .LastOrDefault();
    }

    private static bool IsLikelyWorkspaceFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 128 * 1024) return false;
            var text = File.ReadAllText(path);
            return text.Contains("\"folders\"", StringComparison.OrdinalIgnoreCase) &&
                   text.Contains("\"settings\"", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

}

