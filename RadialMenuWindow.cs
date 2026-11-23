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
using Path = System.Windows.Shapes.Path;

namespace DevCockpit;

/// <summary>
/// Иконка кругового меню. Key «connections» раскрывает подключения лучами. AltRun — правый щелчок.
/// Rays — свои лучи (2.3.3: активные проекты, важные заметки, активные задачи): раскрываются наведением,
/// щелчок по самой иконке выполняет Run.
/// </summary>
public sealed record RadialAction(string Key, string Title, string Icon, Action Run, string? Hint = null, int Badge = 0, Action? AltRun = null,
    IReadOnlyList<RadialRay>? Rays = null, string? RaysHint = null);

/// <summary>Узел луча: имя, действие (Enter / щелчок), правый щелчок, значок, выделение полужирным, текст для поиска.</summary>
public sealed record RadialRay(string Name, Action Run, Action? AltRun = null, string Icon = "nav-connections", bool Strong = false,
    string Search = "", string? Hint = null);

/// <summary>
/// 2.3.2: Dock — кольцо из одних иконок вокруг курсора, без фона и подложек (pie-меню).
/// Иконки вылетают из курсора по спирали; наведение — иконка растёт и загорается красным свечением,
/// остальные приглушаются, подпись — текстом в центре. «Подключения» раскрываются лучами наружу:
/// у каждого узла значок монитора и имя. Держите кнопку — кольцо открыто, отпустите над иконкой — выполнить;
/// короткое нажатие оставляет кольцо до щелчка или Esc. Печать — поиск подключений, 1–9 — номер,
/// колесо — страницы, Enter — подключиться, правый щелчок / Ctrl+Enter — пароль.
/// </summary>
public sealed class RadialMenuWindow : Window
{
    private const double Size = 820;       // 2.3.4: с запасом под подписи лучей (окно может выходить за край экрана)
    private const double C = Size / 2;
    private const double RingR = 80;       // центры иконок
    private const double GlyphSize = 25;
    private const double HostSize = 52;
    private const double HitR = 150;       // «взмах»: сектор продолжается за кольцом
    private const double RayR = 172;       // узлы подключений — дуга вокруг центра
    private const int PageSize = 9;
    private const double HoverScale = 1.35;
    private const double OpenStaggerMs = 16;
    private const double OpenDurationMs = 240;
    private const double CloseDurationMs = 120;
    private static readonly TimeSpan TapThreshold = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RaysDwell = TimeSpan.FromMilliseconds(200);

