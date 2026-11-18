using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace DevCockpit;

/// <summary>Иконка кругового меню. Key «connections» раскрывает подключения лучами. AltRun — правый щелчок.</summary>
public sealed record RadialAction(string Key, string Title, string Icon, Action Run, string? Hint = null, int Badge = 0, Action? AltRun = null);

/// <summary>
/// 2.3.1: Dock — компактное кольцо из иконок вокруг курсора (pie-меню).
/// Держите кнопку вызова — кольцо открыто, наведение увеличивает и подсвечивает иконку, отпускание над ней —
/// выполнить. Короткое нажатие (меньше 250 мс) оставляет кольцо открытым до щелчка или Esc.
/// «Подключения» раскрываются вторым кольцом — лучами; печать фильтрует, 1–9 — номер, колесо — страницы,
/// Enter — подключиться, правый щелчок / Ctrl+Enter — пароль.
/// </summary>
public sealed class RadialMenuWindow : Window
{
    private const double Size = 520;
    private const double C = Size / 2;
    private const double CenterR = 24;
    private const double RingR = 80;      // центры иконок
    private const double IconD = 40;
    private const double DiscR = 108;     // стеклянный диск под иконками
    private const double HitR = 160;      // «взмах» мышью: сектор продолжается за диском
    private const double RayR = 186;
    private const int PageSize = 10;
    private const double HoverScale = 1.32;
    private static readonly TimeSpan TapThreshold = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RaysDwell = TimeSpan.FromMilliseconds(220);

