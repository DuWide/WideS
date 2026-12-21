using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DevCockpit;

/// <summary>
/// 2.3.0: круговое меню (Dock), скриншот с пометками, свой сайт манги и включение/выключение разделов.
/// </summary>
public partial class MainWindow
{
    private RadialMenuWindow? _radialMenu;
    private bool _lastMediaPlaying;

    // ---------- Разделы ----------

    /// <summary>Включён ли раздел в «Настройки → Разделы». Рабочие разделы всегда включены.</summary>
    private bool SectionEnabled(string key) => key switch
    {
        "messengers" => _settings.ShowMessengersSection && (_settings.ShowWhatsAppSection || _settings.ShowTelegramSection),
        "whatsapp" => _settings.ShowMessengersSection && _settings.ShowWhatsAppSection,
        "telegram" => _settings.ShowMessengersSection && _settings.ShowTelegramSection,
        "music" => _settings.ShowMusicSection,
        "tiktok" => _settings.ShowTikTokSection,
        "manga" => _settings.ShowMangaSection,
        "media" => _settings.ShowMediaShelfSection,
        _ => true
    };

    /// <summary>Выключенный раздел сразу пропадает из меню и Dock, его браузер закрывается (не грузится и не ест память).</summary>
    private void SetSectionEnabled(string key, bool enabled)
    {
        switch (key)
        {
            case "messengers": _settings.ShowMessengersSection = enabled; break;
            case "whatsapp":
                _settings.ShowWhatsAppSection = enabled;
                if (enabled) _settings.ShowMessengersSection = true;
                break;
            case "telegram":
                _settings.ShowTelegramSection = enabled;
                if (enabled) _settings.ShowMessengersSection = true;
                break;
            case "music": _settings.ShowMusicSection = enabled; break;
            case "tiktok": _settings.ShowTikTokSection = enabled; break;
            case "manga": _settings.ShowMangaSection = enabled; break;
            case "media": _settings.ShowMediaShelfSection = enabled; break;
        }

        SaveSettingsQuietly("разделы");
        if (key is "whatsapp" or "telegram")
        {
            // Состав вкладок мессенджеров изменился — пересоздаём раздел (браузер выключенного не создаётся).
            if (ContentHost.Content == _messengerWebApps && !SectionEnabled("messengers")) ActivateView("hub");
            var wasOpen = _messengerWebApps is not null && ContentHost.Content == _messengerWebApps;
            DisposeSectionWebApp("messengers");
            if (SectionEnabled("messengers"))
            {
                if (wasOpen) ShowMessengers();
                else ScheduleMessengerPreload();
            }
        }
        else if (!enabled) DisposeSectionWebApp(key);
        else if (key == "messengers") ScheduleMessengerPreload();
        BuildNavGrouped();
        RefreshQuickAccess();
    }

    private void DisposeSectionWebApp(string key)
    {
        switch (key)
        {
            case "messengers" when _messengerWebApps is not null:
            {
                var view = _messengerWebApps;
                _messengerWebApps = null;
                if (ContentHost.Content == view) ContentHost.Content = null;
                WebPreloadHost.Children.Remove(view);
                view.NavigationStateChanged -= WebNavigationStateChanged;
                view.ZoomPercentChanged -= WebZoomChanged;
                view.UnreadChanged -= MessengerUnreadChanged;
                view.Dispose();
                UpdateUnreadIndicators();
                break;
            }
            case "music" when _musicWebApp is not null:
                if (ContentHost.Content == _musicWebApp) ContentHost.Content = null;
                _musicWebApp.NavigationStateChanged -= WebNavigationStateChanged;
                _musicWebApp.ZoomPercentChanged -= WebZoomChanged;
                _musicWebApp.Dispose();
                _musicWebApp = null;
                break;
            case "tiktok" when _tikTokWebApp is not null:
                if (ContentHost.Content == _tikTokWebApp) ContentHost.Content = null;
                _tikTokWebApp.NavigationStateChanged -= WebNavigationStateChanged;
                _tikTokWebApp.ZoomPercentChanged -= WebZoomChanged;
                _tikTokWebApp.Dispose();
                _tikTokWebApp = null;
                break;
            case "manga":
                DisposeMangaWebApp();
                break;
        }
    }

