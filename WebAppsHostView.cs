using System.Windows;
using System.Windows.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace DevCockpit;

public static class WebAppDefinitions
{
    public static WebAppDefinition WhatsApp { get; } = new(
        "WhatsApp",
        new Uri("https://web.whatsapp.com/"),
        ["whatsapp.com"],
        MessengerCompactScript.Source);

    public static WebAppDefinition Telegram { get; } = new(
        "Telegram",
        // Закреплена версия K: у неё стабильная разметка колонок (#column-left / #column-center),
        // на которую опирается компактный режим; вход в аккаунт уже сделан в ней.
        new Uri("https://web.telegram.org/k/"),
        ["telegram.org"],
        MessengerCompactScript.Source + "\n" + TelegramUnreadScript.Source);

    public static WebAppDefinition YouTubeMusic { get; } = new(
        "YouTube Music",
        new Uri("https://music.youtube.com/"),
        ["youtube.com", "google.com", "googleusercontent.com"]);

    public static WebAppDefinition TikTok { get; } = new(
        "TikTok",
        new Uri("https://www.tiktok.com/"),
        ["tiktok.com", "tiktokv.com", "ttlivecdn.com", "bytedance.com", "byteoversea.com"]);

    /// <summary>
    /// MangaLib: сам сайт, вход через auth.lib.social, API и картинки на CDN, а также страницы входа
    /// через соцсети (VK, Яндекс, Google, Discord, Telegram, Mail.ru) — иначе OAuth ушёл бы во внешний браузер
    /// и cookie не сохранились бы во встроенном профиле.
    /// </summary>
    public static WebAppDefinition MangaLib { get; } = new(
        "MangaLib",
        new Uri("https://mangalib.me/ru"),
        [
            "mangalib.me", "mangalib.org", "lib.social", "cdnlibs.org", "imglib.info",
            "oauth.vk.com", "id.vk.com", "id.vk.ru", "login.vk.com",
            "oauth.yandex.ru", "passport.yandex.ru", "oauth.yandex.com", "passport.yandex.com",
            "accounts.google.com", "accounts.youtube.com", "discord.com", "oauth.telegram.org", "oauth.mail.ru"
        ],
        MangaReaderKeysScript);

    /// <summary>
    /// Листание в читалке MangaLib с клавиатуры. A/D (и Ф/В в русской раскладке — берём физическую клавишу)
    /// превращаются в ←/→, которые понимает сама читалка. Если сайт стрелку не обработал (вертикальный режим
    /// для манхвы), ←/→ и W/S прокручивают страницу на ~экран. Space/PageUp/PageDown остаются штатными.
    /// В полях ввода (поиск, комментарии) и с Ctrl/Alt ничего не перехватывается.
    /// </summary>
    private const string MangaReaderKeysScript = """
        (() => {
          if (window.__widesReaderKeys) return;
          window.__widesReaderKeys = true;
          const editable = el => !!el && (el.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName));
          const inReader = () => /\/read(\/|$)/.test(location.pathname);
          const scrollPage = dir => {
            const el = document.scrollingElement || document.documentElement;
            el.scrollBy({ top: dir * Math.round(window.innerHeight * 0.85), behavior: 'smooth' });
          };
          window.addEventListener('keydown', e => {
            if (!inReader() || e.ctrlKey || e.altKey || e.metaKey || e.repeat && e.code.startsWith('Key')) return;
            if (editable(e.target) || editable(document.activeElement)) return;
            if (e.code === 'KeyD' || e.code === 'KeyA') {
              const next = e.code === 'KeyD';
              e.preventDefault();
              const key = next ? 'ArrowRight' : 'ArrowLeft';
              (document.activeElement || document.body).dispatchEvent(new KeyboardEvent('keydown', {
                key, code: key, keyCode: next ? 39 : 37, which: next ? 39 : 37, bubbles: true, cancelable: true }));
              return;
            }
            if (e.code === 'KeyS' || e.code === 'KeyW') {
              e.preventDefault();
              scrollPage(e.code === 'KeyS' ? 1 : -1);
            }
          }, true);
          window.addEventListener('keydown', e => {
            if (e.defaultPrevented || !inReader() || e.ctrlKey || e.altKey || e.metaKey) return;
            if (editable(e.target) || editable(document.activeElement)) return;
            if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
              scrollPage(e.key === 'ArrowRight' ? 1 : -1);
            }
          });
        })();
        """;
}

/// <summary>
/// WhatsApp и Telegram во вкладках. Сессии живут в одном WebView2 на сервис — переключение вкладок
/// только меняет видимость, страницы не перезагружаются. Число непрочитанных берётся из заголовка страницы.
/// </summary>
public sealed class MessengerWebAppsView : WpfUserControl, IWebNavigationHost, IWebToolsHost, IDisposable
{
    public const string WhatsAppKey = "WhatsApp";
    public const string TelegramKey = "Telegram";

