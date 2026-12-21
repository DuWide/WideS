using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfColor = System.Windows.Media.Color;

namespace DevCockpit;

/// <summary>
/// 3.0: компактная стеклянная пилюля Dynamic Island сверху по центру экрана Windows.
/// Не перехватывает фокус (WS_EX_NOACTIVATE), показывает мини-плеер YouTube Music,
/// быстрый таймер или короткое уведомление при копировании в буфер обмена.
/// </summary>
public partial class DynamicIslandWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly Action _onPrev;
    private readonly Action _onPlayPause;
    private readonly Action _onNext;
    private readonly Action _onOpenMain;

    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };

    private bool _expanded;
    private MediaService.Snapshot? _media;
    private DateTime? _timerEndsAt;
    private string? _toastText;
    private DateTime _toastUntil = DateTime.MinValue;
    private int _eqStep;
    private byte[]? _lastArtBytes;

    public DynamicIslandWindow(Action onPrev, Action onPlayPause, Action onNext, Action onOpenMain)
    {
        InitializeComponent();
        _onPrev = onPrev;
        _onPlayPause = onPlayPause;
        _onNext = onNext;
        _onOpenMain = onOpenMain;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow);
            PositionTopCenter();
        };

        _tickTimer.Tick += (_, _) => OnTick();
        // 3.0.1: смена разрешения, масштаба или подключение монитора — вернуть пилюлю наверх по центру.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _tickTimer.Stop();
            _collapseTimer.Stop();
        };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!PillBorder.IsMouseOver) SetExpanded(false);
        };
    }

    public void PositionTopCenter()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2.0;
        Top = area.Top;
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
        if (IsVisible) Hide();
    }

    public void ApplyAccent(WpfColor accent)
    {
        var brush = new SolidColorBrush(accent);
        CompactDotGlyph.Foreground = brush;
        EqBar1.Background = brush;
        EqBar2.Background = brush;
        EqBar3.Background = brush;
        ExpandedArtFallback.Foreground = brush;
        BtnPlayPause.Background = new SolidColorBrush(WpfColor.FromArgb(0x66, accent.R, accent.G, accent.B));
        CompactArtBorder.Background = new SolidColorBrush(WpfColor.FromArgb(0x30, accent.R, accent.G, accent.B));
    }

    public void UpdateMedia(MediaService.Snapshot? snapshot)
    {
        _media = snapshot;
        if (!IsVisible) return;
        RefreshView();
    }

    public void ShowClipboardToast(string preview)
    {
        if (!IsVisible) return;
        var clean = (preview ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length > 34) clean = clean[..34] + "…";
        _toastText = string.IsNullOrWhiteSpace(clean) ? "Скопировано в буфер" : $"Буфер: {clean}";
        _toastUntil = DateTime.Now.AddSeconds(2.6);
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
            _toastText = "⏱ Таймер завершён!";
            _toastUntil = DateTime.Now.AddSeconds(4.5);
        }

        if (_media is { IsPlaying: true } && !_expanded && _toastText is null && _timerEndsAt is null)
        {
            _eqStep = (_eqStep + 1) % 4;
            EqBar1.Height = _eqStep switch { 0 => 6, 1 => 13, 2 => 9, _ => 11 };
            EqBar2.Height = _eqStep switch { 0 => 14, 1 => 7, 2 => 13, _ => 8 };
            EqBar3.Height = _eqStep switch { 0 => 9, 1 => 11, 2 => 6, _ => 14 };
        }

        RefreshView();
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
                CompactDotGlyph.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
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
            CompactDotGlyph.Visibility = Visibility.Visible;
            ExpandedArtImage.Visibility = Visibility.Collapsed;
            ExpandedArtFallback.Visibility = Visibility.Visible;
        }

        // Компактный текст: приоритет Буфер -> Таймер -> Музыка -> Часы
        if (_toastText is not null && DateTime.Now < _toastUntil)
        {
            CompactText.Text = _toastText;
            CompactRightText.Text = "✓";
            EqPanel.Visibility = Visibility.Collapsed;
        }
        else if (_timerEndsAt is { } end)
        {
            var left = end - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            CompactText.Text = _media?.HasSession == true ? _media.Title : "Таймер";
            CompactRightText.Text = $"⏱ {(int)left.TotalMinutes:00}:{left.Seconds:00}";
            EqPanel.Visibility = Visibility.Collapsed;
        }
        else if (_media is { HasSession: true })
        {
            CompactText.Text = _media.Title;
            CompactRightText.Text = _media.IsPlaying ? "" : "Пауза";
            EqPanel.Visibility = _media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            CompactText.Text = "WideS";
            CompactRightText.Text = DateTime.Now.ToString("HH:mm");
            EqPanel.Visibility = Visibility.Collapsed;
        }

        // Раскрытое состояние
        if (_media is { HasSession: true })
        {
            ExpandedTitle.Text = _media.Title;
            ExpandedSubtitle.Text = string.IsNullOrWhiteSpace(_media.Artist)
                ? (_media.Source ?? "Музыка")
                : $"{_media.Artist}{(string.IsNullOrWhiteSpace(_media.Source) ? "" : " · " + _media.Source)}";
            BtnPlayPause.Content = _media.IsPlaying ? "⏸" : "▶";
        }
        else
        {
            ExpandedTitle.Text = "WideS · Личный остров";
            ExpandedSubtitle.Text = "Включите YouTube Music или таймер";
            BtnPlayPause.Content = "▶";
        }

        if (_timerEndsAt is { } endExp)
        {
            var left = endExp - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            TimerStatusText.Text = $"⏱ {(int)left.TotalMinutes:00}:{left.Seconds:00}";
            BtnStopTimer.Visibility = Visibility.Visible;
        }
        else
        {
            TimerStatusText.Text = "Таймер:";
            BtnStopTimer.Visibility = Visibility.Collapsed;
        }
    }

    private void SetExpanded(bool expand)
    {
        if (_expanded == expand) return;
        _expanded = expand;

        var dur = new Duration(TimeSpan.FromMilliseconds(180));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        PillBorder.BeginAnimation(WidthProperty, new DoubleAnimation(expand ? 368 : 252, dur) { EasingFunction = ease });
        PillBorder.BeginAnimation(HeightProperty, new DoubleAnimation(expand ? 104 : 36, dur) { EasingFunction = ease });

        if (expand)
        {
            CompactGrid.Visibility = Visibility.Collapsed;
            ExpandedGrid.Visibility = Visibility.Visible;
            ExpandedGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
        }
        else
        {
            ExpandedGrid.Visibility = Visibility.Collapsed;
            CompactGrid.Visibility = Visibility.Visible;
        }
    }

    private void Pill_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _collapseTimer.Stop();
        SetExpanded(true);
    }

    private void Pill_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _collapseTimer.Stop();
        _collapseTimer.Start();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => _onPrev();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => _onPlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => _onNext();
    private void Timer5_Click(object sender, RoutedEventArgs e) => StartQuickTimer(5);
    private void Timer15_Click(object sender, RoutedEventArgs e) => StartQuickTimer(15);
    private void Timer25_Click(object sender, RoutedEventArgs e) => StartQuickTimer(25);
    private void TimerStop_Click(object sender, RoutedEventArgs e) => StopQuickTimer();
    private void OpenMain_Click(object sender, RoutedEventArgs e) => _onOpenMain();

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