    private void DisposeMangaWebApp()
    {
        if (_mangaWebApp is null) return;
        FlushMangaLastUrl();
        if (ContentHost.Content == _mangaWebApp) ContentHost.Content = null;
        _mangaWebApp.NavigationStateChanged -= WebNavigationStateChanged;
        _mangaWebApp.ZoomPercentChanged -= MangaZoomChanged;
        _mangaWebApp.PageUrlChanged -= MangaPageUrlChanged;
        _mangaWebApp.ReaderModeToggleRequested -= MangaReaderModeToggleRequested;
        _mangaWebApp.FullScreenElementChanged -= MangaFullScreenElementChanged;
        _mangaWebApp.Dispose();
        _mangaWebApp = null;
    }

    // ---------- Манга: свой сайт ----------

    private const string DefaultMangaUrl = "https://mangalib.me/ru";

    private Uri MangaHomeUri() =>
        Uri.TryCreate(_settings.MangaSiteUrl?.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : new Uri(DefaultMangaUrl);

    private static bool IsMangaLibHost(string host) =>
        host.Equals("mangalib.me", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".mangalib.me", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("mangalib.org", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".mangalib.org", StringComparison.OrdinalIgnoreCase);

    /// <summary>Основной домен сайта: «www.readmanga.live» → «readmanga.live» (поддомены тоже пускаем внутрь).</summary>
    private static string SiteDomain(string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 2 && parts[0].Equals("www", StringComparison.OrdinalIgnoreCase) ? string.Join('.', parts.Skip(1)) : host;
    }

    /// <summary>
    /// MangaLib — прежнее определение (вход через lib.social, CDN картинок). Любой другой сайт открывается
    /// как есть: его домен и поддомены — внутри WideS, остальные ссылки — во внешнем браузере. Листание A/D
    /// работает на страницах, где в адресе есть /read/.
    /// </summary>
    private WebAppDefinition MangaDefinition()
    {
        var home = MangaHomeUri();
        if (IsMangaLibHost(home.Host))
        {
            return WebAppDefinitions.MangaLib with { HomeUri = home };
        }

        var domain = SiteDomain(home.Host);
        string[] login =
        [
            "oauth.vk.com", "id.vk.com", "id.vk.ru", "login.vk.com", "oauth.yandex.ru", "passport.yandex.ru",
            "accounts.google.com", "accounts.youtube.com", "discord.com", "oauth.telegram.org", "oauth.mail.ru"
        ];
        return WebAppDefinitions.MangaLib with { Title = domain, HomeUri = home, AllowedDomains = [domain, .. login] };
    }

    private bool IsRememberableMangaPage(Uri uri)
    {
        if (uri.AbsolutePath.Contains("/auth", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.Contains("/login", StringComparison.OrdinalIgnoreCase)) return false;
        var home = MangaHomeUri();
        if (IsMangaLibHost(home.Host)) return uri.Scheme == Uri.UriSchemeHttps && IsMangaLibHost(uri.Host);
        var domain = SiteDomain(home.Host);
        return uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    private void SetMangaSite(string value)
    {
        var text = value.Trim();
        if (text.Length > 0 && !text.Contains("://")) text = "https://" + text;
        if (text.Length == 0) text = DefaultMangaUrl;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || !uri.Host.Contains('.'))
        {
            AddLog("ERR", "Адрес сайта манги не похож на ссылку: " + value);
            return;
        }

        if (string.Equals(uri.AbsoluteUri, MangaHomeUri().AbsoluteUri, StringComparison.OrdinalIgnoreCase)) return;
        var sameSite = SiteDomain(uri.Host).Equals(SiteDomain(MangaHomeUri().Host), StringComparison.OrdinalIgnoreCase);
        _settings.MangaSiteUrl = uri.AbsoluteUri;
        if (!sameSite) _settings.MangaLibLastUrl = "";
        SaveSettingsQuietly("сайт манги");
        DisposeMangaWebApp();
    }

    // ---------- Dock: круговое меню ----------

    private bool UseRadialDock => !_settings.DockStyle.Equals("Bar", StringComparison.OrdinalIgnoreCase);

    private void ToggleRadialMenu() => OpenRadialMenu(hold: false, toggle: true);

    private void OpenRadialMenu(bool hold, bool toggle)
    {
        _radialMenu ??= new RadialMenuWindow();
        if (_radialMenu.IsShown)
        {
            if (toggle) _radialMenu.HideMenu();
            return;
        }

        _dockWindow?.HideDock();
        _clipboardWindow?.HideWindow();
        _radialMenu.Configure(BuildRadialActions(), DockConnections(), Connect, ShowConnectionPassword);
        _radialMenu.ShowAtCursor(hold);
        if (_dockTrigger is not null) _dockTrigger.WatchOutsideClicks = true;
        _radialMenu.IsVisibleChanged -= RadialMenuVisibleChanged;
        _radialMenu.IsVisibleChanged += RadialMenuVisibleChanged;
        _ = RefreshRadialMediaStateAsync();
    }

    private void RadialMenuVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_dockTrigger is not null && e.NewValue is false) _dockTrigger.WatchOutsideClicks = false;
    }

    /// <summary>
    /// Состав колеса (порядок задаётся в конце метода): Подключения, Проекты, Музыка, WhatsApp, Telegram, Буфер обмена, Скриншот — первая страница
    /// (2.4.1: самые нужные первыми), дальше Задача, Заметка, Манга. Выключенные в «Настройки → Разделы»
    /// пропадают сразу.
    /// </summary>
    private List<RadialAction> BuildRadialActions()
    {
        var dockCount = _connections.Connections.Count(c => c.ShowInDock);
        var actions = new List<RadialAction>
        {
            new("connections", "Подключения", "server", () => OpenSectionFromDock("connections"),
                dockCount > 0 ? $"{dockCount} в Dock · наведите — кольцо" : "отметьте серверы галочкой «В Dock»",
                AltRun: () => OpenSectionFromDock("connections")),
            new("hub", "Личный Хаб", "home", () => OpenSectionFromDock("hub"), "часы, плеер, манга, инбокс",
                AltRun: () => OpenSectionFromDock("inbox"))
        };

        // 2.3.3: Задача и Заметка — щелчок создаёт новую, правый щелчок открывает раздел.
        // Во внешнем кольце: активные (не выполненные) задачи и важные заметки.
        var taskRays = _tasks.Tasks
            .Where(t => !t.IsDone)
            .OrderByDescending(t => IsTaskRunning(t) || IsTaskPaused(t))
            .ThenBy(t => t.StartAt)
            .Select(t => new RadialRay(string.IsNullOrWhiteSpace(t.Title) ? "(без названия)" : t.Title, () => OpenTaskFromDock(t),
                () => OpenSectionFromDock("tasks"), "task", IsTaskRunning(t), Hint: "Enter — открыть задачу"))
            .ToList();
        actions.Add(new("task", "Задача", "task", () => AddTask(forceCommon: true), "щелчок — новая · ПКМ — раздел",
            AltRun: () => OpenSectionFromDock("tasks"), Rays: taskRays, RaysHint: "щелчок по дольке — новая"));
        var noteRays = _notes.Notes
            .Where(n => n.IsImportant)
            .OrderByDescending(n => n.UpdatedAt)
            .Select(n => new RadialRay(n.ToString(), () => OpenNoteFromDock(n), () => OpenSectionFromDock("notes"), "note",
                Hint: "Enter — открыть заметку"))
            .ToList();
        actions.Add(new("note", "Заметка", "note", () => AddNote(forceCommon: true), "щелчок — новая · ПКМ — раздел",
            AltRun: () => OpenSectionFromDock("notes"), Rays: noteRays, RaysHint: "щелчок по дольке — новая"));
        if (SectionEnabled("whatsapp"))
        {
            var unread = _messengerWebApps?.WhatsAppUnread ?? 0;
            actions.Add(new("whatsapp", "WhatsApp", "whatsapp", () => OpenMessengerFromDock(MessengerWebAppsView.WhatsAppKey),
                unread > 0 ? $"непрочитанных: {unread}" : null, unread));
        }

        if (SectionEnabled("telegram"))
        {
            var unread = _messengerWebApps?.TelegramUnread ?? 0;
            actions.Add(new("telegram", "Telegram", "telegram", () => OpenMessengerFromDock(MessengerWebAppsView.TelegramKey),
                unread > 0 ? $"непрочитанных: {unread}" : null, unread));
        }

        actions.Add(new("screenshot", "Скриншот", "crop", StartScreenshot, "стрелки, рамки, текст"));
        if (_settings.ClipboardHistoryEnabled)
        {
            actions.Add(new("clipboard", "Буфер обмена", "clipboard", ShowClipboardHistory, $"история · {_clipboardHistory?.Items.Count ?? 0}"));
        }

        if (SectionEnabled("music"))
        {
            actions.Add(new("music", "Музыка", _lastMediaPlaying ? "pause" : "music", () => { ShowFromTray(); ActivateView("music"); },
                "правый щелчок — играть / пауза", AltRun: () => _ = ToggleMediaFromDockAsync()));
        }

        if (SectionEnabled("manga"))
        {
            actions.Add(new("manga", "Манга", "manga", () => { ShowFromTray(); ActivateView("manga"); }, SiteDomain(MangaHomeUri().Host)));
        }

        // 2.4.1: первая страница — Подключения, Проекты, Музыка, WhatsApp, Telegram, Буфер обмена, Скриншот;
        // Задача, Заметка и Манга — на второй через «Ещё». Выключенные разделы просто пропускаются.
        if (SectionEnabled("media"))
        {
            actions.Add(new("media", "Полка", "manga", () => OpenSectionFromDock("media"), "медиа и хотелки"));
        }

        string[] order = ["connections", "hub", "music", "whatsapp", "telegram", "clipboard", "screenshot", "task", "note", "manga", "media"];
        return actions.OrderBy(a => Array.IndexOf(order, a.Key) is var i and >= 0 ? i : order.Length).ToList();
    }

    private void OpenSectionFromDock(string key)
    {
        ShowFromTray();
        ActivateView(key);
    }

    private void OpenProjectFromDock(ProjectProfile project)
    {
        ShowFromTray();
        if (_projects.Projects.Contains(project)) ShowProjectDetail(project);
        else ActivateView("projects");
    }

    private void OpenTaskFromDock(TaskItem task)
    {
        if (_tasks.Tasks.Contains(task)) EditTask(task);
        else OpenSectionFromDock("tasks");
    }

    private void OpenNoteFromDock(NoteItem note)
    {
        if (_notes.Notes.Contains(note)) ViewNote(note);
        else OpenSectionFromDock("notes");
    }

    private void OpenMessengerFromDock(string app)
    {
        ShowFromTray();
        ActivateView("messengers");
        _messengerWebApps?.ActivateApp(app);
        ClearMessengerToastForActive();
    }

    // ---------- 2.3.1: Dock одной кнопкой ----------

    private DockTrigger? _dockTrigger;

    private string DockTriggerValue => _settings.DockTrigger ?? DevCockpit.DockTrigger.DefaultTrigger;

    private void InitDockTrigger()
    {
        try
        {
            _dockTrigger ??= new DockTrigger(Dispatcher);
            _dockTrigger.Pressed -= DockTriggerPressed;
            _dockTrigger.Released -= DockTriggerReleased;
            _dockTrigger.MouseDownAnywhere -= DockMouseDownAnywhere;
            _dockTrigger.Pressed += DockTriggerPressed;
            _dockTrigger.Released += DockTriggerReleased;
            _dockTrigger.MouseDownAnywhere += DockMouseDownAnywhere;
            _dockTrigger.SetTrigger(DockTriggerValue);
        }
        catch (Exception ex)
        {
            AddLog("ERR", "Кнопка вызова Dock не подключилась: " + ex.Message);
        }
    }

    private void DockTriggerPressed()
    {
        if (ScreenshotService.IsActive) return;
        if (!UseRadialDock)
        {
            ToggleDock();
            return;
        }

        if (_radialMenu is { IsShown: true })
        {
            _radialMenu.HideMenu(); // повторное нажатие закрывает открытое кольцо
            return;
        }

        OpenRadialMenu(hold: true, toggle: false);
    }

    private void DockTriggerReleased() => _radialMenu?.TriggerReleased();

    private void DockMouseDownAnywhere(int x, int y) => _radialMenu?.MouseDownAt(x, y);

    private void SetDockTrigger(string value)
    {
        _settings.DockTrigger = value;
        SaveSettingsQuietly("кнопка Dock");
        _dockTrigger?.SetTrigger(value);
        AddLog("OK", "Dock: " + DevCockpit.DockTrigger.Pretty(value));
    }

    private void CaptureDockTrigger()
    {
        if (_dockTrigger is null) InitDockTrigger();
        if (_dockTrigger is null) return;
        var dialog = new Window
        {
            Owner = this,
            Title = "Кнопка Dock",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var stack = new StackPanel();
        var title = new TextBlock { Text = "Нажмите кнопку для Dock", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var hint = new TextBlock
        {
            Text = "Боковая кнопка мыши («Назад» / «Вперёд») или одна клавиша: F1–F24, Pause, ScrollLock, Insert, CapsLock, PrintScreen, правый Ctrl или Alt. " +
                   "Её обычное действие перестанет работать, пока она назначена. Esc — отмена.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        stack.Children.Add(title);
        stack.Children.Add(hint);
        var card = new Border { Child = stack, Padding = new Thickness(20), Margin = new Thickness(12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceSolidBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
        dialog.Content = card;
        string? result = null;
        _dockTrigger.BeginCapture(value =>
        {
            result = value;
            if (dialog.IsVisible) dialog.Close();
        });
        dialog.MouseRightButtonUp += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => _dockTrigger.CancelCapture();
        dialog.ShowDialog();
        if (result is null) return;
        if (result == DevCockpit.DockTrigger.FromVk(0x01) || result == DevCockpit.DockTrigger.FromVk(0x02)) return;
        SetDockTrigger(result);
        ShowSettings();
    }

    /// <summary>Строка настройки «Кнопка Dock» — и в «Горячих клавишах», и в «Dock и скриншот».</summary>
    private FrameworkElement DockTriggerRow()
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var chip = HotkeyChip(DevCockpit.DockTrigger.Pretty(DockTriggerValue));
        chip.MinWidth = 96;
        chip.Cursor = System.Windows.Input.Cursors.Hand;
        chip.ToolTip = "Щёлкните и нажмите нужную кнопку";
        chip.MouseLeftButtonUp += (_, _) => CaptureDockTrigger();
        panel.Children.Add(chip);
        var record = IconButton("edit", CaptureDockTrigger, "Назначить кнопку", 28);
        record.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(record);
        var mouse1 = SecondaryAction("«Назад»", null, () => { SetDockTrigger("XButton1"); ShowSettings(); }, "Боковая кнопка мыши «Назад» (по умолчанию)");
        mouse1.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(mouse1);
        var mouse2 = SecondaryAction("«Вперёд»", null, () => { SetDockTrigger("XButton2"); ShowSettings(); }, "Боковая кнопка мыши «Вперёд»");
        mouse2.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(mouse2);
        var off = IconButton("close", () => { SetDockTrigger(""); ShowSettings(); }, "Отключить кнопку Dock", 28);
        panel.Children.Add(off);
        return SettingRow("Dock одной кнопкой",
            "Держите — кольцо открыто, отпустите над иконкой — откроется. Короткое нажатие оставляет кольцо до щелчка или Esc", panel, stacked: true);
    }

    // ---------- 2.3.1: буфер обмена ----------

    private ClipboardHistoryService? _clipboardHistory;
    private ClipboardHistoryWindow? _clipboardWindow;

    private void InitClipboardHistory()
    {
        if (!_settings.ClipboardHistoryEnabled || _clipboardHistory is not null) return;
        try
        {
            _clipboardHistory = new ClipboardHistoryService(Path.Combine(AppPaths.DataDirectory, "clipboard-history.dat"), _settings.ClipboardHistorySave);
            _clipboardHistory.Changed += () =>
            {
                var latest = _clipboardHistory?.Items.FirstOrDefault();
                if (latest is not null && _dynamicIsland is { IsVisible: true })
                {
                    var label = !string.IsNullOrWhiteSpace(latest.Text) ? latest.Text : "Изображение";
                    Dispatcher.BeginInvoke(() => _dynamicIsland?.ShowClipboardToast(label));
                }
            };
        }
        catch (Exception ex)
        {
            AddLog("ERR", "История буфера обмена не запустилась: " + ex.Message);
        }
    }

    private void SetClipboardHistoryEnabled(bool enabled)
    {
        _settings.ClipboardHistoryEnabled = enabled;
        SaveSettingsQuietly("история буфера");
        if (enabled)
        {
            InitClipboardHistory();
            return;
        }

        _clipboardWindow?.Close();
        _clipboardWindow = null;
        _clipboardHistory?.Dispose();
        _clipboardHistory = null;
    }

    private void SetClipboardHistorySave(bool save)
    {
        _settings.ClipboardHistorySave = save;
        SaveSettingsQuietly("сохранение буфера");
        if (_clipboardHistory is not null) _clipboardHistory.Persist = save;
        else if (!save)
        {
            try
            {
                var file = Path.Combine(AppPaths.DataDirectory, "clipboard-history.dat");
                if (File.Exists(file)) File.Delete(file);
            }
            catch
            {
            }
        }
    }

    private void ShowClipboardHistory()
    {
        InitClipboardHistory();
        if (_clipboardHistory is null) return;
        _clipboardWindow ??= new ClipboardHistoryWindow(_clipboardHistory);
        _clipboardWindow.ShowAtCursor();
    }

    private void DisposeDock231()
    {
        _dockTrigger?.Dispose();
        _dockTrigger = null;
        _clipboardWindow?.Close();
        _clipboardHistory?.Dispose();
        _radialMenu?.Close();
    }

    private async Task RefreshRadialMediaStateAsync()
    {
        try
        {
            var snap = await _mediaService.GetSnapshotAsync();
            if (snap.IsPlaying == _lastMediaPlaying) return;
            _lastMediaPlaying = snap.IsPlaying;
            if (_radialMenu is { IsShown: true }) _radialMenu.Configure(BuildRadialActions(), DockConnections(), Connect, ShowConnectionPassword);
        }
        catch
        {
        }
    }

    private async Task ToggleMediaFromDockAsync()
    {
        try
        {
            await _mediaService.TogglePlayPauseAsync();
            await Task.Delay(300);
            await UpdateNowPlaying();
        }
        catch
        {
        }
    }

    // ---------- Скриншот ----------

    private void StartScreenshot()
    {
        if (ScreenshotService.IsActive) return;
        _radialMenu?.HideMenu();
        // Даём меню и Dock исчезнуть с экрана, чтобы не попасть в снимок.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ScreenshotService.Start(ScreenshotFolder, RememberScreenshotFolder, message => AddLog("OK", message));
        };
        timer.Start();
    }

    private string ScreenshotFolder() =>
        string.IsNullOrWhiteSpace(_settings.ScreenshotFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "WideS")
            : _settings.ScreenshotFolder;

    private void RememberScreenshotFolder(string folder)
    {
        if (string.Equals(folder, _settings.ScreenshotFolder, StringComparison.OrdinalIgnoreCase)) return;
        _settings.ScreenshotFolder = folder;
        SaveSettingsQuietly("папка скриншотов");
    }
}
