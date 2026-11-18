using System.Windows;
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
        "messengers" => _settings.ShowMessengersSection,
        "music" => _settings.ShowMusicSection,
        "tiktok" => _settings.ShowTikTokSection,
        "manga" => _settings.ShowMangaSection,
        _ => true
    };

    /// <summary>Выключенный раздел сразу пропадает из меню и Dock, его браузер закрывается (не грузится и не ест память).</summary>
    private void SetSectionEnabled(string key, bool enabled)
    {
        switch (key)
        {
            case "messengers": _settings.ShowMessengersSection = enabled; break;
            case "music": _settings.ShowMusicSection = enabled; break;
            case "tiktok": _settings.ShowTikTokSection = enabled; break;
            case "manga": _settings.ShowMangaSection = enabled; break;
        }

        SaveSettingsQuietly("разделы");
        if (!enabled) DisposeSectionWebApp(key);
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

    private void ToggleRadialMenu()
    {
        _radialMenu ??= new RadialMenuWindow();
        if (_radialMenu.IsShown)
        {
            _radialMenu.HideMenu();
            return;
        }

        _dockWindow?.HideDock();
        _radialMenu.Configure(BuildRadialActions(), RankedConnections(), Connect, ShowConnectionPassword);
        _radialMenu.ShowAtCursor();
        _ = RefreshRadialMediaStateAsync();
    }

    private List<RadialAction> BuildRadialActions()
    {
        var actions = new List<RadialAction>
        {
            new("connections", "Серверы", "server", () => { }, "лучи · или печатайте")
        };

        var last = _connections.Connections.Where(c => c.LastConnectedAt is not null).MaxBy(c => c.LastConnectedAt);
        if (last is not null)
        {
            actions.Add(new("last", last.Name, "reload", () => Connect(last), "последнее подключение"));
        }

        actions.Add(new("screenshot", "Скриншот", "crop", StartScreenshot, AppHotkeys.Text("global.screenshot")));
        actions.Add(new("task", "Задача", "task", () => AddTask(forceCommon: true), AppHotkeys.Text("global.task")));
        actions.Add(new("note", "Заметка", "note", () => AddNote(forceCommon: true), AppHotkeys.Text("global.note")));
        if (SectionEnabled("messengers"))
        {
            var unread = _messengerWebApps?.TotalUnread ?? 0;
            actions.Add(new("messengers", "Чаты", "messengers", () => { ShowFromTray(); ShowMessengers(); },
                unread > 0 ? $"непрочитанных: {unread}" : "WhatsApp и Telegram", unread));
        }

        if (SectionEnabled("music") && WorkModeService.ShowMedia(_settings.WorkMode))
        {
            actions.Add(new("media", _lastMediaPlaying ? "Пауза" : "Музыка", _lastMediaPlaying ? "pause" : "play",
                () => _ = ToggleMediaFromDockAsync(), "играть / пауза"));
        }

        actions.Add(new("open", "WideS", "open", ShowFromTray, "открыть окно"));
        return actions;
    }

    private async Task RefreshRadialMediaStateAsync()
    {
        try
        {
            var snap = await _mediaService.GetSnapshotAsync();
            if (snap.IsPlaying == _lastMediaPlaying) return;
            _lastMediaPlaying = snap.IsPlaying;
            if (_radialMenu is { IsShown: true }) _radialMenu.Configure(BuildRadialActions(), RankedConnections(), Connect, ShowConnectionPassword);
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