    private static readonly System.Text.RegularExpressions.Regex UnreadPattern =
        new(@"\((\d{1,4})\)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private readonly WebAppView _whatsApp = new(WebAppDefinitions.WhatsApp, showToolbar: false);
    private readonly WebAppView _telegram = new(WebAppDefinitions.Telegram, showToolbar: false);
    private readonly WpfButton _whatsAppTab;
    private readonly WpfButton _telegramTab;
    private readonly Dictionary<string, (Border Badge, TextBlock Text)> _tabBadges = new();
    private readonly Dictionary<string, int> _unread = new() { [WhatsAppKey] = 0, [TelegramKey] = 0 };
    private WebAppView _activeView;
    private bool _disposed;
    private bool _initializeStarted;
    private readonly bool _hasWhatsApp;
    private readonly bool _hasTelegram;

    /// <param name="whatsApp">2.3.1: выключенный в настройках мессенджер не создаёт браузер и не показывает вкладку.</param>
    public MessengerWebAppsView(bool whatsApp = true, bool telegram = true)
    {
        _hasWhatsApp = whatsApp || !telegram;
        _hasTelegram = telegram;
        _activeView = _hasWhatsApp ? _whatsApp : _telegram;
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch;
        VerticalContentAlignment = System.Windows.VerticalAlignment.Stretch;

        var root = new Grid();
        // Вкладки живут в шапке окна WideS (сегмент рядом с заголовком), а не отдельной полосой над чатом:
        // браузеру достаётся вся высота.
        var tabs = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _whatsAppTab = TabButton(WhatsAppKey, AppHotkeys.Text("messengers.whatsapp"), "message", _whatsApp);
        _telegramTab = TabButton(TelegramKey, AppHotkeys.Text("messengers.telegram"), "telegram", _telegram);
        if (_hasWhatsApp) tabs.Children.Add(_whatsAppTab);
        if (_hasTelegram) tabs.Children.Add(_telegramTab);
        TabStrip = new Border { Child = tabs, VerticalAlignment = VerticalAlignment.Center };
        TabStrip.SetResourceReference(StyleProperty, "SegmentHost");
        // Один мессенджер — переключатель вкладок не нужен.
        if (!(_hasWhatsApp && _hasTelegram)) TabStrip.Visibility = Visibility.Collapsed;

        if (_hasWhatsApp) root.Children.Add(_whatsApp);
        if (_hasTelegram) root.Children.Add(_telegram);
        if (_hasWhatsApp) _telegram.Visibility = Visibility.Collapsed;

        Content = root;
        _whatsApp.NavigationStateChanged += ChildNavigationStateChanged;
        _telegram.NavigationStateChanged += ChildNavigationStateChanged;
        _whatsApp.ZoomPercentChanged += ChildZoomChanged;
        _telegram.ZoomPercentChanged += ChildZoomChanged;
        _whatsApp.DocumentTitleChanged += (_, title) => SetUnread(WhatsAppKey, ParseUnread(title));
        // 3.0.1: Telegram Web не пишет «(N)» в заголовок, как WhatsApp, — число приходит из скрипта по бейджам
        // списка чатов; заголовок остаётся запасным источником (форматы «3 notifications» / «3 уведомления»).
        _telegram.DocumentTitleChanged += (_, title) => SetTelegramTitleCount(ParseTelegramTitle(title));
        _telegram.WebMessageJson += OnTelegramMessage;
        // Новый документ (перезагрузка страницы) — состояние режима передаём заново.
        _whatsApp.DocumentReady += (_, _) => { _compactApplied.Remove(_whatsApp); ApplyCompact(_whatsApp); };
        _telegram.DocumentReady += (_, _) => { _compactApplied.Remove(_telegram); ApplyCompact(_telegram); };
        SizeChanged += (_, _) => ApplyCompact();
        Loaded += MessengerWebAppsView_Loaded;
        UpdateTabs();
    }

    public event EventHandler? NavigationStateChanged;
    public event EventHandler? ZoomPercentChanged;

    private bool _compactEnabled = true;
    private int _compactMaxWidth = 1000;
    private readonly Dictionary<WebAppView, bool> _compactApplied = new();

    /// <summary>Компактный режим для узкого окна (список или чат на всю ширину). Включён по умолчанию.</summary>
    public void SetCompactMode(bool enabled, int maxWidth)
    {
        _compactEnabled = enabled;
        _compactMaxWidth = maxWidth <= 0 ? 1000 : maxWidth;
        _compactApplied.Clear();
        ApplyCompact();
    }

    /// <summary>Узкое ли сейчас окно мессенджеров (ширина области в DIP не больше порога).</summary>
    public bool IsCompactNow => _compactEnabled && ActualWidth >= 200 && ActualWidth <= _compactMaxWidth;

    private void ApplyCompact()
    {
        if (_hasWhatsApp) ApplyCompact(_whatsApp);
        if (_hasTelegram) ApplyCompact(_telegram);
    }

    private void ApplyCompact(WebAppView view)
    {
        if (_disposed) return;
        // Пока вид в фоне (нулевая ширина) — оставляем то, что было (скрипт помнит последнее состояние).
        if (ActualWidth < 200) return;
        var compact = IsCompactNow;
        if (_compactApplied.TryGetValue(view, out var applied) && applied == compact) return;
        _compactApplied[view] = compact;
        _ = view.RunScriptAsync($"window.__wides && window.__wides.setCompact({(compact ? "true" : "false")})");
    }

    /// <summary>Диагностика раскладки мессенджеров: размеры и CSS-свойства элементов страниц, без текста.</summary>
    public async Task<string> DumpGeometryAsync(int simWidth)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var (name, view) in new[] { ("wa", _whatsApp), ("tg", _telegram) })
        {
            var json = await view.RunScriptAsync(
                $"window.__wides && window.__wides.geometry ? window.__wides.geometry({simWidth}) : 'null'");
            sb.Append(name).Append('\t').AppendLine(json ?? "null");
        }