    private static readonly WpfColor Accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);

    private readonly Canvas _root = new() { Width = Size, Height = Size };
    private readonly Canvas _ringLayer = new() { Width = Size, Height = Size };
    private readonly Canvas _rayLayer = new() { Width = Size, Height = Size };
    private readonly Ellipse _hitDisc = new();
    private readonly WpfTextBox _search = new();
    private readonly TextBlock _query = new();
    private readonly Border _label = new();
    private readonly TextBlock _labelTitle = new();
    private readonly TextBlock _labelHint = new();
    private readonly Ellipse _centerDot = new();
    private readonly List<(RadialAction Action, Grid Icon, Ellipse Bg, ScaleTransform Scale, double Angle)> _items = new();
    private readonly List<(ConnectionItem? Item, Border Bubble)> _bubbles = new();
    private readonly DispatcherTimer _dwell = new() { Interval = RaysDwell };

    private IReadOnlyList<RadialAction> _actions = [];
    private IReadOnlyList<ConnectionItem> _connections = [];
    private Action<ConnectionItem>? _connect;
    private Action<ConnectionItem>? _showPassword;
    private List<ConnectionItem> _rayItems = [];
    private int _hover = -1;
    private int _selectedBubble = -1;
    private int _page;
    private bool _raysOpen;
    private bool _raysBySearch;
    private double _raysAngle = -90;
    private bool _closing;
    private bool _running;
    private bool _holding;
    private DateTime _shownAt;

    public RadialMenuWindow()
    {
        Title = "WideS Dock";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = Size;
        Height = Size;
        ShowActivated = true;

        // Почти прозрачный круг ловит мышь для «взмаха» к иконке; за ним щелчок уходит в окно под меню.
        _hitDisc.Fill = new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0));
        SetHitRadius(HitR);
        _root.Children.Add(_hitDisc);
        _root.Children.Add(BuildDisc());
        _root.Children.Add(_rayLayer);
        _root.Children.Add(_ringLayer);
        _root.Children.Add(BuildCenter());
        _root.Children.Add(BuildLabel());

        // Невидимое поле: печать сразу ищет подключения (на первом уровне поля нет, текст — в центре).
        _search.Width = 1;
        _search.Height = 1;
        _search.Opacity = 0;
        _search.BorderThickness = new Thickness(0);
        _search.IsTabStop = true;
        Canvas.SetLeft(_search, C);
        Canvas.SetTop(_search, C);
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск подключения");
        _root.Children.Add(_search);

        _root.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
        _root.RenderTransform = new ScaleTransform(1, 1);
        Content = _root;

        _root.MouseMove += (_, e) => OnMouseMove(e.GetPosition(_root));
        _root.MouseLeftButtonUp += (_, e) => OnClick(e.GetPosition(_root), e);
        _root.MouseRightButtonUp += (_, e) => OnRightClick(e.GetPosition(_root), e);
        _root.MouseLeave += (_, _) => { if (!_raysOpen) SetHover(-1); };
        _root.MouseWheel += (_, e) => { if (_raysOpen) { TurnPage(e.Delta < 0 ? 1 : -1); e.Handled = true; } };
        PreviewKeyDown += OnPreviewKeyDown;
        _search.TextChanged += (_, _) => OnSearchChanged();
        _dwell.Tick += (_, _) =>
        {
            _dwell.Stop();
            if (_hover >= 0 && _hover < _items.Count && _items[_hover].Action.Key == "connections" && !_raysOpen)
            {
                OpenRays(_items[_hover].Angle, bySearch: false);
            }
        };
        Deactivated += (_, _) => { if (!_closing && !_running && !_holding) HideMenu(); };
        Closing += (_, _) => _closing = true;
    }

    public bool IsShown => IsVisible;

    /// <summary>Сейчас удерживается кнопка вызова (кольцо закроется или выполнит пункт при отпускании).</summary>
    public bool IsHolding => _holding;

    public void Configure(IReadOnlyList<RadialAction> actions, IReadOnlyList<ConnectionItem> connections,
        Action<ConnectionItem> connect, Action<ConnectionItem> showPassword)
    {
        var hover = _hover;
        _actions = actions;
        _connections = connections;
        _connect = connect;
        _showPassword = showPassword;
        BuildRing();
        if (_raysOpen) RefreshRays(animate: false, keepItems: false);
        if (hover >= 0 && hover < _items.Count) SetHover(hover, force: true);
    }

    // ---------- Показ ----------

    /// <param name="hold">Открыто удержанием кнопки: отпускание над иконкой выполнит её.</param>
    public void ShowAtCursor(bool hold = false)
    {
        _search.Text = "";
        CloseRays();
        SetHover(-1);
        _holding = hold;
        _shownAt = DateTime.UtcNow;

        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (GetCursorPos(out var cursor))
        {
            var monitor = MonitorFromPoint(cursor, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                // Сначала на нужный монитор (WPF пересчитает размер под его DPI), потом центр — к курсору.
                SetWindowPos(handle, IntPtr.Zero, cursor.X, cursor.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                if (GetWindowRect(handle, out var rect))
                {
                    var w = rect.Right - rect.Left;
                    var h = rect.Bottom - rect.Top;
                    // У края экрана кольцо (не всё окно с местом под лучи) остаётся видимым целиком.
                    var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                    var keep = (int)Math.Ceiling((DiscR + 30) * dpi);
                    var work = info.Work;
                    var cx = Math.Clamp(cursor.X, work.Left + keep, Math.Max(work.Left + keep, work.Right - keep));
                    var cy = Math.Clamp(cursor.Y, work.Top + keep, Math.Max(work.Top + keep, work.Bottom - keep));
                    SetWindowPos(handle, IntPtr.Zero, cx - w / 2, cy - h / 2, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                }
            }
        }

        _closing = false;
        Opacity = 0;
        Show();
        ForceForeground(handle);
        Activate();
        Keyboard.Focus(_search);

        // Раскрутка: кольцо вырастает из курсора и доворачивается на место (~150 мс).
        var fast = PerformanceProfile.ReducedEffects;
        var duration = TimeSpan.FromMilliseconds(fast ? 60 : 150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(fast ? 60 : 110)));
        var scale = (ScaleTransform)_root.RenderTransform;
        var grow = new DoubleAnimation(fast ? 1 : 0.35, 1, duration) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        StartSpin(fast);

        // Иконка под курсором уже в момент открытия (если курсор у края и меню сдвинуто).
        OnMouseMove(CursorInRoot());
    }

    private DateTime _spinStart;
    private bool _spinning;

    /// <summary>Иконки «раскручиваются» из центра: радиус растёт, угол доворачивается на место.</summary>
    private void StartSpin(bool fast)
    {
        if (fast)
        {
            foreach (var it in _items) PlaceIcon(it.Icon, it.Angle, RingR);
            return;
        }

        _spinStart = DateTime.UtcNow;
        if (!_spinning)
        {
            _spinning = true;
            CompositionTarget.Rendering += SpinFrame;
        }

        SpinFrame(null, EventArgs.Empty);
    }

    private void SpinFrame(object? sender, EventArgs e)
    {
        var t = Math.Clamp((DateTime.UtcNow - _spinStart).TotalMilliseconds / 160.0, 0, 1);
        var ease = 1 - Math.Pow(1 - t, 3);
        foreach (var it in _items)
        {
            PlaceIcon(it.Icon, it.Angle - 75 * (1 - ease), RingR * (0.25 + 0.75 * ease));
        }

        if (t >= 1)
        {
            CompositionTarget.Rendering -= SpinFrame;
            _spinning = false;
        }
    }

    private static void PlaceIcon(FrameworkElement icon, double angle, double r)
    {
        var pos = Polar(angle, r);
        Canvas.SetLeft(icon, pos.X - IconD / 2);
        Canvas.SetTop(icon, pos.Y - IconD / 2);
    }

    /// <summary>Кнопку вызова отпустили.</summary>
    public void TriggerReleased()
    {
        if (!IsVisible || !_holding) return;
        _holding = false;
        if (DateTime.UtcNow - _shownAt < TapThreshold)
        {
            return; // короткое нажатие — кольцо остаётся открытым
        }

        var p = CursorInRoot();
        if (BubbleUnder(p) is { } bubble)
        {
            ActivateBubble(bubble, password: false);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0)
        {
            if (_items[index].Action.Key == "connections")
            {
                if (!_raysOpen) OpenRays(_items[index].Angle, bySearch: false);
                return; // лучи остаются — выбор щелчком, цифрой или Enter
            }

            Run(_items[index].Action.Run);
            return;
        }

        if (_raysOpen) return; // лучи открыты, отпустили мимо — даём выбрать щелчком
        HideMenu();
    }

    /// <summary>Щелчок где-то на экране (из хука мыши): мимо кольца — закрыть.</summary>
    public void MouseDownAt(int screenX, int screenY)
    {
        if (!IsVisible) return;
        WpfPoint p;
        try
        {
            p = _root.PointFromScreen(new WpfPoint(screenX, screenY));
        }
        catch
        {
            return;
        }

        var d = Distance(p);
        var inside = d <= (_raysOpen ? Size / 2 : DiscR + 6) || BubbleUnder(p) is not null;
        if (!inside) HideMenu();
    }

    public void HideMenu()
    {
        _dwell.Stop();
        _holding = false;
        if (!IsVisible) return;
        BeginAnimation(OpacityProperty, null);
        Hide();
    }

    private void Run(Action action)
    {
        _running = true;
        try
        {
            HideMenu();
        }
        finally
        {
            _running = false;
        }

        Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
    }

    private WpfPoint CursorInRoot()
    {
        try
        {
            if (GetCursorPos(out var c)) return _root.PointFromScreen(new WpfPoint(c.X, c.Y));
        }
        catch
        {
        }

        return new WpfPoint(C, C);
    }

    // ---------- Диск, центр, подпись ----------

    private FrameworkElement BuildDisc()
    {
        var disc = new Ellipse
        {
            Width = DiscR * 2,
            Height = DiscR * 2,
            Fill = new RadialGradientBrush(WpfColor.FromArgb(0xEC, 0x1C, 0x1C, 0x1E), WpfColor.FromArgb(0xE0, 0x12, 0x12, 0x13)),
            Stroke = new LinearGradientBrush(WpfColor.FromArgb(0x70, 0xE1, 0x1D, 0x2E), WpfColor.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 60),
            StrokeThickness = 1.2,
            IsHitTestVisible = false
        };
        if (!PerformanceProfile.ReducedEffects)
        {
            disc.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.32 };
        }

        Canvas.SetLeft(disc, C - DiscR);
        Canvas.SetTop(disc, C - DiscR);
        return disc;
    }

    private FrameworkElement BuildCenter()
    {
        var host = new Grid { Width = CenterR * 2 + 60, Height = CenterR * 2, IsHitTestVisible = false };
        _centerDot.Width = CenterR * 2;
        _centerDot.Height = CenterR * 2;
        _centerDot.Fill = new SolidColorBrush(WpfColor.FromArgb(0xF5, 0x16, 0x16, 0x17));
        _centerDot.Stroke = new SolidColorBrush(WpfColor.FromArgb(0x55, 0xE1, 0x1D, 0x2E));
        _centerDot.StrokeThickness = 1;
        _centerDot.HorizontalAlignment = HorizontalAlignment.Center;
        host.Children.Add(_centerDot);
        var mark = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(Accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(mark);
        _query.FontSize = 11;
        _query.FontWeight = FontWeights.SemiBold;
        _query.HorizontalAlignment = HorizontalAlignment.Center;
        _query.VerticalAlignment = VerticalAlignment.Center;
        _query.TextTrimming = TextTrimming.CharacterEllipsis;
        _query.MaxWidth = CenterR * 2 + 56;
        _query.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _query.Visibility = Visibility.Collapsed;
        var queryBack = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(WpfColor.FromArgb(0xF5, 0x2A, 0x14, 0x17)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xB0, 0xE1, 0x1D, 0x2E)),
            BorderThickness = new Thickness(1),
            Child = _query
        };
        queryBack.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = _query });
        host.Children.Add(queryBack);
        mark.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility))
        {
            Source = _query,
            Converter = new InvertVisibility()
        });
        Canvas.SetLeft(host, C - host.Width / 2);
        Canvas.SetTop(host, C - CenterR);
        return host;
    }

    private sealed class InvertVisibility : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>Подпись-подсказка наведённой иконки: под кольцом, всегда в одном месте.</summary>
    private FrameworkElement BuildLabel()
    {
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        _labelTitle.FontSize = 12;
        _labelTitle.FontWeight = FontWeights.SemiBold;
        _labelTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _labelHint.FontSize = 11;
        _labelHint.Margin = new Thickness(8, 0, 0, 0);
        _labelHint.VerticalAlignment = VerticalAlignment.Center;
        _labelHint.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        stack.Children.Add(_labelTitle);
        stack.Children.Add(_labelHint);
        _label.Child = stack;
        _label.Padding = new Thickness(10, 4, 10, 5);
        _label.CornerRadius = new CornerRadius(12);
        _label.BorderThickness = new Thickness(1);
        _label.Background = new SolidColorBrush(WpfColor.FromArgb(0xF5, 0x18, 0x18, 0x19));
        _label.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x80, 0xE1, 0x1D, 0x2E));
        _label.IsHitTestVisible = false;
        _label.Opacity = 0;
        _label.SizeChanged += (_, _) => PlaceLabel();
        return _label;
    }

    private void PlaceLabel()
    {
        Canvas.SetLeft(_label, C - _label.ActualWidth / 2);
        Canvas.SetTop(_label, C + DiscR + 10);
    }

    private void ShowLabel(string? title, string? hint)
    {
        if (string.IsNullOrEmpty(title))
        {
            _label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(80)));
            return;
        }

        _labelTitle.Text = title;
        _labelHint.Text = hint ?? "";
        _labelHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
        PlaceLabel();
        _label.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(90)));
    }

    // ---------- Кольцо иконок ----------

    private void BuildRing()
    {
        _ringLayer.Children.Clear();
        _items.Clear();
        _hover = -1;
        var n = Math.Max(1, _actions.Count);
        var step = 360.0 / n;
        for (var i = 0; i < _actions.Count; i++)
        {
            var action = _actions[i];
            var angle = -90 + i * step;
            var icon = new Grid { Width = IconD, Height = IconD, IsHitTestVisible = false };
            var bg = new Ellipse { StrokeThickness = 1 };
            StyleIcon(bg, hover: false);
            icon.Children.Add(bg);
            SetGlyphBrush(icon, false);
            var glyph = UiIconFactory.CreateInherit(action.Icon, 18);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            icon.Children.Add(glyph);
            if (action.Badge > 0)
            {
                icon.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Accent),
                    BorderBrush = new SolidColorBrush(WpfColor.FromRgb(0x16, 0x16, 0x17)),
                    BorderThickness = new Thickness(1.5),
                    CornerRadius = new CornerRadius(8),
                    MinWidth = 16,
                    Height = 16,
                    Padding = new Thickness(3, 0, 3, 0),
                    Margin = new Thickness(0, -4, -6, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = action.Badge > 99 ? "99+" : action.Badge.ToString(),
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = System.Windows.Media.Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            var scale = new ScaleTransform(1, 1);
            icon.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
            icon.RenderTransform = scale;
            PlaceIcon(icon, angle, RingR);
            _ringLayer.Children.Add(icon);
            _items.Add((action, icon, bg, scale, angle));
        }
    }

    private static void StyleIcon(Ellipse bg, bool hover)
    {
        if (hover)
        {
            bg.Fill = new RadialGradientBrush(WpfColor.FromRgb(0xF0, 0x3A, 0x48), WpfColor.FromRgb(0xA8, 0x12, 0x20))
            {
                GradientOrigin = new WpfPoint(0.35, 0.3)
            };
            bg.Stroke = new SolidColorBrush(WpfColor.FromArgb(0xE0, 0xFF, 0x6B, 0x76));
            bg.Effect = PerformanceProfile.ReducedEffects
                ? null
                : new DropShadowEffect { Color = Accent, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.9 };
        }
        else
        {
            bg.Fill = new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x26, 0x26, 0x28));
            bg.Stroke = new SolidColorBrush(WpfColor.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            bg.Effect = null;
        }
    }

    private void SetHover(int index, bool force = false)
    {
        if (index == _hover && !force) return;
        if (_hover >= 0 && _hover < _items.Count && _hover != index)
        {
            var old = _items[_hover];
            StyleIcon(old.Bg, hover: false);
            AnimateScale(old.Scale, 1);
            System.Windows.Controls.Panel.SetZIndex(old.Icon, 0);
            SetGlyphBrush(old.Icon, false);
        }

        _hover = index;
        _dwell.Stop();
        if (index >= 0 && index < _items.Count)
        {
            var s = _items[index];
            StyleIcon(s.Bg, hover: true);
            AnimateScale(s.Scale, HoverScale);
            System.Windows.Controls.Panel.SetZIndex(s.Icon, 10);
            SetGlyphBrush(s.Icon, true);
            ShowLabel(s.Action.Title, s.Action.Hint);
            if (s.Action.Key == "connections" && !_raysOpen) _dwell.Start();
            else if (s.Action.Key != "connections" && _raysOpen && !_raysBySearch) CloseRays();
        }
        else if (!_raysOpen)
        {
            ShowLabel(null, null);
        }
    }

    private static void SetGlyphBrush(Grid icon, bool hover)
    {
        if (hover) icon.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, System.Windows.Media.Brushes.White);
        else icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "IconBrush");
    }

    private static void AnimateScale(ScaleTransform scale, double to)
    {
        var duration = TimeSpan.FromMilliseconds(PerformanceProfile.ReducedEffects ? 1 : 130);
        var anim = new DoubleAnimation(to, duration) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    // ---------- Мышь ----------

    private static double Distance(WpfPoint p)
    {
        var dx = p.X - C;
        var dy = p.Y - C;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private int ItemAt(WpfPoint p)
    {
        if (_items.Count == 0) return -1;
        var d = Distance(p);
        // Весь сектор — цель (Фиттс). Пока лучи закрыты, сектор продолжается за диском — можно «махнуть».
        if (d < CenterR + 4 || d > (_raysOpen ? DiscR + 8 : HitR)) return -1;
        var angle = Math.Atan2(p.Y - C, p.X - C) * 180 / Math.PI;
        var step = 360.0 / _items.Count;
        var rel = (angle + 90 + step / 2) % 360;
        if (rel < 0) rel += 360;
        var index = (int)(rel / step) % _items.Count;
        if (_raysOpen)
        {
            // Лучи открыты: путь мыши к дальнему лучу может пересечь диск — иконка срабатывает только «в упор».
            var center = Polar(_items[index].Angle, RingR);
            var dx = p.X - center.X;
            var dy = p.Y - center.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > IconD * 0.7) return -1;
        }

        return index;
    }

    private void OnMouseMove(WpfPoint p)
    {
        if (BubbleUnder(p) is { } bubble)
        {
            SelectBubble(bubble);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0 || !_raysOpen) SetHover(index);
    }

    private int? BubbleUnder(WpfPoint p)
    {
        for (var i = 0; i < _bubbles.Count; i++)
        {
            var b = _bubbles[i].Bubble;
            var left = Canvas.GetLeft(b);
            var top = Canvas.GetTop(b);
            var w = b.ActualWidth > 0 ? b.ActualWidth : b.DesiredSize.Width;
            var h = b.ActualHeight > 0 ? b.ActualHeight : b.DesiredSize.Height;
            if (p.X >= left - 4 && p.X <= left + w + 4 && p.Y >= top - 4 && p.Y <= top + h + 4) return i;
        }

        return null;
    }

    private void OnClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (BubbleUnder(p) is { } bubble)
        {
            ActivateBubble(bubble, password: false);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0)
        {
            RunItem(index);
            return;
        }

        if (Distance(p) > (_raysOpen ? Size / 2 - 4 : DiscR + 6)) HideMenu();
    }

    private void OnRightClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (BubbleUnder(p) is { } bubble)
        {
            ActivateBubble(bubble, password: true);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0 && _items[index].Action.AltRun is { } alt) Run(alt);
    }

    private void RunItem(int index)
    {
        var action = _items[index].Action;
        if (action.Key == "connections")
        {
            if (_raysOpen && !_raysBySearch) CloseRays();
            else OpenRays(_items[index].Angle, bySearch: false);
            return;
        }

        Run(action.Run);
    }

    // ---------- Лучи подключений ----------

    private void SetHitRadius(double r)
    {
        _hitDisc.Width = r * 2;
        _hitDisc.Height = r * 2;
        Canvas.SetLeft(_hitDisc, C - r);
        Canvas.SetTop(_hitDisc, C - r);
    }

    private void OpenRays(double angle, bool bySearch)
    {
        _dwell.Stop();
        _raysOpen = true;
        _raysBySearch = bySearch;
        _raysAngle = angle;
        _page = 0;
        SetHitRadius(Size / 2);
        RefreshRays(animate: true);
    }

    private void CloseRays()
    {
        _raysOpen = false;
        _raysBySearch = false;
        _rayLayer.Children.Clear();
        _bubbles.Clear();
        _selectedBubble = -1;
        SetHitRadius(HitR);
        if (_hover >= 0 && _hover < _items.Count) ShowLabel(_items[_hover].Action.Title, _items[_hover].Action.Hint);
        else ShowLabel(null, null);
    }

    private List<ConnectionItem> Matches()
    {
        var query = _search.Text.Trim();
        if (query.Length == 0) return _connections.ToList();
        return _connections
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Address.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Tags.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private int PageCount => Math.Max(1, (int)Math.Ceiling(_rayItems.Count / (double)(PageSize - 1)));

    private void TurnPage(int delta)
    {
        if (_rayItems.Count <= PageSize) return;
        _page = (_page + delta + PageCount) % PageCount;
        RefreshRays(animate: true, keepItems: true);
    }

    private void RefreshRays(bool animate, bool keepItems = false)
    {
        if (!keepItems) _rayItems = Matches();
        _rayLayer.Children.Clear();
        _bubbles.Clear();
        var paged = _rayItems.Count > PageSize;
        var perPage = paged ? PageSize - 1 : PageSize;
        if (_page >= PageCount) _page = 0;
        var items = _rayItems.Skip(_page * perPage).Take(perPage).Cast<ConnectionItem?>().ToList();
        if (paged) items.Add(null);

        var count = items.Count;
        if (count == 0)
        {
            ShowLabel("Не найдено", _search.Text.Trim());
            return;
        }

        // Веер вокруг иконки «Подключения»; когда лучей много — почти полный круг.
        var stepAngle = Math.Min(27, 360.0 / count);
        var start = _raysAngle - stepAngle * (count - 1) / 2;
        var fast = PerformanceProfile.ReducedEffects || !animate;
        for (var i = 0; i < count; i++)
        {
            var angle = start + i * stepAngle;
            var item = items[i];
            var from = Polar(angle, DiscR + 2);
            var to = Polar(angle, RayR - 30);
            var ray = new Line
            {
                X1 = from.X,
                Y1 = from.Y,
                X2 = fast ? to.X : from.X,
                Y2 = fast ? to.Y : from.Y,
                StrokeThickness = 1.3,
                Stroke = new LinearGradientBrush(WpfColor.FromArgb(0x10, 0xE1, 0x1D, 0x2E), WpfColor.FromArgb(0xA0, 0xE1, 0x1D, 0x2E),
                    new WpfPoint(from.X, from.Y), new WpfPoint(to.X, to.Y)) { MappingMode = BrushMappingMode.Absolute },
                IsHitTestVisible = false
            };
            _rayLayer.Children.Add(ray);

            var bubble = BuildBubble(item, i, paged && item is null ? $"Ещё · {_page + 1}/{PageCount}" : null);
            bubble.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var center = Polar(angle, RayR);
            Canvas.SetLeft(bubble, Math.Clamp(center.X - bubble.DesiredSize.Width / 2, 2, Size - bubble.DesiredSize.Width - 2));
            Canvas.SetTop(bubble, Math.Clamp(center.Y - bubble.DesiredSize.Height / 2, 2, Size - bubble.DesiredSize.Height - 2));
            _rayLayer.Children.Add(bubble);
            _bubbles.Add((item, bubble));

            if (!fast)
            {
                var delay = TimeSpan.FromMilliseconds(i * 14);
                var duration = new Duration(TimeSpan.FromMilliseconds(200));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                ray.BeginAnimation(Line.X2Property, new DoubleAnimation(from.X, to.X, duration) { BeginTime = delay, EasingFunction = ease });
                ray.BeginAnimation(Line.Y2Property, new DoubleAnimation(from.Y, to.Y, duration) { BeginTime = delay, EasingFunction = ease });
                var shift = new TranslateTransform(from.X - center.X, from.Y - center.Y);
                bubble.RenderTransform = shift;
                bubble.Opacity = 0;
                shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from.X - center.X, 0, duration) { BeginTime = delay, EasingFunction = ease });
                shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from.Y - center.Y, 0, duration) { BeginTime = delay, EasingFunction = ease });
                bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { BeginTime = delay });
            }
        }

        _selectedBubble = -1;
        if (_raysBySearch) SelectBubble(0);
        else ShowLabel("Подключения", paged ? $"стр. {_page + 1}/{PageCount} · колесо" : $"{_rayItems.Count} · 1–9 · печатайте");
    }

    private Border BuildBubble(ConnectionItem? item, int index, string? moreText)
    {
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (item is not null && index < 9 && !_raysBySearch)
        {
            var number = new TextBlock
            {
                Text = (index + 1).ToString(),
                FontSize = 10,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            number.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
            row.Children.Add(number);
        }

        if (item is not null)
        {
            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.Fill = item.IsFavorite ? new SolidColorBrush(Accent) : new SolidColorBrush(WpfColor.FromArgb(0x60, 0xFF, 0xFF, 0xFF));
            row.Children.Add(dot);
        }

        var text = new TextBlock
        {
            Text = item?.Name ?? moreText ?? "",
            FontSize = 11.5,
            MaxWidth = 96,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, item is null ? "MutedBrush" : "TextBrush");
        row.Children.Add(text);
        return new Border
        {
            Child = row,
            Height = 28,
            Padding = new Thickness(10, 0, 11, 0),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x1A, 0x1A, 0x1B)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            ToolTip = item is null ? null : $"{item.Name} · {item.Address}",
            IsHitTestVisible = false
        };
    }

    private void SelectBubble(int index)
    {
        if (index == _selectedBubble) return;
        if (_selectedBubble >= 0 && _selectedBubble < _bubbles.Count)
        {
            var old = _bubbles[_selectedBubble].Bubble;
            old.Background = new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x1A, 0x1A, 0x1B));
            old.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            old.Effect = null;
        }

        _selectedBubble = index;
        if (index < 0 || index >= _bubbles.Count) return;
        var (item, bubble) = _bubbles[index];
        bubble.Background = new SolidColorBrush(WpfColor.FromArgb(0xF5, 0x45, 0x14, 0x1A));
        bubble.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xE0, 0xE1, 0x1D, 0x2E));
        if (!PerformanceProfile.ReducedEffects)
        {
            bubble.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.75 };
        }

        if (item is null) ShowLabel("Ещё", $"стр. {_page + 1}/{PageCount}");
        else ShowLabel(item.Name, $"{item.Type} · Enter · правый щелчок — пароль");
    }

    private void ActivateBubble(int index, bool password)
    {
        if (index < 0 || index >= _bubbles.Count) return;
        var item = _bubbles[index].Item;
        if (item is null)
        {
            TurnPage(1);
            return;
        }

        var action = password ? _showPassword : _connect;
        if (action is null) return;
        Run(() => action(item));
    }

    // ---------- Клавиатура ----------

    private void OnSearchChanged()
    {
        var text = _search.Text.Trim();
        _query.Text = text;
        _query.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (text.Length > 0)
        {
            var connections = _items.FindIndex(s => s.Action.Key == "connections");
            if (!_raysOpen || !_raysBySearch)
            {
                OpenRays(connections >= 0 ? _items[connections].Angle : -90, bySearch: true);
            }
            else
            {
                _page = 0;
                RefreshRays(animate: false);
            }
        }
        else if (_raysOpen && _raysBySearch)
        {
            CloseRays();
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape:
                if (_search.Text.Length > 0) _search.Text = "";
                else if (_raysOpen) CloseRays();
                else HideMenu();
                e.Handled = true;
                return;
            case Key.Enter:
                if (_raysOpen && _bubbles.Count > 0) ActivateBubble(Math.Max(0, _selectedBubble), password: ctrl);
                else if (_hover >= 0) RunItem(_hover);
                e.Handled = true;
                return;
            case Key.Right or Key.Down or Key.Tab:
                Move(+1);
                e.Handled = true;
                return;
            case Key.Left or Key.Up:
                Move(-1);
                e.Handled = true;
                return;
            case Key.PageDown:
                TurnPage(1);
                e.Handled = true;
                return;
            case Key.PageUp:
                TurnPage(-1);
                e.Handled = true;
                return;
        }

        // 1–9, пока лучи открыты (не поиском): номер луча. Иначе цифры идут в поиск (IP-адреса).
        if (_raysOpen && !_raysBySearch && _search.Text.Length == 0 && !ctrl &&
            e.Key is >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9)
        {
            var n = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            if (n < _bubbles.Count && _bubbles[n].Item is not null) ActivateBubble(n, password: false);
            e.Handled = true;
        }
    }

    private void Move(int delta)
    {
        if (_raysOpen && _bubbles.Count > 0)
        {
            var next = _selectedBubble < 0 ? 0 : (_selectedBubble + delta + _bubbles.Count) % _bubbles.Count;
            SelectBubble(next);
            return;
        }

        if (_items.Count == 0) return;
        SetHover(_hover < 0 ? 0 : (_hover + delta + _items.Count) % _items.Count);
    }

    // ---------- Геометрия ----------

    private static WpfPoint Polar(double angleDeg, double r)
    {
        var a = angleDeg * Math.PI / 180;
        return new WpfPoint(C + r * Math.Cos(a), C + r * Math.Sin(a));
    }

    // ---------- Win32 ----------

    /// <summary>
    /// Окно открыто из низкоуровневого хука, а не по RegisterHotKey — Windows может не дать ему фокус.
    /// Временно присоединяемся к вводу активного окна, чтобы фокус (Esc, поиск печатью) достался меню.
    /// Никаких нажатий в чужие окна не отправляется.
    /// </summary>
    private static void ForceForeground(IntPtr handle)
    {
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == handle) return;
            var foreignThread = GetWindowThreadProcessId(foreground, out _);
            var ownThread = GetCurrentThreadId();
            var attached = foreignThread != 0 && foreignThread != ownThread && AttachThreadInput(ownThread, foreignThread, true);
            SetForegroundWindow(handle);
            if (attached) AttachThreadInput(ownThread, foreignThread, false);
        }
        catch
        {
        }
    }

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
