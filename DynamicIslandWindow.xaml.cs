using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfColor = System.Windows.Media.Color;

namespace DevCockpit;

/// <summary>Снимок активной задачи для Dynamic Island.</summary>
public sealed record IslandTaskInfo(Guid Id, string Title, TimeSpan Elapsed, bool Paused);

/// <summary>Что остров может принять в Инбокс.</summary>
public enum IslandDropKind { None, Text, Files, Image }

/// <summary>
/// 3.0.2: стеклянный Dynamic Island сверху по центру экрана.
/// Мини-плеер, быстрый таймер, непрочитанные WhatsApp/Telegram, активная задача,
/// скриншот и сохранение в Инбокс (кнопкой из буфера или перетаскиванием).
/// Не перехватывает фокус (WS_EX_NOACTIVATE).
/// </summary>
public partial class DynamicIslandWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    private const double CompactWidth = 268;
    private const double CompactHeight = 38;
    private const double ExpandedWidth = 470;
    private const double ExpandedBaseHeight = 104;   // плеер + нижняя строка
    private const double MiddleRowHeight = 44;       // строка задачи / чипов мессенджеров

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly Action _onPrev;
    private readonly Action _onPlayPause;
    private readonly Action _onNext;
    private readonly Action _onOpenMain;

    /// <summary>Открыть мессенджер: "whatsapp" / "telegram".</summary>
    public event Action<string>? OpenMessengerRequested;
    public event Action? OpenTasksRequested;
    /// <summary>Пауза активной задачи (или продолжить, если на паузе).</summary>
    public event Action<Guid>? ToggleTaskPauseRequested;
    public event Action<Guid>? CompleteTaskRequested;
    public event Action? ScreenshotRequested;
    /// <summary>Сохранить буфер обмена в Инбокс. Возвращает текст для тоста.</summary>
    public event Func<string>? SaveClipboardToInboxRequested;
    /// <summary>Сохранить перетащенное в Инбокс. Возвращает текст для тоста.</summary>
    public event Func<System.Windows.IDataObject, string>? DropToInboxRequested;

    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // Небольшая задержка перед раскрытием: случайный пролёт курсора мимо верха экрана не раскрывает остров.
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };

    private bool _expanded;
    private bool _dragOver;
    private MediaService.Snapshot? _media;
    private DateTime? _timerEndsAt;
    private string? _toastText;
    private ToastKind _toastKind = ToastKind.Neutral;
    private DateTime _toastUntil = DateTime.MinValue;
    private int _eqStep;
    private byte[]? _lastArtBytes;
    private WpfColor _accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);

    private int _waUnread;
    private int _tgUnread;
    private IslandTaskInfo? _task;
    private DateTime _taskUpdatedAt = DateTime.Now;

    private enum ToastKind { Neutral, Saved, WhatsApp, Telegram, Timer }

    public DynamicIslandWindow(Action onPrev, Action onPlayPause, Action onNext, Action onOpenMain)
    {
        InitializeComponent();
        PillBorder.SizeChanged += (_, _) => UpdatePillClip();
        Loaded += (_, _) => UpdatePillClip();
        _onPrev = onPrev;
        _onPlayPause = onPlayPause;
        _onNext = onNext;
        _onOpenMain = onOpenMain;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow);
            DisableDwmFrame(hwnd);
            PositionTopCenter();
        };

        _tickTimer.Tick += (_, _) => OnTick();
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (PillBorder.IsMouseOver && !_dragOver) SetExpanded(true);
        };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!PillBorder.IsMouseOver && !_dragOver) SetExpanded(false);
        };

        // 3.0.1: смена разрешения, масштаба или подключение монитора — вернуть пилюлю наверх по центру.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _tickTimer.Stop();
            _collapseTimer.Stop();
            _hoverTimer.Stop();
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>3.0.3: без системной рамки, тени и скруглений Windows 11 у прозрачного окна острова.</summary>
    private static void DisableDwmFrame(IntPtr hwnd)
    {
        try
        {
            var disabled = 1; // DWMNCRP_DISABLED
            DwmSetWindowAttribute(hwnd, 2, ref disabled, sizeof(int)); // DWMWA_NCRENDERING_POLICY
            var noRound = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(hwnd, 33, ref noRound, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
            var noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(int)); // DWMWA_BORDER_COLOR
        }
        catch
        {
            // Старые версии Windows без этих атрибутов — не критично.
        }
    }

    public void PositionTopCenter()
    {
        // 3.0.3: остров прилеплен к самому верху монитора (не рабочей области), по центру основного экрана.
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = 0;
    }

    /// <summary>
    /// 3.0.3: обрезаем пилюлю по форме «вырез сверху»: прямые верхние углы, скруглённые нижние.
    /// ClipToBounds у Border режет только по прямоугольнику, поэтому задаём Clip явно.
    /// </summary>
    private void UpdatePillClip()
    {
        var w = PillBorder.ActualWidth > 0 ? PillBorder.ActualWidth : PillBorder.Width;
        var h = PillBorder.ActualHeight > 0 ? PillBorder.ActualHeight : PillBorder.Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0) return;
        var r = Math.Min(_expanded ? 24 : 18, Math.Min(w / 2, h));
        PillBorder.CornerRadius = new CornerRadius(0, 0, r, r);

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(-2, -2), true, true);
            ctx.LineTo(new Point(w + 2, -2), true, false);
            ctx.LineTo(new Point(w, 0), true, false);
            ctx.LineTo(new Point(w, h - r), true, false);
            ctx.ArcTo(new Point(w - r, h), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r, h), true, false);
            ctx.ArcTo(new Point(0, h - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(0, 0), true, false);
        }
        g.Freeze();
        PillBorder.Clip = g;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(PositionTopCenter);

    public void ShowIsland()
    {
        PositionTopCenter();
        if (!IsVisible) Show();
        if (!_tickTimer.IsEnabled) _tickTimer.Start();
        RefreshView();
    }

    public void HideIsland()
    {
        _tickTimer.Stop();
        _hoverTimer.Stop();
        _collapseTimer.Stop();
        if (IsVisible) Hide();
    }

    public void ApplyAccent(WpfColor accent)
    {
        _accent = accent;
        var brush = new SolidColorBrush(accent);
        CompactDot.Fill = brush;
        EqBar1.Background = brush;
        EqBar2.Background = brush;
        EqBar3.Background = brush;
        ExpandedArtFallback.Stroke = brush;
        BtnPlayPause.Background = new SolidColorBrush(WpfColor.FromArgb(0xCC, accent.R, accent.G, accent.B));
        CompactArtBorder.Background = new SolidColorBrush(WpfColor.FromArgb(0x30, accent.R, accent.G, accent.B));
        if (!_dragOver) ApplyContextBorder();
    }

    public void UpdateMedia(MediaService.Snapshot? snapshot)
    {
        _media = snapshot;
        if (!IsVisible) return;
        RefreshView();
    }

    /// <summary>3.0.2: счётчики непрочитанных. Рост любого из них показывает цветной тост.</summary>
    public void UpdateUnread(int whatsApp, int telegram)
    {
        whatsApp = Math.Max(0, whatsApp);
        telegram = Math.Max(0, telegram);
        var waGrew = whatsApp > _waUnread;
        var tgGrew = telegram > _tgUnread;
        _waUnread = whatsApp;
        _tgUnread = telegram;

        if (IsVisible)
        {
            if (waGrew) ShowToast($"WhatsApp · новых: {whatsApp}", ToastKind.WhatsApp, 3.5);
            else if (tgGrew) ShowToast($"Telegram · новых: {telegram}", ToastKind.Telegram, 3.5);
        }
        UpdateMiddleRow();
        RefreshView();
    }

    /// <summary>3.0.2: активная задача (null — нет задачи в работе).</summary>
    public void UpdateActiveTask(IslandTaskInfo? task)
    {
        var changed = (task?.Id != _task?.Id) || (task?.Paused != _task?.Paused);
        _task = task;
        _taskUpdatedAt = DateTime.Now;
        if (changed) UpdateMiddleRow();
        RefreshView();
    }

    public void ShowClipboardToast(string preview)
    {
        if (!IsVisible) return;
        var clean = (preview ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length > 34) clean = clean[..34] + "…";
        ShowToast(string.IsNullOrWhiteSpace(clean) ? "Скопировано в буфер" : $"Буфер: {clean}", ToastKind.Neutral, 2.6);
    }

    public void ShowToast(string text, bool saved = false) =>
        ShowToast(text, saved ? ToastKind.Saved : ToastKind.Neutral, 2.8);

    private void ShowToast(string text, ToastKind kind, double seconds)
    {
        if (!IsVisible) return;
        _toastText = text;
        _toastKind = kind;
        _toastUntil = DateTime.Now.AddSeconds(seconds);
        RefreshView();
    }

    private void StartQuickTimer(int minutes)
    {
        _timerEndsAt = DateTime.Now.AddMinutes(minutes);
        RefreshView();
    }

    private void StopQuickTimer()
    {
        _timerEndsAt = null;
        RefreshView();
    }

    private void OnTick()
    {
        if (_toastText is not null && DateTime.Now >= _toastUntil)
        {
            _toastText = null;
        }

        if (_timerEndsAt is { } end && DateTime.Now >= end)
        {
            _timerEndsAt = null;
            _toastText = "Таймер завершён";
            _toastKind = ToastKind.Timer;
            _toastUntil = DateTime.Now.AddSeconds(4.5);
        }

        if (_media is { IsPlaying: true } && !_expanded && _toastText is null && _timerEndsAt is null)
        {
            _eqStep = (_eqStep + 1) % 4;
            EqBar1.Height = _eqStep switch { 0 => 6, 1 => 13, 2 => 9, _ => 11 };
            EqBar2.Height = _eqStep switch { 0 => 14, 1 => 7, 2 => 13, _ => 8 };
            EqBar3.Height = _eqStep switch { 0 => 9, 1 => 11, 2 => 6, _ => 14 };
        }

        PulseTaskDot();
        RefreshView();
    }

    private bool _pulseOn;
    private void PulseTaskDot()
    {
        if (_task is null || _task.Paused) return;
        _pulseOn = !_pulseOn;
        var target = _pulseOn ? 0.45 : 0.15;
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(420)) { EasingFunction = new SineEase() };
        TaskPulseHalo.BeginAnimation(OpacityProperty, anim);
        TaskStripHalo.BeginAnimation(OpacityProperty, anim.Clone());
    }

    private TimeSpan LiveElapsed(IslandTaskInfo t) =>
        t.Paused ? t.Elapsed : t.Elapsed + (DateTime.Now - _taskUpdatedAt);

    private static string FormatElapsed(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private static string FormatCount(int n) => n > 99 ? "99+" : n.ToString();

    private void HideCompactIcons()
    {
        CompactWaIcon.Visibility = Visibility.Collapsed;
        CompactTgIcon.Visibility = Visibility.Collapsed;
        CompactTaskIcon.Visibility = Visibility.Collapsed;
        CompactSavedIcon.Visibility = Visibility.Collapsed;
        CompactArtBorder.Visibility = Visibility.Collapsed;
    }

    private void RefreshView()
    {
        // Обновляем обложку только при смене байтов
        if (_media?.AlbumArt is { Length: > 0 } art)
        {
            if (!ReferenceEquals(_lastArtBytes, art))
            {
                _lastArtBytes = art;
                var bmp = DecodeArt(art);
                CompactArtImage.Source = bmp;
                ExpandedArtImage.Source = bmp;
                CompactArtImage.Visibility = bmp is not null ? Visibility.Visible : Visibility.Collapsed;
                CompactDot.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
                ExpandedArtImage.Visibility = bmp is not null ? Visibility.Visible : Visibility.Collapsed;
                ExpandedArtFallback.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        else if (_lastArtBytes is not null)
        {
            _lastArtBytes = null;
            CompactArtImage.Source = null;
            ExpandedArtImage.Source = null;
            CompactArtImage.Visibility = Visibility.Collapsed;
            CompactDot.Visibility = Visibility.Visible;
            ExpandedArtImage.Visibility = Visibility.Collapsed;
            ExpandedArtFallback.Visibility = Visibility.Visible;
        }

        // Мини-бейджи непрочитанных справа в свёрнутой пилюле
        CompactWaBadge.Visibility = _waUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactWaCount.Text = FormatCount(_waUnread);
        CompactTgBadge.Visibility = _tgUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        CompactTgCount.Text = FormatCount(_tgUnread);

        HideCompactIcons();
        CompactText.Foreground = new SolidColorBrush(WpfColor.FromRgb(0xF5, 0xF5, 0xF7));

        // Компактный текст: тост -> таймер -> активная задача -> музыка -> часы
        if (_toastText is not null && DateTime.Now < _toastUntil)
        {
            CompactText.Text = _toastText;
            CompactRightText.Text = "";
            EqPanel.Visibility = Visibility.Collapsed;
            switch (_toastKind)
            {
                case ToastKind.WhatsApp:
                    CompactWaIcon.Visibility = Visibility.Visible;
                    CompactText.Foreground = new SolidColorBrush(WpfColor.FromRgb(0x7B, 0xEB, 0xA3));
                    CompactWaBadge.Visibility = Visibility.Collapsed;
                    break;
                case ToastKind.Telegram:
                    CompactTgIcon.Visibility = Visibility.Visible;
                    CompactText.Foreground = new SolidColorBrush(WpfColor.FromRgb(0x7F, 0xD0, 0xF7));
                    CompactTgBadge.Visibility = Visibility.Collapsed;
                    break;
                case ToastKind.Saved:
                    CompactSavedIcon.Visibility = Visibility.Visible;
                    break;
                default:
                    CompactArtBorder.Visibility = Visibility.Visible;
                    break;
            }
        }
        else if (_timerEndsAt is { } end)
        {
            var left = end - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactText.Text = _media?.HasSession == true ? _media.Title : "Таймер";
            CompactRightText.Text = $"{(int)left.TotalMinutes:00}:{left.Seconds:00}";
            EqPanel.Visibility = Visibility.Collapsed;
        }
        else if (_task is { } task)
        {
            CompactTaskIcon.Visibility = Visibility.Visible;
            CompactText.Text = task.Title;
            CompactRightText.Text = task.Paused ? "пауза" : FormatElapsed(LiveElapsed(task));
            EqPanel.Visibility = Visibility.Collapsed;
        }
        else if (_media is { HasSession: true })
        {
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactText.Text = _media.Title;
            CompactRightText.Text = _media.IsPlaying ? "" : "пауза";
            EqPanel.Visibility = _media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactText.Text = "WideS";
            CompactRightText.Text = DateTime.Now.ToString("HH:mm");
            EqPanel.Visibility = Visibility.Collapsed;
        }

        if (!_expanded) ApplyContextBorder();

        // Раскрытое состояние
        if (_media is { HasSession: true })
        {
            ExpandedTitle.Text = _media.Title;
            ExpandedSubtitle.Text = string.IsNullOrWhiteSpace(_media.Artist)
                ? (_media.Source ?? "Музыка")
                : $"{_media.Artist}{(string.IsNullOrWhiteSpace(_media.Source) ? "" : " · " + _media.Source)}";
            PlayGlyph.Visibility = _media.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
            PauseGlyph.Visibility = _media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            ExpandedTitle.Text = "WideS";
            ExpandedSubtitle.Text = "Музыка не играет";
            PlayGlyph.Visibility = Visibility.Visible;
            PauseGlyph.Visibility = Visibility.Collapsed;
        }

        if (_task is { } t)
        {
            TaskTitleText.Text = t.Title;
            TaskTimeText.Text = t.Paused ? $"пауза · {FormatElapsed(LiveElapsed(t))}" : FormatElapsed(LiveElapsed(t));
            BtnTaskPause.ToolTip = t.Paused ? "Продолжить задачу" : "Пауза задачи";
            TaskPauseGlyphSwap(t.Paused);
        }

        if (_timerEndsAt is { } endExp)
        {
            var left = endExp - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            FocusTimerText.Text = $"{(int)left.TotalMinutes:00}:{left.Seconds:00}";
            BtnFocusTimer.Background = new SolidColorBrush(WpfColor.FromArgb(0x33, 0xFF, 0xB0, 0x20));
            BtnFocusTimer.ToolTip = "Остановить фокус-таймер";
        }
        else
        {
            FocusTimerText.Text = "25:00";
            BtnFocusTimer.Background = new SolidColorBrush(WpfColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            BtnFocusTimer.ToolTip = "Фокус-таймер на 25 минут — клик запускает";
        }
    }

    private bool? _pauseGlyphState;
    private void TaskPauseGlyphSwap(bool paused)
    {
        if (_pauseGlyphState == paused) return;
        _pauseGlyphState = paused;
        if (BtnTaskPause.Content is not System.Windows.Shapes.Path p) return;
        p.Data = Geometry.Parse(paused
            ? "M 7 4.5 v 15 a 1 1 0 0 0 1.5 0.86 l 12.5 -7.5 a 1 1 0 0 0 0 -1.72 L 8.5 3.64 A 1 1 0 0 0 7 4.5 z"
            : "M 7 4 h 3 a 1 1 0 0 1 1 1 v 14 a 1 1 0 0 1 -1 1 H 7 a 1 1 0 0 1 -1 -1 V 5 a 1 1 0 0 1 1 -1 z M 14 4 h 3 a 1 1 0 0 1 1 1 v 14 a 1 1 0 0 1 -1 1 h -3 a 1 1 0 0 1 -1 -1 V 5 a 1 1 0 0 1 1 -1 z");
    }

    /// <summary>Цвет рамки и свечения по контексту: мессенджер в тосте, таймер, задача, иначе акцент темы.</summary>
    private void ApplyContextBorder()
    {
        WpfColor c;
        double alpha;
        if (_toastText is not null && DateTime.Now < _toastUntil && _toastKind == ToastKind.WhatsApp)
        {
            c = WpfColor.FromRgb(0x25, 0xD3, 0x66); alpha = 0.75;
        }
        else if (_toastText is not null && DateTime.Now < _toastUntil && _toastKind == ToastKind.Telegram)
        {
            c = WpfColor.FromRgb(0x2A, 0xAB, 0xEE); alpha = 0.75;
        }
        else if (_task is { Paused: false })
        {
            c = WpfColor.FromRgb(0xFF, 0xB0, 0x20); alpha = 0.55;
        }
        else
        {
            c = _accent; alpha = _expanded ? 0.45 : 0.22;
        }

        var brush = PillBorderBrush;
        if (brush.IsFrozen) { brush = brush.Clone(); PillBorderBrush = brush; }
        brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(WpfColor.FromArgb((byte)(alpha * 255), c.R, c.G, c.B), TimeSpan.FromMilliseconds(220)));

    }

    private bool MiddleRowVisible => _task is not null;

    private void UpdateMiddleRow()
    {
        var hasTask = _task is not null;
        TaskStrip.Visibility = hasTask ? Visibility.Visible : Visibility.Collapsed;
        WaChip.Visibility = _waUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        TgChip.Visibility = _tgUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        WaChipCount.Text = FormatCount(_waUnread);
        TgChipCount.Text = FormatCount(_tgUnread);
        WaChipCount.Visibility = _waUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        TgChipCount.Visibility = _tgUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
        MiddleRow.Visibility = hasTask ? Visibility.Visible : Visibility.Collapsed;

        if (_expanded && !_dragOver) AnimatePill(ExpandedWidth, ExpandedHeight, 240);
    }

    private double ExpandedHeight => ExpandedBaseHeight + (MiddleRowVisible ? MiddleRowHeight : 0);

    private void AnimatePill(double width, double height, int ms)
    {
        var dur = new Duration(TimeSpan.FromMilliseconds(ms));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(width, dur) { EasingFunction = ease });
        PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(height, dur) { EasingFunction = ease });
    }

    private void SetExpanded(bool expand)
    {
        if (_expanded == expand) return;
        _expanded = expand;

        UpdateMiddleRow();
        if (expand)
        {
            AnimatePill(ExpandedWidth, ExpandedHeight, 260);
            CompactGrid.Visibility = Visibility.Collapsed;
            ExpandedGrid.Visibility = Visibility.Visible;
            ExpandedGrid.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { BeginTime = TimeSpan.FromMilliseconds(60) });
            ApplyContextBorder();
        }
        else
        {
            AnimatePill(CompactWidth, CompactHeight, 250);
            ExpandedGrid.BeginAnimation(OpacityProperty, null);
            ExpandedGrid.Opacity = 0;
            ExpandedGrid.Visibility = Visibility.Collapsed;
            CompactGrid.Visibility = Visibility.Visible;
            ApplyContextBorder();
        }
    }

    /// <summary>3.0.3: клик по свёрнутому острову во время тоста мессенджера открывает этот чат.</summary>
    private void Pill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_expanded || _toastText is null || DateTime.Now >= _toastUntil) return;
        if (_toastKind == ToastKind.WhatsApp) { e.Handled = true; OpenMessengerRequested?.Invoke("whatsapp"); }
        else if (_toastKind == ToastKind.Telegram) { e.Handled = true; OpenMessengerRequested?.Invoke("telegram"); }
    }

    private void Pill_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _collapseTimer.Stop();
        if (_expanded || _dragOver) return;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private void Pill_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hoverTimer.Stop();
        if (_dragOver) return;
        _collapseTimer.Stop();
        _collapseTimer.Start();
    }

    // ---------- Перетаскивание в Инбокс ----------

    public static IslandDropKind ClassifyDrop(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return IslandDropKind.Files;
            if (data.GetDataPresent("PNG") || data.GetDataPresent(System.Windows.DataFormats.Bitmap)) return IslandDropKind.Image;
            if (data.GetDataPresent(System.Windows.DataFormats.UnicodeText) || data.GetDataPresent(System.Windows.DataFormats.Text)) return IslandDropKind.Text;
        }
        catch { }
        return IslandDropKind.None;
    }

    private void Pill_DragEnter(object sender, System.Windows.DragEventArgs e) => HandleDragOver(e);

    private void Pill_DragOver(object sender, System.Windows.DragEventArgs e) => HandleDragOver(e);

    private void HandleDragOver(System.Windows.DragEventArgs e)
    {
        var kind = ClassifyDrop(e.Data);
        e.Effects = kind == IslandDropKind.None ? System.Windows.DragDropEffects.None : System.Windows.DragDropEffects.Copy;
        e.Handled = true;
        if (kind == IslandDropKind.None || _dragOver) return;

        _dragOver = true;
        _hoverTimer.Stop();
        _collapseTimer.Stop();
        SetExpanded(true);
        AnimatePill(ExpandedWidth, Math.Max(ExpandedHeight, 118), 200);
        DropOverlay.Visibility = Visibility.Visible;
        PillBorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x00, 0, 0, 0));
    }

    private void Pill_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        // DragLeave приходит и при переходе на дочерний элемент — проверяем реальную позицию.
        var p = e.GetPosition(PillBorder);
        if (p.X > 0 && p.Y > 0 && p.X < PillBorder.ActualWidth && p.Y < PillBorder.ActualHeight) return;
        EndDrag();
    }

    private void EndDrag()
    {
        if (!_dragOver) return;
        _dragOver = false;
        DropOverlay.Visibility = Visibility.Collapsed;
        PillBorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        if (!PillBorder.IsMouseOver)
        {
            _collapseTimer.Stop();
            _collapseTimer.Start();
        }
        else
        {
            AnimatePill(ExpandedWidth, ExpandedHeight, 200);
        }
        ApplyContextBorder();
    }

    private void Pill_Drop(object sender, System.Windows.DragEventArgs e)
    {
        e.Handled = true;
        var result = "Не удалось сохранить";
        try
        {
            if (ClassifyDrop(e.Data) != IslandDropKind.None && DropToInboxRequested is { } handler)
            {
                result = handler(e.Data);
            }
            else
            {
                result = "Это нельзя сохранить в Инбокс";
            }
        }
        catch
        {
            result = "Не удалось сохранить в Инбокс";
        }
        EndDrag();
        ShowToast(result, ToastKind.Saved, 2.8);
    }

    // ---------- Кнопки ----------

    private void Prev_Click(object sender, RoutedEventArgs e) => _onPrev();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => _onPlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => _onNext();
    private void FocusTimer_Click(object sender, RoutedEventArgs e)
    {
        if (_timerEndsAt is null) StartQuickTimer(25);
        else StopQuickTimer();
    }
    private void OpenMain_Click(object sender, RoutedEventArgs e) => _onOpenMain();
    private void OpenMain_Click(object sender, MouseButtonEventArgs e) => _onOpenMain();

    private void WaChip_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMessengerRequested?.Invoke("whatsapp");
    }

    private void TgChip_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMessengerRequested?.Invoke("telegram");
    }

    private void TaskStrip_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParentButton(d) is not null) return;
        OpenTasksRequested?.Invoke();
    }

    private static System.Windows.Controls.Button? FindParentButton(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is System.Windows.Controls.Button b) return b;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void TaskPause_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_task is { } t) ToggleTaskPauseRequested?.Invoke(t.Id);
    }

    private void TaskDone_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_task is { } t)
        {
            var title = t.Title;
            CompleteTaskRequested?.Invoke(t.Id);
            ShowToast($"Готово: {(title.Length > 28 ? title[..28] + "…" : title)}", ToastKind.Saved, 2.6);
        }
    }

    private void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        SetExpanded(false);
        ScreenshotRequested?.Invoke();
    }

    private void Inbox_Click(object sender, RoutedEventArgs e)
    {
        var result = "Не удалось сохранить";
        try
        {
            if (SaveClipboardToInboxRequested is { } handler) result = handler();
        }
        catch
        {
            result = "Не удалось сохранить в Инбокс";
        }
        var saved = result.StartsWith("Сохранено", StringComparison.Ordinal) || result.StartsWith("В Инбокс", StringComparison.Ordinal);
        ShowToast(result, saved ? ToastKind.Saved : ToastKind.Neutral, 2.8);
    }

    private static BitmapImage? DecodeArt(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 96;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