    private static readonly WpfColor Accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);
    private static readonly WpfColor AccentGlyph = WpfColor.FromRgb(0xFF, 0x3D, 0x4F);
    private static readonly WpfColor GlyphColor = WpfColor.FromRgb(0xF5, 0xF5, 0xF6);

    private sealed class RingItem
    {
        public required RadialAction Action { get; init; }
        public required Grid Host { get; init; }          // позиция, вылет, прозрачность появления
        public required Grid Body { get; init; }          // тёмный ореол, приглушение, увеличение
        public required FrameworkElement Glyph { get; init; }
        public required ScaleTransform Spin { get; init; }
        public required ScaleTransform Hover { get; init; }
        public double Angle { get; set; }
    }

    private sealed class RayNode
    {
        public RadialRay? Item { get; init; }
        public required Line Line { get; init; }
        public required StackPanel Node { get; init; }
        public required TextBlock Name { get; init; }
        public Rect Bounds { get; set; }
        public int Side { get; init; }
        public double Right { get; init; }
    }

    private readonly Canvas _root = new() { Width = Size, Height = Size };
    private readonly Canvas _ringLayer = new() { Width = Size, Height = Size };
    private readonly Canvas _rayLayer = new() { Width = Size, Height = Size };
    private readonly Ellipse _hitDisc = new();
    private readonly WpfTextBox _search = new();
    private readonly StackPanel _center = new();
    private readonly TextBlock _centerTitle = new();
    private readonly TextBlock _centerHint = new();
    private readonly Path _arc = new();
    private readonly RotateTransform _arcRotate = new(0, C, C);
    private readonly List<RingItem> _items = new();
    private readonly List<RayNode> _nodes = new();
    private readonly DispatcherTimer _dwell = new() { Interval = RaysDwell };

    private IReadOnlyList<RadialAction> _actions = [];
    private IReadOnlyList<RadialRay> _connectionRays = [];
    private List<RadialRay> _rayItems = [];
    private int _rayOwner = -1;
    private double _rightRoom = Size;
    private double _leftRoom = Size;
    private int _hover = -1;
    private int _selectedNode = -1;
    private int _page;
    private bool _raysOpen;
    private bool _raysBySearch;
    private bool _fanRight = true;
    private double _startAngle;
    private bool _closing;
    private bool _running;
    private bool _holding;
    private DateTime _shownAt;
    private Rect _work = new(0, 0, Size, Size);

    // Анимация появления / схлопывания — по кадрам (CompositionTarget.Rendering), каждый раз с нуля.
    private enum Phase { None, WaitingFirstFrame, Opening, Collapsing }
    private Phase _phase;
    private int _framesSeen;
    private DateTime _phaseStart;
    private Action? _afterCollapse;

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
        UseLayoutRounding = false;

        // Фона нет. Почти прозрачный круг (альфа 1/255) только ловит мышь для «взмаха» к иконке.
        _hitDisc.Fill = new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0));
        SetHitRadius(HitR);
        _root.Children.Add(_hitDisc);
        _root.Children.Add(BuildArc());
        _root.Children.Add(_rayLayer);
        _root.Children.Add(_ringLayer);
        _root.Children.Add(BuildCenter());

        // Невидимое поле: печать сразу ищет подключения, текст запроса — в центре кольца.
        _search.Width = 1;
        _search.Height = 1;
        _search.Opacity = 0;
        _search.BorderThickness = new Thickness(0);
        Canvas.SetLeft(_search, C);
        Canvas.SetTop(_search, C);
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск подключения");
        _root.Children.Add(_search);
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
            if (HasRays(_hover) && !(_raysOpen && _rayOwner == _hover)) OpenRays(_hover, bySearch: false);
        };
        Deactivated += (_, _) => { if (!_closing && !_running && !_holding) HideMenu(); };
        Closing += (_, _) =>
        {
            _closing = true;
            StopFrames();
        };
    }

    public bool IsShown => IsVisible && _phase != Phase.Collapsing;

    public bool IsHolding => _holding;

    public void Configure(IReadOnlyList<RadialAction> actions, IReadOnlyList<ConnectionItem> connections,
        Action<ConnectionItem> connect, Action<ConnectionItem> showPassword)
    {
        var hover = _hover;
        _actions = actions;
        _connectionRays = connections
            .Select(c => new RadialRay(c.Name, () => connect(c), () => showPassword(c), "nav-connections", c.IsFavorite,
                $"{c.Name} {c.Address} {c.Tags}", "Enter · правый щелчок — пароль"))
            .ToList();
        var owner = _rayOwner;
        BuildRing();
        _rayOwner = owner >= 0 && owner < _items.Count ? owner : -1;
        if (_raysOpen && _rayOwner < 0) CloseRays();
        if (_raysOpen) RefreshRays(animate: false);
        if (hover >= 0 && hover < _items.Count) SetHover(hover, force: true);
    }

    // ---------- Показ ----------

    /// <param name="hold">Открыто удержанием кнопки: отпускание над иконкой выполнит её.</param>
    public void ShowAtCursor(bool hold = false)
    {
        if (_phase == Phase.Collapsing)
        {
            StopFrames();
            _afterCollapse = null;
            Hide();
        }

        _search.Text = "";
        CloseRays();
        SetHover(-1, force: true);
        _holding = hold;
        _shownAt = DateTime.UtcNow;
        _rayLayer.Opacity = 1;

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
                    var dpi = w / Size;
                    var work = info.Work;
                    // Кольцо целиком на экране; по вертикали — ещё и место под веер подключений.
                    var keepX = (int)Math.Ceiling((RingR + 34) * dpi);
                    var keepY = (int)Math.Min((RayR + 24) * dpi, (work.Bottom - work.Top) / 2.0);
                    var cx = Math.Clamp(cursor.X, work.Left + keepX, Math.Max(work.Left + keepX, work.Right - keepX));
                    var cy = Math.Clamp(cursor.Y, work.Top + keepY, Math.Max(work.Top + keepY, work.Bottom - keepY));
                    var left = cx - w / 2;
                    var top = cy - h / 2;
                    SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

                    // Рабочая область в координатах меню: веер — в ту сторону, где есть место.
                    _work = new Rect((work.Left - left) / dpi, (work.Top - top) / dpi, (work.Right - work.Left) / dpi, (work.Bottom - work.Top) / dpi);
                    var rightRoom = _work.Right - C;
                    var leftRoom = C - _work.Left;
                    const double need = RayR + NodeReserve;
                    _fanRight = rightRoom >= need || rightRoom >= leftRoom;
                    _rightRoom = rightRoom;
                    _leftRoom = leftRoom;
                }
            }
        }

        // «Подключения» — со стороны веера, чтобы лучи шли наружу, а не через кольцо.
        _startAngle = _fanRight ? 0 : 180;
        LayoutAngles();

        _closing = false;
        foreach (var it in _items)
        {
            it.Host.Opacity = 0;
            PlaceItem(it, it.Angle, 0);
        }

        Show();
        ForceForeground(handle);
        Activate();
        Keyboard.Focus(_search);

        // Анимация стартует после первого настоящего кадра окна — иначе слоистое окно успевает
        // показаться уже в конечном состоянии (так было в 2.3.1).
        StartFrames(Phase.WaitingFirstFrame);
    }

    /// <summary>Кнопку вызова отпустили.</summary>
    public void TriggerReleased()
    {
        if (!IsShown || !_holding) return;
        _holding = false;
        if (DateTime.UtcNow - _shownAt < TapThreshold) return; // короткое нажатие — кольцо остаётся

        var p = CursorInRoot();
        if (NodeAt(p) is { } node)
        {
            ActivateNode(node, password: false);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0)
        {
            if (_items[index].Action.Key == "connections")
            {
                if (!_raysOpen || _rayOwner != index) OpenRays(index, bySearch: false);
                return; // лучи остаются — выбор щелчком, цифрой или Enter
            }

            Run(_items[index].Action.Run);
            return;
        }

        if (_raysOpen) return;
        HideMenu();
    }

    /// <summary>Щелчок где-то на экране (из хука мыши): мимо кольца и лучей — закрыть.</summary>
    public void MouseDownAt(int screenX, int screenY)
    {
        if (!IsShown) return;
        WpfPoint p;
        try
        {
            p = _root.PointFromScreen(new WpfPoint(screenX, screenY));
        }
        catch
        {
            return;
        }

        var inside = NodeAt(p) is not null || Distance(p) <= (_raysOpen ? RingR + 40 : HitR);
        if (!inside) HideMenu();
    }

    /// <summary>Быстро схлопнуть кольцо в центр и скрыть окно.</summary>
    public void HideMenu() => Collapse(null);

    private void Collapse(Action? after)
    {
        _dwell.Stop();
        _holding = false;
        if (!IsVisible)
        {
            after?.Invoke();
            return;
        }

        if (_phase == Phase.Collapsing)
        {
            if (after is not null) _afterCollapse += after;
            return;
        }

        _afterCollapse = after;
        if (PerformanceProfile.ReducedEffects)
        {
            FinishCollapse();
            return;
        }

        _rayLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(90)));
        _arc.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(80)));
        _center.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(80)));
        StartFrames(Phase.Collapsing);
    }

    private void FinishCollapse()
    {
        StopFrames();
        _phase = Phase.None;
        Hide();
        _rayLayer.BeginAnimation(OpacityProperty, null);
        _arc.BeginAnimation(OpacityProperty, null);
        _center.BeginAnimation(OpacityProperty, null);
        _rayLayer.Opacity = 1;
        _center.Opacity = 1;
        CloseRays();
        var after = _afterCollapse;
        _afterCollapse = null;
        after?.Invoke();
    }

    private void Run(Action action)
    {
        _running = true;
        try
        {
            // Действие — сразу после того, как кольцо исчезнет (скриншот не должен его захватить).
            Collapse(() => Dispatcher.BeginInvoke(action, DispatcherPriority.Background));
        }
        finally
        {
            _running = false;
        }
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

    // ---------- Кадры анимации ----------

    private void StartFrames(Phase phase)
    {
        _phase = phase;
        _framesSeen = 0;
        _phaseStart = DateTime.UtcNow;
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopFrames() => CompositionTarget.Rendering -= OnFrame;

    private void OnFrame(object? sender, EventArgs e)
    {
        switch (_phase)
        {
            case Phase.WaitingFirstFrame:
                if (++_framesSeen < 2) return;
                if (PerformanceProfile.ReducedEffects)
                {
                    ApplyOpenProgress(10_000);
                    StopFrames();
                    _phase = Phase.None;
                    OnMouseMove(CursorInRoot());
                    return;
                }

                _phase = Phase.Opening;
                _phaseStart = DateTime.UtcNow;
                ApplyOpenProgress(0);
                return;
            case Phase.Opening:
            {
                var elapsed = (DateTime.UtcNow - _phaseStart).TotalMilliseconds;
                if (ApplyOpenProgress(elapsed))
                {
                    StopFrames();
                    _phase = Phase.None;
                    // Иконка под курсором (если меню сдвинуто от края экрана).
                    OnMouseMove(CursorInRoot());
                }

                return;
            }
            case Phase.Collapsing:
            {
                var t = Math.Clamp((DateTime.UtcNow - _phaseStart).TotalMilliseconds / CloseDurationMs, 0, 1);
                var e2 = t * t;
                foreach (var it in _items)
                {
                    PlaceItem(it, it.Angle + 35 * e2, RingR * (1 - 0.85 * e2));
                    it.Spin.ScaleX = it.Spin.ScaleY = 1 - 0.6 * e2;
                    it.Host.Opacity = 1 - t;
                }

                if (t >= 1) FinishCollapse();
                return;
            }
            default:
                StopFrames();
                return;
        }
    }

    /// <summary>Кадр появления: иконки вылетают из курсора по спирали каскадом. true — закончено.</summary>
    private bool ApplyOpenProgress(double elapsedMs)
    {
        var done = true;
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var t = Math.Clamp((elapsedMs - i * OpenStaggerMs) / OpenDurationMs, 0, 1);
            if (t < 1) done = false;
            var back = BackOut(t, 1.25);
            var cubic = 1 - Math.Pow(1 - t, 3);
            PlaceItem(it, it.Angle - 95 * (1 - cubic), RingR * back);
            var s = 0.3 + 0.7 * back;
            it.Spin.ScaleX = it.Spin.ScaleY = s;
            it.Host.Opacity = Math.Min(1, t * 2.4);
        }

        return done;
    }

    private static double BackOut(double t, double s)
    {
        var x = t - 1;
        return 1 + (s + 1) * x * x * x + s * x * x;
    }

    // ---------- Центр и индикатор направления ----------

    private FrameworkElement BuildCenter()
    {
        _center.Width = 128;
        _center.IsHitTestVisible = false;
        _center.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.95 };
        _centerTitle.FontSize = 13;
        _centerTitle.FontWeight = FontWeights.SemiBold;
        _centerTitle.Foreground = new SolidColorBrush(GlyphColor);
        _centerTitle.TextAlignment = TextAlignment.Center;
        _centerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _centerHint.FontSize = 10.5;
        _centerHint.Foreground = new SolidColorBrush(WpfColor.FromRgb(0xC4, 0xC4, 0xC8));
        _centerHint.TextAlignment = TextAlignment.Center;
        _centerHint.TextWrapping = TextWrapping.Wrap;
        _centerHint.MaxHeight = 30;
        _centerHint.Margin = new Thickness(0, 1, 0, 0);
        _center.Children.Add(_centerTitle);
        _center.Children.Add(_centerHint);
        _center.SizeChanged += (_, _) => PlaceCenter();
        return _center;
    }

    private void PlaceCenter()
    {
        Canvas.SetLeft(_center, C - _center.Width / 2);
        Canvas.SetTop(_center, C - (_center.ActualHeight > 0 ? _center.ActualHeight : 18) / 2);
    }

    private void SetCenter(string? title, string? hint, bool accent = false)
    {
        _centerTitle.Text = title ?? "";
        _centerTitle.Foreground = new SolidColorBrush(accent ? AccentGlyph : GlyphColor);
        _centerHint.Text = hint ?? "";
        _centerHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
        _center.Measure(new System.Windows.Size(_center.Width, double.PositiveInfinity));
        Canvas.SetLeft(_center, C - _center.Width / 2);
        Canvas.SetTop(_center, C - _center.DesiredSize.Height / 2);
    }

    /// <summary>Тонкая светящаяся дуга у центра — показывает направление к выбранной иконке.</summary>
    private FrameworkElement BuildArc()
    {
        const double r = 50;
        const double half = 16;
        var a0 = -half * Math.PI / 180;
        var a1 = half * Math.PI / 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new WpfPoint(C + r * Math.Cos(a0), C + r * Math.Sin(a0)), false, false);
            ctx.ArcTo(new WpfPoint(C + r * Math.Cos(a1), C + r * Math.Sin(a1)), new System.Windows.Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
        }

        g.Freeze();
        _arc.Data = g;
        _arc.Stroke = new SolidColorBrush(WpfColor.FromArgb(0xD0, 0xFF, 0x3D, 0x4F));
        _arc.StrokeThickness = 2.4;
        _arc.StrokeStartLineCap = PenLineCap.Round;
        _arc.StrokeEndLineCap = PenLineCap.Round;
        _arc.IsHitTestVisible = false;
        _arc.Opacity = 0;
        _arc.RenderTransform = _arcRotate;
        _arc.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
        return _arc;
    }

    private void PointArc(double? angle)
    {
        var animate = IsVisible && !PerformanceProfile.ReducedEffects;
        if (angle is null)
        {
            if (animate) _arc.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(100)));
            else { _arc.BeginAnimation(OpacityProperty, null); _arc.Opacity = 0; }
            return;
        }

        // Кратчайший поворот к новой иконке.
        var current = _arcRotate.Angle;
        var target = angle.Value;
        while (target - current > 180) target -= 360;
        while (target - current < -180) target += 360;
        if (animate && _arc.Opacity > 0.05)
        {
            _arcRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            _arcRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _arcRotate.Angle = target;
        }

        if (animate) _arc.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
        else { _arc.BeginAnimation(OpacityProperty, null); _arc.Opacity = 1; }
    }

    // ---------- Кольцо иконок ----------

    private void BuildRing()
    {
        _ringLayer.Children.Clear();
        _items.Clear();
        _hover = -1;
        foreach (var action in _actions)
        {
            var glyph = UiIconFactory.CreateInherit(action.Icon, GlyphSize);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            var body = new Grid { Width = HostSize, Height = HostSize, RenderTransformOrigin = new WpfPoint(0.5, 0.5) };
            // Мягкий тёмный ореол по контуру глифа — читается и на светлом, и на тёмном фоне. Подложки нет.
            body.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 9, ShadowDepth = 0, Opacity = 0.9 };
            body.Children.Add(glyph);
            if (action.Badge > 0)
            {
                body.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Accent),
                    CornerRadius = new CornerRadius(7),
                    MinWidth = 14,
                    Height = 14,
                    Padding = new Thickness(3, 0, 3, 0),
                    Margin = new Thickness(0, 5, 5, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = action.Badge > 99 ? "99+" : action.Badge.ToString(),
                        FontSize = 9,
                        FontWeight = FontWeights.Bold,
                        Foreground = System.Windows.Media.Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            var hover = new ScaleTransform(1, 1);
            body.RenderTransform = hover;
            var spin = new ScaleTransform(1, 1);
            var host = new Grid
            {
                Width = HostSize,
                Height = HostSize,
                IsHitTestVisible = false,
                RenderTransformOrigin = new WpfPoint(0.5, 0.5),
                RenderTransform = spin
            };
            host.Children.Add(body);
            var item = new RingItem { Action = action, Host = host, Body = body, Glyph = glyph, Spin = spin, Hover = hover };
            SetGlyphState(item, hovered: false);
            _ringLayer.Children.Add(host);
            _items.Add(item);
        }

        LayoutAngles();
        foreach (var it in _items) PlaceItem(it, it.Angle, RingR);
    }

    private void LayoutAngles()
    {
        var step = 360.0 / Math.Max(1, _items.Count);
        for (var i = 0; i < _items.Count; i++) _items[i].Angle = _startAngle + i * step;
    }

    private static void PlaceItem(RingItem it, double angle, double r)
    {
        var pos = Polar(angle, r);
        Canvas.SetLeft(it.Host, pos.X - HostSize / 2);
        Canvas.SetTop(it.Host, pos.Y - HostSize / 2);
    }

    private static void SetGlyphState(RingItem it, bool hovered)
    {
        if (hovered)
        {
            it.Body.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new SolidColorBrush(AccentGlyph));
            it.Glyph.Effect = PerformanceProfile.ReducedEffects
                ? null
                : new DropShadowEffect { Color = AccentGlyph, BlurRadius = 16, ShadowDepth = 0, Opacity = 1 };
        }
        else
        {
            it.Body.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new SolidColorBrush(GlyphColor));
            it.Glyph.Effect = null;
        }
    }

    private void SetHover(int index, bool force = false)
    {
        if (index == _hover && !force) return;
        _hover = index;
        _dwell.Stop();
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var active = i == index || (_raysOpen && i == _rayOwner);
            SetGlyphState(it, active);
            AnimateScale(it.Hover, i == index ? HoverScale : active && _raysOpen ? 1.15 : 1);
            System.Windows.Controls.Panel.SetZIndex(it.Host, i == index ? 10 : 0);
            // Остальные приглушаются; при открытых лучах — сильнее.
            var dim = _raysOpen ? (active ? 1 : 0.32) : index >= 0 && i != index ? 0.6 : 1;
            AnimateOpacity(it.Body, dim);
        }

        if (index >= 0 && index < _items.Count)
        {
            var s = _items[index];
            PointArc(s.Angle);
            var isOwner = _raysOpen && index == _rayOwner;
            if (_raysOpen && !isOwner && !_raysBySearch)
            {
                CloseRays(); // снова вызовет SetHover — уже с закрытыми лучами
                return;
            }

            if (!isOwner) SetCenter(s.Action.Title, s.Action.Hint);
            if (!_raysOpen && HasRays(index)) _dwell.Start();
        }
        else if (!_raysOpen)
        {
            PointArc(null);
            SetCenter(null, null);
        }
    }

    private void AnimateScale(ScaleTransform scale, double to)
    {
        if (!IsVisible || PerformanceProfile.ReducedEffects)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = scale.ScaleY = to;
            return;
        }

        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(150)) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void AnimateOpacity(UIElement element, double to)
    {
        if (!IsVisible || PerformanceProfile.ReducedEffects)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = to;
            return;
        }

        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)));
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
        // Весь сектор — цель (Фиттс). Пока лучи закрыты, сектор продолжается за кольцом — можно «махнуть».
        if (d < 26 || d > (_raysOpen ? RingR + 30 : HitR)) return -1;
        var angle = Math.Atan2(p.Y - C, p.X - C) * 180 / Math.PI;
        var step = 360.0 / _items.Count;
        var rel = (angle - _startAngle + step / 2) % 360;
        if (rel < 0) rel += 360;
        var index = (int)(rel / step) % _items.Count;
        if (_raysOpen)
        {
            // Лучи открыты: путь мыши к узлу может пересечь кольцо — иконка срабатывает только «в упор».
            var center = Polar(_items[index].Angle, RingR);
            var dx = p.X - center.X;
            var dy = p.Y - center.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > 26) return -1;
        }

        return index;
    }

    private void OnMouseMove(WpfPoint p)
    {
        if (_phase is Phase.Collapsing) return;
        if (NodeAt(p) is { } node)
        {
            SelectNode(node);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0 || !_raysOpen) SetHover(index);
    }

    private int? NodeAt(WpfPoint p)
    {
        for (var i = 0; i < _nodes.Count; i++)
        {
            var b = _nodes[i].Bounds;
            if (p.X >= b.Left - 6 && p.X <= b.Right + 6 && p.Y >= b.Top - 6 && p.Y <= b.Bottom + 6) return i;
        }

        return null;
    }

    private void OnClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (NodeAt(p) is { } node)
        {
            ActivateNode(node, password: false);
            return;
        }

        var index = ItemAt(p);
        if (index >= 0)
        {
            RunItem(index);
            return;
        }

        if (Distance(p) > (_raysOpen ? RingR + 40 : HitR - 4)) HideMenu();
    }

    private void OnRightClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (NodeAt(p) is { } node)
        {
            ActivateNode(node, password: true);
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
            if (_raysOpen && !_raysBySearch && _rayOwner == index) CloseRays();
            else OpenRays(index, bySearch: false);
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

    private int ConnectionsIndex => _items.FindIndex(i => i.Action.Key == "connections");

    private IReadOnlyList<RadialRay>? RaysOf(int index) =>
        index < 0 || index >= _items.Count ? null
        : _items[index].Action.Key == "connections" ? _connectionRays
        : _items[index].Action.Rays;

    /// <summary>Есть что раскрыть лучами. У «Подключений» — всегда (пустой список покажет «не найдено»).</summary>
    private bool HasRays(int index) =>
        index >= 0 && index < _items.Count && (_items[index].Action.Key == "connections" || RaysOf(index) is { Count: > 0 });

    private void OpenRays(int owner, bool bySearch)
    {
        _dwell.Stop();
        if (owner < 0 || owner >= _items.Count) return;
        if (_raysOpen) CloseRays();
        _dwell.Stop();
        _rayOwner = owner;
        _raysOpen = true;
        _raysBySearch = bySearch;
        _page = 0;
        SetHitRadius(C);
        RefreshRays(animate: true);
        SetHover(_hover, force: true);
    }

    private void CloseRays()
    {
        var wasOpen = _raysOpen;
        _raysOpen = false;
        _raysBySearch = false;
        _rayOwner = -1;
        _rayLayer.Children.Clear();
        _nodes.Clear();
        _selectedNode = -1;
        SetHitRadius(HitR);
        if (wasOpen) SetHover(_hover, force: true);
    }

    private List<RadialRay> Matches()
    {
        var query = _search.Text.Trim();
        if (!_raysBySearch || query.Length == 0) return (RaysOf(_rayOwner) ?? []).ToList();
        return _connectionRays
            .Where(c => c.Search.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Веер — в сторону иконки-владельца (лучи не идут через кольцо); если там нет места — в другую.</summary>
    /// <summary>Желаемая сторона веера — со стороны иконки; хватит ли места, решает <see cref="RayLayout"/>.</summary>
    private int PreferredSide(double angle)
    {
        var cos = Math.Cos(angle * Math.PI / 180);
        return cos > 0.2 || (cos >= -0.2 && _fanRight) ? 1 : -1;
    }

    private const double NodeReserve = 200;   // типичная ширина узла: значок + имя + номер
    private const double NameMaxWidth = 150;
    private const double NodeHeight = 20;

    /// <summary>Ширина узла с запасом на полужирное начертание при наведении.</summary>
    private double MeasureNode(RadialRay? item, int index, string? moreText)
    {
        var (node, name) = BuildNode(item, index, 1, moreText);
        name.FontWeight = FontWeights.SemiBold;
        node.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(node.DesiredSize.Width) + 2;
    }

    private int PerPage => _rayItems.Count > PageSize ? PageSize - 1 : PageSize;

    private int PageCount => Math.Max(1, (int)Math.Ceiling(_rayItems.Count / (double)PerPage));

    private void TurnPage(int delta)
    {
        if (_rayItems.Count <= PageSize) return;
        _page = (_page + delta + PageCount) % PageCount;
        RefreshRays(animate: true, keepItems: true);
    }

    /// <summary>
    /// Узлы — на дуге вокруг центра со стороны «Подключений», с равным шагом по высоте (имена не налезают друг
    /// на друга); лучи идут от иконки «Подключения» к узлам и вырастают каскадом.
    /// </summary>
    private void RefreshRays(bool animate, bool keepItems = false)
    {
        if (!keepItems) _rayItems = Matches();
        _rayLayer.Children.Clear();
        _nodes.Clear();
        if (_page >= PageCount) _page = 0;
        var paged = _rayItems.Count > PageSize;
        var items = _rayItems.Skip(_page * PerPage).Take(PerPage).Cast<RadialRay?>().ToList();
        if (paged) items.Add(null);

        var count = items.Count;
        if (count == 0)
        {
            SetCenter(_search.Text.Trim(), "не найдено", accent: true);
            return;
        }

        var ownerItem = _rayOwner >= 0 && _rayOwner < _items.Count ? _items[_rayOwner] : null;
        var source = ownerItem is not null ? Polar(ownerItem.Angle, RingR) : new WpfPoint(C, C);
        var preferred = ownerItem is not null ? PreferredSide(ownerItem.Angle) : _fanRight ? 1 : -1;
        var fast = PerformanceProfile.ReducedEffects || !animate || !IsVisible;

        // 2.3.4: сначала настоящая ширина подписей, потом раскладка в пределах экрана (и окна меню).
        string? MoreText(RadialRay? item) => paged && item is null ? $"Ещё · {_page + 1}/{PageCount}" : null;
        var widths = items.Select((item, i) => MeasureNode(item, i, MoreText(item))).ToList();
        var layout = RayLayout.Compute(C, C,
            Math.Max(_work.Left, 2), Math.Max(_work.Top, 2), Math.Min(_work.Right, Size - 2), Math.Min(_work.Bottom, Size - 2),
            source.Y, preferred, widths, NodeHeight, RingR, RayR);
        var side = layout.Side;

        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            var place = layout.Places[i];
            var anchor = new WpfPoint(place.AnchorX, place.AnchorY);

            var dirX = anchor.X - source.X;
            var dirY = anchor.Y - source.Y;
            var len = Math.Max(1, Math.Sqrt(dirX * dirX + dirY * dirY));
            var from = new WpfPoint(source.X + dirX / len * 22, source.Y + dirY / len * 22);
            var to = new WpfPoint(anchor.X - dirX / len * 6, anchor.Y - dirY / len * 6);
            var line = new Line
            {
                X1 = from.X,
                Y1 = from.Y,
                X2 = fast ? to.X : from.X,
                Y2 = fast ? to.Y : from.Y,
                StrokeThickness = 1.1,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            StyleRay(line, false, from, to);
            _rayLayer.Children.Add(line);

            var (node, name) = BuildNode(item, i, side, MoreText(item));
            // Места меньше, чем нужно, — сокращается только имя (многоточием), узел не выходит за край.
            var overflow = widths[i] - place.Width;
            if (overflow > 0) name.MaxWidth = Math.Max(24, NameMaxWidth - overflow);
            node.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var h = node.DesiredSize.Height;
            var w = place.Width;
            // Узел прижат к концу луча: справа — от него вправо, слева — от него влево.
            var left = side > 0 ? place.Left : place.Left + place.Width - Math.Min(place.Width, node.DesiredSize.Width);
            var topY = anchor.Y - h / 2;
            Canvas.SetLeft(node, left);
            Canvas.SetTop(node, topY);
            _rayLayer.Children.Add(node);
            _nodes.Add(new RayNode { Item = item, Line = line, Node = node, Name = name, Side = side, Right = place.Left + place.Width,
                Bounds = new Rect(place.Left, topY, w, h) });

            if (!fast)
            {
                var delay = TimeSpan.FromMilliseconds(i * 18);
                var duration = new Duration(TimeSpan.FromMilliseconds(190));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                line.BeginAnimation(Line.X2Property, new DoubleAnimation(from.X, to.X, duration) { BeginTime = delay, EasingFunction = ease });
                line.BeginAnimation(Line.Y2Property, new DoubleAnimation(from.Y, to.Y, duration) { BeginTime = delay, EasingFunction = ease });
                var shift = new TranslateTransform(-side * 14, 0);
                node.RenderTransform = shift;
                node.Opacity = 0;
                var nodeDelay = delay + TimeSpan.FromMilliseconds(70);
                shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-side * 14, 0, duration) { BeginTime = nodeDelay, EasingFunction = ease });
                node.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { BeginTime = nodeDelay });
            }
        }

        _selectedNode = -1;
        if (_raysBySearch)
        {
            SelectNode(0);
            SetCenter(_search.Text.Trim(), $"найдено: {_rayItems.Count}", accent: true);
        }
        else
        {
            var title = ownerItem?.Action.Title ?? "Подключения";
            var hint = ownerItem?.Action.RaysHint ?? (ownerItem?.Action.Key == "connections" ? "1–9 · печатайте" : "1–9 · Enter");
            SetCenter(title, paged ? $"стр. {_page + 1}/{PageCount} · колесо" : hint);
        }
    }

    private static void StyleRay(Line line, bool hot, WpfPoint from, WpfPoint to)
    {
        if (hot)
        {
            line.Stroke = new LinearGradientBrush(WpfColor.FromArgb(0x50, 0xFF, 0x3D, 0x4F), WpfColor.FromArgb(0xF0, 0xFF, 0x3D, 0x4F), from, to) { MappingMode = BrushMappingMode.Absolute };
            line.StrokeThickness = 1.7;
            line.Effect = PerformanceProfile.ReducedEffects ? null : new DropShadowEffect { Color = AccentGlyph, BlurRadius = 10, ShadowDepth = 0, Opacity = 1 };
        }
        else
        {
            // Серый полупрозрачный луч виден и на светлом, и на тёмном фоне.
            line.Stroke = new LinearGradientBrush(WpfColor.FromArgb(0x18, 0xB8, 0xB8, 0xC0), WpfColor.FromArgb(0x90, 0xB8, 0xB8, 0xC0), from, to) { MappingMode = BrushMappingMode.Absolute };
            line.StrokeThickness = 1.1;
            line.Effect = null;
        }
    }

    private (StackPanel Node, TextBlock Name) BuildNode(RadialRay? item, int index, int side, string? moreText)
    {
        var node = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, IsHitTestVisible = false };
        node.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new SolidColorBrush(GlyphColor));
        node.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 7, ShadowDepth = 0, Opacity = 0.95 };
        var parts = new List<UIElement>();
        var icon = UiIconFactory.CreateInherit(item is null ? "more" : item.Icon, 14);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = side > 0 ? new Thickness(0, 0, 7, 0) : new Thickness(7, 0, 0, 0);
        var name = new TextBlock
        {
            Text = item?.Name ?? moreText ?? "",
            FontSize = 12.5,
            FontWeight = item?.Strong == true ? FontWeights.SemiBold : FontWeights.Normal,
            MaxWidth = NameMaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var number = new TextBlock
        {
            Text = item is not null && index < 9 && !_raysBySearch ? (index + 1).ToString() : "",
            FontSize = 10,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = side > 0 ? new Thickness(7, 1, 0, 0) : new Thickness(0, 1, 7, 0)
        };
        if (side > 0)
        {
            node.Children.Add(icon);
            node.Children.Add(name);
            if (number.Text.Length > 0) node.Children.Add(number);
        }
        else
        {
            if (number.Text.Length > 0) node.Children.Add(number);
            node.Children.Add(name);
            node.Children.Add(icon);
        }

        if (item is not null) node.ToolTip = item.Name;
        return (node, name);
    }

    private void SelectNode(int index)
    {
        if (index == _selectedNode) return;
        if (_selectedNode >= 0 && _selectedNode < _nodes.Count) StyleNode(_nodes[_selectedNode], false);
        _selectedNode = index;
        if (index < 0 || index >= _nodes.Count) return;
        var n = _nodes[index];
        StyleNode(n, true);
        if (n.Item is null) SetCenter("Ещё", $"стр. {_page + 1}/{PageCount}");
        else if (!_raysBySearch) SetCenter(n.Item.Name, n.Item.Hint ?? "Enter — открыть");
    }

    private static void StyleNode(RayNode n, bool hot)
    {
        var from = new WpfPoint(n.Line.X1, n.Line.Y1);
        var to = new WpfPoint(n.Line.X2, n.Line.Y2);
        StyleRay(n.Line, hot, from, to);
        n.Node.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new SolidColorBrush(hot ? AccentGlyph : GlyphColor));
        n.Node.Effect = hot && !PerformanceProfile.ReducedEffects
            ? new DropShadowEffect { Color = AccentGlyph, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.85 }
            : new DropShadowEffect { Color = Colors.Black, BlurRadius = 7, ShadowDepth = 0, Opacity = 0.95 };
        n.Name.Foreground = new SolidColorBrush(hot ? AccentGlyph : GlyphColor);
        // Наведённое имя — полужирным (ширина под него заложена при раскладке, не обрежется).
        n.Name.FontWeight = hot || n.Item?.Strong == true ? FontWeights.SemiBold : FontWeights.Normal;
        if (n.Side < 0)
        {
            n.Node.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(n.Node, n.Right - Math.Min(n.Bounds.Width, n.Node.DesiredSize.Width));
        }
    }

    private void ActivateNode(int index, bool password)
    {
        if (index < 0 || index >= _nodes.Count) return;
        var item = _nodes[index].Item;
        if (item is null)
        {
            TurnPage(1);
            return;
        }

        var action = password ? item.AltRun : item.Run;
        if (action is null) return;
        Run(action);
    }

    // ---------- Клавиатура ----------

    private void OnSearchChanged()
    {
        var text = _search.Text.Trim();
        if (text.Length > 0)
        {
            if (!_raysOpen || !_raysBySearch) OpenRays(ConnectionsIndex, bySearch: true);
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
                if (_raysOpen && _nodes.Count > 0) ActivateNode(Math.Max(0, _selectedNode), password: ctrl);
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

        // 1–9, пока лучи открыты (не поиском): номер узла. Иначе цифры идут в поиск (IP-адреса).
        if (_raysOpen && !_raysBySearch && _search.Text.Length == 0 && !ctrl &&
            e.Key is >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9)
        {
            var n = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            if (n < _nodes.Count && _nodes[n].Item is not null) ActivateNode(n, password: false);
            e.Handled = true;
        }
    }

    private void Move(int delta)
    {
        if (_raysOpen && _nodes.Count > 0)
        {
            var next = _selectedNode < 0 ? 0 : (_selectedNode + delta + _nodes.Count) % _nodes.Count;
            SelectNode(next);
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
