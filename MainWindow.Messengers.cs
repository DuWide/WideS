using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace DevCockpit;

/// <summary>
/// Мессенджеры: фоновая загрузка при старте, счётчики непрочитанных (меню, вкладки, панель задач, трей)
/// и уведомления Windows о новых сообщениях, пока раздел не на экране.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, DateTime> _lastMessengerToast = new();
    private Drawing.Icon? _trayBaseIcon;
    private Drawing.Icon? _trayBadgeIcon;
    private int _lastIndicatorTotal = -1;

    private MessengerWebAppsView EnsureMessengerView()
    {
        if (_messengerWebApps is null)
        {
            _messengerWebApps = new MessengerWebAppsView(SectionEnabled("whatsapp"), SectionEnabled("telegram"));
            _messengerWebApps.NavigationStateChanged += WebNavigationStateChanged;
            _messengerWebApps.ZoomPercentChanged += WebZoomChanged;
            _messengerWebApps.UnreadChanged += MessengerUnreadChanged;
            _messengerWebApps.ZoomPercent = _settings.WebAppZoomPercent;
            _messengerWebApps.SetCompactMode(_settings.MessengerPhoneLayout, _settings.MessengerCompactWidth);
        }

        return _messengerWebApps;
    }

    /// <summary>Через несколько секунд после запуска загружаем WhatsApp и Telegram в фоне — для счётчиков и уведомлений.</summary>
    private void ScheduleMessengerPreload()
    {
        if (!_settings.PreloadMessengers || !SectionEnabled("messengers"))
        {
            return;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_messengerWebApps is not null || !SectionEnabled("messengers"))
            {
                return;
            }

            var view = EnsureMessengerView();
            if (view.Parent is null && ContentHost.Content != view)
            {
                WebPreloadHost.Children.Add(view);
            }

            view.StartInitialization();
        };
        timer.Start();
    }

    private void MessengerUnreadChanged(string app, int oldCount, int newCount)
    {
        UpdateUnreadIndicators();
        if (newCount <= oldCount)
        {
            if (newCount == 0) TaskNotificationService.ClearMessengerUnread(app);
            return;
        }

        var onScreen = IsVisible && IsActive && WindowState != WindowState.Minimized &&
                       _currentViewKey == "messengers" && _messengerWebApps?.ActiveApp == app;
        if (onScreen || !_settings.MessengerNotifications)
        {
            return;
        }

        // Не чаще раза в 15 секунд на сервис: заголовок страницы может мигать.
        if (_lastMessengerToast.TryGetValue(app, out var last) && DateTime.Now - last < TimeSpan.FromSeconds(15))
        {
            return;
        }

        _lastMessengerToast[app] = DateTime.Now;
        TaskNotificationService.ShowMessengerUnread(app, newCount);
    }

    private void ClearMessengerToastForActive()
    {
        if (_messengerWebApps is not null)
        {
            TaskNotificationService.ClearMessengerUnread(_messengerWebApps.ActiveApp);
        }
    }

    /// <summary>Счётчик в боковом меню, на значке панели задач (Overlay) и в трее.</summary>
    private void UpdateUnreadIndicators()
    {
        if (_dynamicIsland is { IsVisible: true })
        {
            _dynamicIsland.UpdateUnread(_messengerWebApps?.WhatsAppUnread ?? 0, _messengerWebApps?.TelegramUnread ?? 0);
        }
        var whatsApp = _messengerWebApps?.WhatsAppUnread ?? 0;
        var telegram = _messengerWebApps?.TelegramUnread ?? 0;
        var total = whatsApp + telegram;

        if (_navBadges.TryGetValue("messengers", out var badge))
        {
            badge.Text.Text = total > 99 ? "99+" : total.ToString();
            badge.Badge.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_sideNavButtons.TryGetValue("messengers", out var navButton))
            {
                navButton.ToolTip = total > 0
                    ? $"Мессенджеры  ·  Ctrl+5 — непрочитанных: WhatsApp {whatsApp}, Telegram {telegram}"
                    : "Мессенджеры  ·  Ctrl+5";
            }
        }

        if (total == _lastIndicatorTotal)
        {
            return;
        }

        _lastIndicatorTotal = total;
        try
        {
            TaskbarInfo.Overlay = total > 0 ? CreateOverlayBadge(total) : null;
            TaskbarInfo.Description = total > 0 ? $"WideS — непрочитанных: {total}" : "WideS";
        }
        catch
        {
            // Значок панели задач недоступен (например, в RDP без оболочки) — не критично.
        }

        UpdateTrayBadge(total, whatsApp, telegram);
    }

    private static ImageSource CreateOverlayBadge(int count)
    {
        const int size = 32;
        var text = count > 99 ? "99+" : count.ToString();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawEllipse(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE1, 0x1D, 0x2E)),
                new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 2), new System.Windows.Point(size / 2.0, size / 2.0), size / 2.0 - 1, size / 2.0 - 1);
            var formatted = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                text.Length >= 3 ? 11 : text.Length == 2 ? 15 : 19, System.Windows.Media.Brushes.White, 1.0);
            dc.DrawText(formatted, new System.Windows.Point((size - formatted.Width) / 2, (size - formatted.Height) / 2));
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void UpdateTrayBadge(int total, int whatsApp, int telegram)
    {
        if (_trayIcon is null)
        {
            return;
        }

        _trayBaseIcon ??= _trayIcon.Icon;
        var text = total > 0 ? $"WideS — WhatsApp: {whatsApp}, Telegram: {telegram}" : "WideS";
        _trayIcon.Text = text.Length > 63 ? text[..63] : text;

        var previous = _trayBadgeIcon;
        if (total <= 0 || _trayBaseIcon is null)
        {
            _trayIcon.Icon = _trayBaseIcon;
            _trayBadgeIcon = null;
        }
        else
        {
            _trayBadgeIcon = DrawTrayBadge(_trayBaseIcon);
            _trayIcon.Icon = _trayBadgeIcon ?? _trayBaseIcon;
        }

        if (previous is not null)
        {
            DestroyIcon(previous.Handle);
            previous.Dispose();
        }
    }

    /// <summary>Красная точка в углу значка трея — есть непрочитанные.</summary>
    private static Drawing.Icon? DrawTrayBadge(Drawing.Icon baseIcon)
    {
        try
        {
            using var bitmap = new Drawing.Bitmap(32, 32);
            using (var g = Drawing.Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawIcon(new Drawing.Icon(baseIcon, 32, 32), new Drawing.Rectangle(0, 0, 32, 32));
                using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xE1, 0x1D, 0x2E));
                using var ring = new Drawing.Pen(Drawing.Color.White, 2);
                g.FillEllipse(fill, 17, 1, 14, 14);
                g.DrawEllipse(ring, 17, 1, 14, 14);
            }

            return Drawing.Icon.FromHandle(bitmap.GetHicon());
        }
        catch
        {
            return null;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