        return sb.ToString();
    }

    /// <summary>Сегмент «WhatsApp | Telegram» для шапки окна.</summary>
    public Border TabStrip { get; }

    /// <summary>Изменилось число непрочитанных: (сервис, было, стало).</summary>
    public event Action<string, int, int>? UnreadChanged;

    public int WhatsAppUnread => _unread[WhatsAppKey];
    public int TelegramUnread => _unread[TelegramKey];
    public int TotalUnread => _unread.Values.Sum();
    public string ActiveApp => ReferenceEquals(_activeView, _telegram) ? TelegramKey : WhatsAppKey;

    public int ZoomPercent
    {
        get => _activeView.ZoomPercent;
        set
        {
            _whatsApp.ZoomPercent = value;
            _telegram.ZoomPercent = value;
        }
    }

    public bool CanGoBack => _activeView.CanGoBack;
    public bool CanGoForward => _activeView.CanGoForward;

    public void GoBack() => _activeView.GoBack();
    public void GoForward() => _activeView.GoForward();
    public void ZoomIn() => _activeView.ZoomIn();
    public void ZoomOut() => _activeView.ZoomOut();
    public void ResetZoom() => _activeView.ResetZoom();
    public void GoHome() => _activeView.GoHome();
    public void Reload() => _activeView.Reload();

    public bool HasApp(string app) => string.Equals(app, TelegramKey, StringComparison.OrdinalIgnoreCase) ? _hasTelegram : _hasWhatsApp;

    public void ActivateApp(string app)
    {
        var telegram = string.Equals(app, TelegramKey, StringComparison.OrdinalIgnoreCase);
        if (telegram ? !_hasTelegram : !_hasWhatsApp) return;
        Activate(telegram ? _telegram : _whatsApp);
    }

    public void ToggleApp()
    {
        if (!(_hasWhatsApp && _hasTelegram)) return;
        Activate(ReferenceEquals(_activeView, _whatsApp) ? _telegram : _whatsApp);
    }

    /// <summary>Запустить оба браузера заранее (фоновая загрузка при старте WideS).</summary>
    public void StartInitialization()
    {
        if (_initializeStarted || _disposed) return;
        _initializeStarted = true;
        if (_hasWhatsApp) _ = InitializeWithoutThrowingAsync(_whatsApp);
        if (_hasTelegram) _ = InitializeWithoutThrowingAsync(_telegram);
    }

    private static readonly System.Text.RegularExpressions.Regex TelegramTitlePattern =
        new(@"^\s*(\d{1,4})\s+\S", System.Text.RegularExpressions.RegexOptions.Compiled);
    private bool _telegramDomReported;
    private int _telegramTitleCount;
    private readonly System.Windows.Threading.DispatcherTimer _telegramTitleZeroTimer = new() { Interval = TimeSpan.FromMilliseconds(2500) };

    /// <summary>Заголовок Telegram: «(3) Telegram», «3 notifications», «3 уведомления»; без числа — 0.</summary>
    public static int ParseTelegramTitle(string? title)
    {
        var paren = ParseUnread(title);
        if (paren > 0) return paren;
        if (string.IsNullOrWhiteSpace(title)) return 0;
        var m = TelegramTitlePattern.Match(title);
        return m.Success && int.TryParse(m.Groups[1].Value, out var count) ? count : 0;
    }

    private void OnTelegramMessage(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("wides", out var kind) || kind.GetString() != "tg-unread" ||
                !root.TryGetProperty("count", out var c) || !c.TryGetInt32(out var count))
            {
                return;
            }

            _telegramDomReported = true;
            _telegramTitleZeroTimer.Stop();
            SetUnread(TelegramKey, Math.Max(0, count));
        }
        catch
        {
            // Чужие сообщения страницы игнорируем.
        }
    }

    private void SetTelegramTitleCount(int count)
    {
        // Пока скрипт присылает счётчик по бейджам, заголовок не используем (он мигает и зависит от фокуса).
        if (_telegramDomReported) return;
        if (count > 0)
        {
            _telegramTitleZeroTimer.Stop();
            _telegramTitleCount = count;
            SetUnread(TelegramKey, count);
            return;
        }

        // Заголовок Telegram раз в секунду возвращается к «Telegram» — ноль принимаем, только если он держится.
        if (_unread[TelegramKey] == 0 || _telegramTitleZeroTimer.IsEnabled) return;
        _telegramTitleZeroTimer.Tick -= TelegramTitleZeroTick;
        _telegramTitleZeroTimer.Tick += TelegramTitleZeroTick;
        _telegramTitleZeroTimer.Start();
    }

    private void TelegramTitleZeroTick(object? sender, EventArgs e)
    {
        _telegramTitleZeroTimer.Stop();
        if (!_telegramDomReported) SetUnread(TelegramKey, 0);
    }

    public static int ParseUnread(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return 0;
        var match = UnreadPattern.Match(title);
        return match.Success && int.TryParse(match.Groups[1].Value, out var count) ? count : 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Loaded -= MessengerWebAppsView_Loaded;
        _whatsApp.NavigationStateChanged -= ChildNavigationStateChanged;
        _telegram.NavigationStateChanged -= ChildNavigationStateChanged;
        _whatsApp.ZoomPercentChanged -= ChildZoomChanged;
        _telegram.ZoomPercentChanged -= ChildZoomChanged;
        _whatsApp.Dispose();
        _telegramTitleZeroTimer.Stop();
        _telegram.WebMessageJson -= OnTelegramMessage;
        _telegram.Dispose();
    }

    private void MessengerWebAppsView_Loaded(object sender, RoutedEventArgs e) => StartInitialization();

    private static async Task InitializeWithoutThrowingAsync(WebAppView view)
    {
        try
        {
            await view.EnsureInitializedAsync();
        }
        catch
        {
            // Each child renders its own initialization error.
        }
    }

    private void SetUnread(string app, int count)
    {
        var old = _unread[app];
        if (old == count) return;
        _unread[app] = count;
        UpdateTabBadge(app);
        UnreadChanged?.Invoke(app, old, count);
    }

    private WpfButton TabButton(string title, string hotkey, string icon, WebAppView view)
    {
        var label = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var glyph = UiIconFactory.CreateInherit(icon, 14);
        glyph.Margin = new Thickness(0, 0, 8, 0);
        label.Children.Add(glyph);
        label.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        var badgeText = new TextBlock
        {
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = System.Windows.Media.Brushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Border
        {
            Child = badgeText,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        badge.SetResourceReference(StyleProperty, "CountBadge");
        label.Children.Add(badge);
        _tabBadges[title] = (badge, badgeText);

        var button = new WpfButton
        {
            Content = label,
            MinWidth = 0,
            Padding = new Thickness(10, 0, 10, 0),
            ToolTip = $"{title} ({hotkey})"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => Activate(view);
        return button;
    }

    private void UpdateTabBadge(string app)
    {
        if (!_tabBadges.TryGetValue(app, out var badge)) return;
        var count = _unread[app];
        badge.Text.Text = count > 99 ? "99+" : count.ToString();
        badge.Badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(
            app == TelegramKey ? _telegramTab : _whatsAppTab,
            count > 0 ? $"{app}, непрочитанных: {count}" : app);
    }

    private void Activate(WebAppView view)
    {
        _activeView = view;
        _compactApplied.Remove(view);
        _whatsApp.Visibility = view == _whatsApp ? Visibility.Visible : Visibility.Collapsed;
        _telegram.Visibility = view == _telegram ? Visibility.Visible : Visibility.Collapsed;
        UpdateTabs();
        NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        view.Focus();
    }

    private void UpdateTabs()
    {
        _whatsAppTab.SetResourceReference(
            StyleProperty,
            _activeView == _whatsApp ? "SegmentButtonActive" : "SegmentButton");
        _telegramTab.SetResourceReference(
            StyleProperty,
            _activeView == _telegram ? "SegmentButtonActive" : "SegmentButton");
    }

    private void ChildZoomChanged(object? sender, EventArgs e)
    {
        if (sender is not WebAppView source)
        {
            return;
        }

        var other = ReferenceEquals(source, _whatsApp) ? _telegram : _whatsApp;
        other.ZoomPercent = source.ZoomPercent;
        ZoomPercentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ChildNavigationStateChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _activeView))
        {
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
