using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using static DevCockpit.DockGeometry;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace DevCockpit;

/// <summary>
/// Пункт колеса Dock. Key «connections» раскрывает подключения внешним кольцом. AltRun — правый щелчок.
/// Rays — пункты внешнего кольца (активные проекты, важные заметки, активные задачи): раскрываются наведением,
/// щелчок по самой дольке выполняет Run.
/// </summary>
public sealed record RadialAction(string Key, string Title, string Icon, Action Run, string? Hint = null, int Badge = 0, Action? AltRun = null,
    IReadOnlyList<RadialRay>? Rays = null, string? RaysHint = null);

/// <summary>
/// Долька внешнего кольца: имя, действие (Enter / щелчок), правый щелчок, значок, выделение, текст для поиска,
/// подсказка в центре и короткая метка под именем (RDP / AnyDesk).
/// </summary>
public sealed record RadialRay(string Name, Action Run, Action? AltRun = null, string Icon = "nav-connections", bool Strong = false,
    string Search = "", string? Hint = null, string? Tag = null);

/// <summary>
/// 2.4.0: Dock — колесо из долек в стиле TapWheel в гамме WideS: тёмный полупрозрачный диск, 8 долек с зазорами
/// вокруг центрального круга с красной обводкой; наведённая долька заливается красным градиентом со свечением.
/// Подпункты (подключения, задачи, заметки, проекты) — внешним кольцом долек веером вокруг родительской дольки
/// вместо прежних лучей. Пока курсор во внешней зоне, кольцо не закрывается; на соседнюю внутреннюю дольку
/// оно переключается только после короткой задержки — путь мыши наружу ничего не сбивает.
/// Больше 8 пунктов — страницы («Ещё» и колесо мыши; при открытом внешнем кольце колесо листает его).
/// Держите кнопку — колесо открыто, отпустите над долькой — выполнить; короткое нажатие оставляет колесо до
/// щелчка или Esc. Печать — поиск подключений, 1–8 — номер во внешнем кольце, Enter — выполнить,
/// правый щелчок / Ctrl+Enter — второе действие (пароль подключения, раздел).
/// </summary>
public sealed class RadialMenuWindow : Window
{
    private const double Size = DockGeometry.Size;
    private const double C = DockGeometry.C;
    private const double MainIcon = 22;
    private const double SubIcon = 15;
    private const double MainFont = 11.5;
    private const double MainLine = 14;
    private const double SubFont = 12;
    private const double SubLine = 15;
    private const double TagFont = 9.5;
    private const double OpenMs = 170;
    private const double CloseMs = 110;
    private static readonly TimeSpan TapThreshold = TimeSpan.FromMilliseconds(250);

    private static readonly WpfColor Accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);
    private static readonly WpfColor AccentBright = WpfColor.FromRgb(0xFF, 0x3D, 0x4F);
    private static readonly WpfColor AccentDeep = WpfColor.FromRgb(0x7F, 0x11, 0x1D);
    private static readonly WpfColor Ink = WpfColor.FromRgb(0xF5, 0xF5, 0xF6);
    private static readonly WpfBrush InkBrush = Frozen(new SolidColorBrush(Ink));
    private static readonly WpfBrush WhiteBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly WpfBrush DimBrush = Frozen(new SolidColorBrush(WpfColor.FromRgb(0xA8, 0xA8, 0xAE)));
    private static readonly WpfBrush HintBrush = Frozen(new SolidColorBrush(WpfColor.FromRgb(0xC4, 0xC4, 0xC8)));
    private static readonly WpfBrush AccentBrightBrush = Frozen(new SolidColorBrush(AccentBright));
    private static readonly WpfBrush DiscBrush = Frozen(new SolidColorBrush(WpfColor.FromArgb(0xE8, 0x14, 0x14, 0x17)));
    private static readonly WpfBrush HairlineBrush = Frozen(new SolidColorBrush(WpfColor.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)));
    private static readonly WpfBrush TileBrush = Frozen(new SolidColorBrush(WpfColor.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)));
    private static readonly WpfBrush EmptyTileBrush = Frozen(new SolidColorBrush(WpfColor.FromArgb(0x06, 0xFF, 0xFF, 0xFF)));

    /// <summary>Долька основного колеса; Action null — «Ещё», Empty — пустое место на странице.</summary>
    private sealed class Slot
    {
        public RadialAction? Action { get; init; }
        public bool Empty { get; init; }
        public double Mid { get; init; }
        public required Path Glow { get; init; }
        public required FrameworkElement Content { get; init; }
    }

    private sealed class SubSlot
    {
        public required RadialRay Item { get; init; }
        public double Mid { get; init; }
        public required Path Glow { get; init; }
        public required Path Tile { get; init; }
        public required FrameworkElement Content { get; init; }
        public required TextBlock Name { get; init; }
        public required FrameworkElement Icon { get; init; }
    }

    private readonly Canvas _root = new() { Width = Size, Height = Size };
    private readonly ScaleTransform _rootScale = new(1, 1, C, C);
    private readonly Ellipse _catcher = new();
    private readonly Ellipse _disc = new();
    private readonly Canvas _mainLayer = new() { Width = Size, Height = Size, IsHitTestVisible = false };
    private readonly Canvas _subLayer = new() { Width = Size, Height = Size, IsHitTestVisible = false };
    private readonly ScaleTransform _subScale = new(1, 1, C, C);
    private readonly Ellipse _centerDisc = new();
    private readonly StackPanel _center = new();
    private readonly System.Windows.Controls.Image _logo = new();
    private readonly TextBlock _centerTitle = new();
    private readonly TextBlock _centerHint = new();
    private readonly StackPanel _centerDots = new();
    private readonly WpfTextBox _search = new();
    private readonly List<Slot> _slots = new();
    private readonly List<SubSlot> _subSlots = new();
    private readonly DispatcherTimer _openDwell = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _switchDwell = new() { Interval = TimeSpan.FromMilliseconds(220) };

    private IReadOnlyList<RadialAction> _actions = [];
    private IReadOnlyList<RadialRay> _connectionRays = [];
    private List<RadialRay> _subItems = [];
    private int _mainPage;
    private int _hover = -1;
    private int _subOwner = -1;
    private int _subHover = -1;
    private int _subPage;
    private bool _subBySearch;
    private int _pendingHover = -1;
    private bool _closing;
    private bool _running;
    private bool _holding;
    private DateTime _shownAt;
    private double _pixelsPerDip = 1;

    // Появление / исчезновение — по кадрам (CompositionTarget.Rendering), анимация стартует после первого кадра окна.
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

        // Почти прозрачный круг (альфа 1/255) ловит мышь во всей зоне колеса и внешнего кольца.
        _catcher.Fill = Frozen(new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0)));
        PlaceCircle(_catcher, SubOuterR + 8);
        _root.Children.Add(_catcher);

        _disc.Fill = DiscBrush;
        _disc.Stroke = HairlineBrush;
        _disc.StrokeThickness = 1;
        _disc.IsHitTestVisible = false;
        if (!PerformanceProfile.ReducedEffects)
        {
            _disc.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 26, ShadowDepth = 3, Direction = 270, Opacity = 0.55 };
        }

        PlaceCircle(_disc, DiscR);
        _root.Children.Add(_disc);
        _subLayer.RenderTransform = _subScale;
        _root.Children.Add(_subLayer);
        _root.Children.Add(_mainLayer);
        _root.Children.Add(BuildCenter());

        // Невидимое поле: печать сразу ищет подключения, запрос — в центре колеса.
        _search.Width = 1;
        _search.Height = 1;
        _search.Opacity = 0;
        _search.BorderThickness = new Thickness(0);
        Canvas.SetLeft(_search, C);
        Canvas.SetTop(_search, C);
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск подключения");
        _root.Children.Add(_search);
        _root.RenderTransform = _rootScale;
        Content = _root;

        _root.MouseMove += (_, e) => OnMouseMove(e.GetPosition(_root));
        _root.MouseLeftButtonUp += (_, e) => OnClick(e.GetPosition(_root), e);
        _root.MouseRightButtonUp += (_, e) => OnRightClick(e.GetPosition(_root), e);
        _root.MouseLeave += (_, _) => { if (_subOwner < 0) SetHover(-1); };
        _root.MouseWheel += OnWheel;
        PreviewKeyDown += OnPreviewKeyDown;
        _search.TextChanged += (_, _) => OnSearchChanged();
        _openDwell.Tick += (_, _) =>
        {
            _openDwell.Stop();
            if (_subOwner != _hover && HasSub(_hover)) OpenSub(_hover, bySearch: false);
        };
        _switchDwell.Tick += (_, _) => OnSwitchDwell();
        Deactivated += (_, _) => { if (!_closing && !_running && !_holding) HideMenu(); };
        Closing += (_, _) =>
        {
            _closing = true;
            StopFrames();
        };
    }

    public bool IsShown => IsVisible && _phase != Phase.Collapsing;

    public void Configure(IReadOnlyList<RadialAction> actions, IReadOnlyList<ConnectionItem> connections,
        Action<ConnectionItem> connect, Action<ConnectionItem> showPassword)
    {
        var ownerKey = _subOwner >= 0 && _subOwner < _slots.Count ? _slots[_subOwner].Action?.Key : null;
        var hover = _hover;
        var subPage = _subPage;
        var bySearch = _subBySearch;
        _actions = actions;
        _connectionRays = connections
            .Select(c => new RadialRay(c.Name, () => connect(c), () => showPassword(c), "nav-connections", c.IsFavorite,
                $"{c.Name} {c.Address} {c.Tags}", "Enter — подключиться · ПКМ — пароль",
                c.Type.Equals("AnyDesk", StringComparison.OrdinalIgnoreCase) ? "AnyDesk" : c.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? "RDP" : null))
            .ToList();
        if (_mainPage >= MainPageCount) _mainPage = 0;
        BuildMain();
        _subOwner = -1;
        _subLayer.Children.Clear();
        _subSlots.Clear();
        var owner = ownerKey is null ? -1 : _slots.FindIndex(s => s.Action?.Key == ownerKey);
        if (owner >= 0)
        {
            _subOwner = owner;
            _subBySearch = bySearch;
            _subItems = SubMatches();
            _subPage = Math.Min(subPage, SubPageCount - 1);
            BuildSub(animate: false);
        }

        SetHover(hover >= 0 && hover < _slots.Count ? hover : -1, force: true);
    }

    // ---------- Показ ----------

    /// <param name="hold">Открыто удержанием кнопки: отпускание над долькой выполнит её.</param>
    public void ShowAtCursor(bool hold = false)
    {
        if (_phase == Phase.Collapsing)
        {
            StopFrames();
            _afterCollapse = null;
            Hide();
        }

        _search.Text = "";
        CloseSub();
        if (_mainPage != 0)
        {
            _mainPage = 0;
            BuildMain();
        }

        SetHover(-1, force: true);
        _holding = hold;
        _shownAt = DateTime.UtcNow;

        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (GetCursorPos(out var cursor))
        {
            var monitor = MonitorFromPoint(cursor, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                // Сначала на нужный монитор (WPF пересчитает размер под его DPI), потом центр — к курсору,
                // но так, чтобы внешнее кольцо целиком помещалось в рабочую область.
                SetWindowPos(handle, IntPtr.Zero, cursor.X, cursor.Y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                if (GetWindowRect(handle, out var rect))
                {
                    var w = rect.Right - rect.Left;
                    var h = rect.Bottom - rect.Top;
                    var scale = w / Size;
                    var work = info.Work;
                    var (cx, cy) = ClampCenter(cursor.X, cursor.Y, work.Left, work.Top, work.Right, work.Bottom, scale);
                    SetWindowPos(handle, IntPtr.Zero, cx - w / 2, cy - h / 2, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                }
            }
        }

        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _closing = false;
        _root.Opacity = 0;
        Show();
        ForceForeground(handle);
        Activate();
        Keyboard.Focus(_search);
        StartFrames(Phase.WaitingFirstFrame);
    }

    /// <summary>Кнопку вызова отпустили.</summary>
    public void TriggerReleased()
    {
        if (!IsShown || !_holding) return;
        _holding = false;
        if (DateTime.UtcNow - _shownAt < TapThreshold) return; // короткое нажатие — колесо остаётся

        var p = CursorInRoot();
        var sub = SubAt(p);
        if (sub >= 0)
        {
            ActivateSub(sub, alt: false);
            return;
        }

        if (_subOwner >= 0 && RadiusOf(p) >= Boundary) return;
        var index = MainAt(p, click: true);
        if (index >= 0)
        {
            var slot = _slots[index];
            if (slot.Action is null)
            {
                TurnMainPage(1);
                return;
            }

            if (slot.Action.Key == "connections")
            {
                if (_subOwner != index) OpenSub(index, bySearch: false);
                return; // кольцо остаётся — выбор щелчком, цифрой или Enter
            }

            Run(slot.Action.Run);
            return;
        }

        if (_subOwner >= 0) return;
        HideMenu();
    }

    /// <summary>Щелчок где-то на экране (из хука мыши): мимо колеса и внешнего кольца — закрыть.</summary>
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

        var r = RadiusOf(p);
        var inside = r <= DiscR + 4 || (_subOwner >= 0 && r <= SubOuterR + 6);
        if (!inside) HideMenu();
    }

    public void HideMenu() => Collapse(null);

    private void Collapse(Action? after)
    {
        _openDwell.Stop();
        _switchDwell.Stop();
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

        StartFrames(Phase.Collapsing);
    }

    private void FinishCollapse()
    {
        StopFrames();
        _phase = Phase.None;
        Hide();
        _root.Opacity = 1;
        _rootScale.ScaleX = _rootScale.ScaleY = 1;
        CloseSub();
        var after = _afterCollapse;
        _afterCollapse = null;
        after?.Invoke();
    }

    private void Run(Action action)
    {
        _running = true;
        try
        {
            // Действие — сразу после того, как колесо исчезнет (скриншот не должен его захватить).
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
                    ApplyOpen(1);
                    StopFrames();
                    _phase = Phase.None;
                    OnMouseMove(CursorInRoot());
                    return;
                }

                _phase = Phase.Opening;
                _phaseStart = DateTime.UtcNow;
                ApplyOpen(0);
                return;
            case Phase.Opening:
            {
                var t = Math.Clamp((DateTime.UtcNow - _phaseStart).TotalMilliseconds / OpenMs, 0, 1);
                ApplyOpen(t);
                if (t >= 1)
                {
                    StopFrames();
                    _phase = Phase.None;
                    // Долька под курсором (если колесо сдвинуто от края экрана).
                    OnMouseMove(CursorInRoot());
                }

                return;
            }
            case Phase.Collapsing:
            {
                var t = Math.Clamp((DateTime.UtcNow - _phaseStart).TotalMilliseconds / CloseMs, 0, 1);
                _root.Opacity = 1 - t;
                _rootScale.ScaleX = _rootScale.ScaleY = 1 - 0.08 * t * t;
                if (t >= 1) FinishCollapse();
                return;
            }
            default:
                StopFrames();
                return;
        }
    }

    private void ApplyOpen(double t)
    {
        var e = 1 - Math.Pow(1 - t, 3);
        _root.Opacity = Math.Min(1, t * 1.6);
        _rootScale.ScaleX = _rootScale.ScaleY = 0.86 + 0.14 * e;
    }

    // ---------- Центр ----------

    private FrameworkElement BuildCenter()
    {
        var group = new Canvas { Width = Size, Height = Size, IsHitTestVisible = false };
        _centerDisc.Fill = Frozen(new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x10, 0x10, 0x13)));
        _centerDisc.Stroke = Frozen(new SolidColorBrush(Accent));
        _centerDisc.StrokeThickness = 1.6;
        if (!PerformanceProfile.ReducedEffects)
        {
            _centerDisc.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.55 };
        }

        PlaceCircle(_centerDisc, CenterR);
        group.Children.Add(_centerDisc);

        try
        {
            _logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/WideS.png"));
        }
        catch
        {
            // Без логотипа центр просто пустой в покое.
        }

        _logo.Width = 30;
        _logo.Height = 30;
        _logo.Opacity = 0.95;
        _center.Width = CenterR * 2 - 18;
        _centerTitle.FontFamily = DockFont;
        _centerTitle.FontSize = 12.5;
        _centerTitle.FontWeight = FontWeights.SemiBold;
        _centerTitle.Foreground = WhiteBrush;
        _centerTitle.TextAlignment = TextAlignment.Center;
        _centerTitle.TextWrapping = TextWrapping.Wrap;
        _centerTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _centerTitle.LineHeight = 15;
        _centerTitle.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _centerTitle.MaxHeight = 45;
        _centerHint.FontFamily = DockFont;
        _centerHint.FontSize = 9.5;
        _centerHint.Foreground = HintBrush;
        _centerHint.TextAlignment = TextAlignment.Center;
        _centerHint.TextWrapping = TextWrapping.Wrap;
        _centerHint.TextTrimming = TextTrimming.CharacterEllipsis;
        _centerHint.LineHeight = 12;
        _centerHint.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _centerHint.MaxHeight = 36;
        _centerHint.Margin = new Thickness(0, 2, 0, 0);
        _centerDots.Orientation = System.Windows.Controls.Orientation.Horizontal;
        _centerDots.HorizontalAlignment = HorizontalAlignment.Center;
        _centerDots.Margin = new Thickness(0, 5, 0, 0);
        _center.Children.Add(_logo);
        _center.Children.Add(_centerTitle);
        _center.Children.Add(_centerHint);
        _center.Children.Add(_centerDots);
        group.Children.Add(_center);
        SetCenter(null, null);
        return group;
    }

    /// <summary>Текст в центре: название и подсказка; без названия — логотип. Точки — страницы (текущая красная).</summary>
    private void SetCenter(string? title, string? hint, int page = 0, int pages = 1, bool accent = false)
    {
        var idle = string.IsNullOrEmpty(title);
        _logo.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        _centerTitle.Text = title ?? "";
        _centerTitle.Foreground = accent ? AccentBrightBrush : WhiteBrush;
        _centerTitle.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        _centerHint.Text = hint ?? "";
        _centerHint.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
        _centerDots.Children.Clear();
        if (pages > 1)
        {
            for (var i = 0; i < pages; i++)
            {
                _centerDots.Children.Add(new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Margin = new Thickness(2, 0, 2, 0),
                    Fill = i == page ? AccentBrightBrush : DimBrush
                });
            }
        }

        _centerDots.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        _center.Measure(new System.Windows.Size(_center.Width, double.PositiveInfinity));
        Canvas.SetLeft(_center, C - _center.Width / 2);
        Canvas.SetTop(_center, C - _center.DesiredSize.Height / 2);
    }

    // ---------- Основное колесо ----------

    private bool MainPaged => _actions.Count > PerPage;

    private int MainPerPage => MainPaged ? PerPage - 1 : PerPage;

    private int MainPageCount => MainPaged ? (int)Math.Ceiling(_actions.Count / (double)MainPerPage) : 1;

    private int MoreIndex => _slots.FindIndex(s => s.Action is null && !s.Empty);

    private void BuildMain()
    {
        _mainLayer.Children.Clear();
        _slots.Clear();
        _hover = -1;
        var page = _actions.Skip(_mainPage * MainPerPage).Take(MainPerPage).ToList();
        // С листанием — всегда 8 равных долек (пустые места на последней странице), «Ещё» — восьмая.
        var n = MainPaged ? PerPage : Math.Max(3, _actions.Count);
        var step = Step(n);
        for (var i = 0; i < n; i++)
        {
            var mid = MainMid(n, i);
            var a0 = mid - step / 2;
            var a1 = mid + step / 2;
            var geometry = Sector(InnerR, OuterR, a0, a1);
            var more = MainPaged && i == n - 1;
            RadialAction? action = !more && i < page.Count ? page[i] : null;
            var empty = !more && action is null;
            var tile = new Path { Data = geometry, Fill = empty ? EmptyTileBrush : TileBrush };
            var glow = new Path { Data = geometry, Fill = HotBrush(InnerR, OuterR, mid), Opacity = 0 };
            _mainLayer.Children.Add(tile);
            _mainLayer.Children.Add(glow);
            FrameworkElement content = empty ? new Canvas() : BuildMainContent(action, a0, a1);
            _mainLayer.Children.Add(content);
            _slots.Add(new Slot { Action = action, Empty = empty, Mid = mid, Glow = glow, Content = content });
        }
    }

    private FrameworkElement BuildMainContent(RadialAction? action, double a0, double a1)
    {
        var title = action?.Title ?? "Ещё";
        var oneBox = FitBox(InnerR, OuterR, a0, a1, MainIcon + 4 + MainLine);
        var twoBox = FitBox(InnerR, OuterR, a0, a1, MainIcon + 4 + MainLine * 2);
        var fit = FitLabel(title, MainFont, FontWeights.SemiBold, oneBox.Width, twoBox.Width, _pixelsPerDip);
        var box = fit.Lines == 1 ? oneBox : twoBox;

        var panel = new StackPanel { IsHitTestVisible = false, Width = box.Width };
        panel.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, InkBrush);
        var iconHost = new Grid { Width = 34, Height = MainIcon, HorizontalAlignment = HorizontalAlignment.Center };
        var glyph = UiIconFactory.CreateInherit(action?.Icon ?? "more", MainIcon);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        iconHost.Children.Add(glyph);
        if (action is { Badge: > 0 })
        {
            iconHost.Children.Add(new Border
            {
                Background = new SolidColorBrush(Accent),
                CornerRadius = new CornerRadius(7),
                MinWidth = 14,
                Height = 14,
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(0, -5, -6, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = action.Badge > 99 ? "99+" : action.Badge.ToString(),
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = WhiteBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        panel.Children.Add(iconHost);
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = DockFont,
            FontSize = MainFont,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextWrapping = fit.Lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = MainLine,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = MainLine * fit.Lines,
            MaxWidth = box.Width,
            Margin = new Thickness(0, 4, 0, 0)
        });
        Canvas.SetLeft(panel, box.Cx - box.Width / 2);
        Canvas.SetTop(panel, box.Cy - box.Height / 2);
        return panel;
    }

    /// <summary>Красный градиент Raycast вдоль оси дольки: снаружи ярче, к центру — тёмно-бордовый.</summary>
    private static WpfBrush HotBrush(double r0, double r1, double mid)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = Polar(mid, r1),
            EndPoint = Polar(mid, r0)
        };
        brush.GradientStops.Add(new GradientStop(AccentBright, 0));
        brush.GradientStops.Add(new GradientStop(Accent, 0.45));
        brush.GradientStops.Add(new GradientStop(AccentDeep, 1));
        brush.Freeze();
        return brush;
    }

    private void SetHover(int index, bool force = false)
    {
        if (index == _hover && !force) return;
        _hover = index;
        _openDwell.Stop();
        for (var i = 0; i < _slots.Count; i++)
        {
            var hot = i == index;
            var owner = i == _subOwner;
            Light(_slots[i].Glow, _slots[i].Content, hot ? 1 : owner ? 0.55 : 0, hot || owner);
        }

        if (_subOwner >= 0)
        {
            if (_subHover < 0) ShowSubCenter();
            return;
        }

        if (index < 0 || index >= _slots.Count || _slots[index].Empty)
        {
            SetCenter(null, null);
            return;
        }

        var slot = _slots[index];
        if (slot.Action is null) SetCenter("Ещё", "щелчок или колесо — дальше", _mainPage, MainPageCount);
        else SetCenter(slot.Action.Title, slot.Action.Hint);
        if (HasSub(index)) _openDwell.Start();
    }

    /// <summary>Подсветка дольки: плавное появление градиента и белый текст; свечение — только у горячей.</summary>
    private void Light(Path glow, FrameworkElement content, double level, bool white)
    {
        var effect = level >= 1 && !PerformanceProfile.ReducedEffects;
        if (effect && glow.Effect is null) glow.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.7 };
        if (!effect) glow.Effect = null;
        content.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, white ? WhiteBrush : InkBrush);
        if (!IsVisible || PerformanceProfile.ReducedEffects)
        {
            glow.BeginAnimation(OpacityProperty, null);
            glow.Opacity = level;
            return;
        }

        glow.BeginAnimation(OpacityProperty, new DoubleAnimation(level, TimeSpan.FromMilliseconds(level > glow.Opacity ? 90 : 140)));
    }

    private void TurnMainPage(int delta)
    {
        if (MainPageCount <= 1) return;
        CloseSub();
        _mainPage = (_mainPage + delta + MainPageCount) % MainPageCount;
        BuildMain();
        var more = MoreIndex;
        SetHover(more >= 0 && MainAt(CursorInRoot(), click: false) == more ? more : -1, force: true);
    }

    // ---------- Внешнее кольцо ----------

    private IReadOnlyList<RadialRay>? SubOf(int index) =>
        index < 0 || index >= _slots.Count || _slots[index].Action is not { } action ? null
        : action.Key == "connections" ? _connectionRays
        : action.Rays;

    /// <summary>Есть что раскрыть. У «Подключений» — всегда (пустой список покажет «нет подключений»).</summary>
    private bool HasSub(int index) =>
        index >= 0 && index < _slots.Count && _slots[index].Action is { } action &&
        (action.Key == "connections" || action.Rays is { Count: > 0 });

    private int ConnectionsIndex => _slots.FindIndex(s => s.Action?.Key == "connections");

    private int SubPageCount => Math.Max(1, (int)Math.Ceiling(_subItems.Count / (double)PerPage));

    private List<RadialRay> SubMatches()
    {
        var query = _search.Text.Trim();
        if (!_subBySearch || query.Length == 0) return (SubOf(_subOwner) ?? []).ToList();
        return _connectionRays
            .Where(c => c.Search.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void OpenSub(int owner, bool bySearch)
    {
        _openDwell.Stop();
        _switchDwell.Stop();
        _pendingHover = -1;
        if (owner < 0 || owner >= _slots.Count) return;
        _subOwner = owner;
        _subBySearch = bySearch;
        _subPage = 0;
        _subItems = SubMatches();
        BuildSub(animate: true);
        SetHover(_hover, force: true);
    }

    private void CloseSub()
    {
        var wasOpen = _subOwner >= 0;
        _switchDwell.Stop();
        _pendingHover = -1;
        _subOwner = -1;
        _subBySearch = false;
        _subHover = -1;
        _subItems = [];
        _subLayer.Children.Clear();
        _subSlots.Clear();
        if (wasOpen) SetHover(_hover, force: true);
    }

    private void TurnSubPage(int delta)
    {
        if (_subOwner < 0 || SubPageCount <= 1) return;
        _subPage = (_subPage + delta + SubPageCount) % SubPageCount;
        BuildSub(animate: true);
        var sub = SubAt(CursorInRoot());
        _subHover = -1;
        if (sub >= 0) SetSubHover(sub);
        else if (_subBySearch) SetSubHover(0);
        else ShowSubCenter();
    }

    private void BuildSub(bool animate)
    {
        _subLayer.Children.Clear();
        _subSlots.Clear();
        _subHover = -1;
        if (_subOwner < 0) return;
        if (_subPage >= SubPageCount) _subPage = 0;
        var items = _subItems.Skip(_subPage * PerPage).Take(PerPage).ToList();
        var parent = _slots[_subOwner].Mid;
        for (var k = 0; k < items.Count; k++)
        {
            var mid = SubMid(parent, items.Count, k);
            var a0 = mid - SubStep / 2;
            var a1 = mid + SubStep / 2;
            var geometry = Sector(SubInnerR, SubOuterR, a0, a1);
            var tile = new Path { Data = geometry, Fill = DiscBrush, Stroke = HairlineBrush, StrokeThickness = 1 };
            var glow = new Path { Data = geometry, Fill = HotBrush(SubInnerR, SubOuterR, mid), Opacity = 0 };
            _subLayer.Children.Add(tile);
            _subLayer.Children.Add(glow);
            var (content, name, icon) = BuildSubContent(items[k], k, a0, a1);
            _subLayer.Children.Add(content);
            _subSlots.Add(new SubSlot { Item = items[k], Mid = mid, Glow = glow, Tile = tile, Content = content, Name = name, Icon = icon });
        }

        if (!PerformanceProfile.ReducedEffects && _subLayer.Effect is null)
        {
            _subLayer.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 2, Direction = 270, Opacity = 0.5 };
        }

        if (animate && IsVisible && !PerformanceProfile.ReducedEffects)
        {
            var duration = TimeSpan.FromMilliseconds(150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _subLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
            _subScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.93, 1, duration) { EasingFunction = ease });
            _subScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.93, 1, duration) { EasingFunction = ease });
        }
        else
        {
            _subLayer.BeginAnimation(OpacityProperty, null);
            _subScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _subScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _subLayer.Opacity = 1;
            _subScale.ScaleX = _subScale.ScaleY = 1;
        }

        if (_subBySearch && _subSlots.Count > 0) SetSubHover(0);
        else ShowSubCenter();
    }

    /// <summary>Высота содержимого дольки внешнего кольца: значок, имя в 1–2 строки, номер и метка.</summary>
    public static double SubContentHeight(int lines) => SubIcon + 3 + SubLine * lines + 2 + 12;

    private (FrameworkElement Content, TextBlock Name, FrameworkElement Icon) BuildSubContent(RadialRay item, int k, double a0, double a1)
    {
        var weight = item.Strong ? FontWeights.SemiBold : FontWeights.Normal;
        var oneBox = FitBox(SubInnerR, SubOuterR, a0, a1, SubContentHeight(1));
        var twoBox = FitBox(SubInnerR, SubOuterR, a0, a1, SubContentHeight(2));
        var fit = FitLabel(item.Name, SubFont, weight, oneBox.Width, twoBox.Width, _pixelsPerDip);
        var box = fit.Lines == 1 ? oneBox : twoBox;

        var panel = new StackPanel { IsHitTestVisible = false, Width = box.Width };
        panel.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, InkBrush);
        var icon = UiIconFactory.CreateInherit(item.Icon, SubIcon);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        if (item.Strong) icon.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, AccentBrightBrush);
        panel.Children.Add(icon);
        var name = new TextBlock
        {
            Text = item.Name,
            FontFamily = DockFont,
            FontSize = SubFont,
            FontWeight = weight,
            TextAlignment = TextAlignment.Center,
            TextWrapping = fit.Lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = SubLine,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = SubLine * fit.Lines,
            MaxWidth = box.Width,
            Margin = new Thickness(0, 3, 0, 0)
        };
        panel.Children.Add(name);
        var meta = k < 9 && !_subBySearch ? (k + 1).ToString() : "";
        if (!string.IsNullOrEmpty(item.Tag)) meta = meta.Length > 0 ? $"{meta} · {item.Tag}" : item.Tag;
        panel.Children.Add(new TextBlock
        {
            Text = meta,
            FontFamily = DockFont,
            FontSize = TagFont,
            Foreground = DimBrush,
            TextAlignment = TextAlignment.Center,
            Height = 12,
            Margin = new Thickness(0, 2, 0, 0)
        });
        Canvas.SetLeft(panel, box.Cx - box.Width / 2);
        Canvas.SetTop(panel, box.Cy - box.Height / 2);
        return (panel, name, icon);
    }

    private void SetSubHover(int index)
    {
        if (index == _subHover) return;
        if (_subHover >= 0 && _subHover < _subSlots.Count) LightSub(_subSlots[_subHover], false);
        _subHover = index;
        if (index < 0 || index >= _subSlots.Count)
        {
            _subHover = -1;
            ShowSubCenter();
            return;
        }

        var s = _subSlots[index];
        LightSub(s, true);
        SetCenter(s.Item.Name, s.Item.Hint ?? "Enter — открыть", _subPage, SubPageCount);
    }

    private void LightSub(SubSlot s, bool hot)
    {
        Light(s.Glow, s.Content, hot ? 1 : 0, hot);
        s.Tile.Stroke = hot ? System.Windows.Media.Brushes.Transparent : HairlineBrush;
        if (s.Item.Strong) s.Icon.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, hot ? WhiteBrush : AccentBrightBrush);
    }

    /// <summary>Центр при открытом внешнем кольце без наведения: раздел, подсказка и страницы.</summary>
    private void ShowSubCenter()
    {
        if (_subOwner < 0) return;
        if (_subBySearch)
        {
            SetCenter(_search.Text.Trim(), _subItems.Count == 0 ? "не найдено" : $"найдено: {_subItems.Count}", _subPage, SubPageCount, accent: true);
            return;
        }

        var action = _slots[_subOwner].Action;
        var title = action?.Title ?? "Подключения";
        if (_subItems.Count == 0)
        {
            SetCenter(title, action?.Key == "connections" ? "нет подключений" : "пусто");
            return;
        }

        var hint = action?.RaysHint ?? (action?.Key == "connections" ? "1–8 · печатайте для поиска" : "1–8 · Enter");
        if (SubPageCount > 1) hint = $"стр. {_subPage + 1}/{SubPageCount} · колесо мыши";
        SetCenter(title, hint, _subPage, SubPageCount);
    }

    private void ActivateSub(int index, bool alt)
    {
        if (index < 0 || index >= _subSlots.Count) return;
        var item = _subSlots[index].Item;
        var action = alt ? item.AltRun : item.Run;
        if (action is not null) Run(action);
    }

    // ---------- Мышь ----------

    /// <summary>
    /// Долька основного колеса под точкой. Пока внешнее кольцо закрыто, сектор продолжается за диском
    /// («взмах»); для щелчка — только до края диска.
    /// </summary>
    private int MainAt(WpfPoint p, bool click)
    {
        var r = RadiusOf(p);
        if (_slots.Count == 0 || r < CenterR) return -1;
        var limit = _subOwner >= 0 || click ? Boundary : SubOuterR + 8;
        if (r > limit) return -1;
        var i = MainIndexAt(_slots.Count, AngleOf(p));
        return i >= 0 && !_slots[i].Empty ? i : -1;
    }

    private int SubAt(WpfPoint p)
    {
        if (_subOwner < 0 || _subSlots.Count == 0) return -1;
        var r = RadiusOf(p);
        if (r < Boundary || r > SubOuterR + 8) return -1;
        return SubIndexAt(_slots[_subOwner].Mid, _subSlots.Count, AngleOf(p));
    }

    private void OnMouseMove(WpfPoint p)
    {
        if (_phase is Phase.Collapsing) return;
        var r = RadiusOf(p);
        if (_subOwner >= 0)
        {
            // Коридор: вся внешняя зона принадлежит открытому кольцу — его не закрывает ни зазор, ни край веера.
            if (r >= Boundary)
            {
                CancelSwitch();
                if (_hover != _subOwner) SetHover(_subOwner);
                SetSubHover(SubAt(p));
                return;
            }

            SetSubHover(-1);
            if (r < CenterR)
            {
                CancelSwitch();
                return;
            }

            var i = MainAt(p, click: false);
            if (i == _subOwner || i < 0)
            {
                CancelSwitch();
                return;
            }

            // Соседняя долька — переключаемся, только если курсор на ней задержался.
            if (_pendingHover != i)
            {
                _pendingHover = i;
                _switchDwell.Stop();
                _switchDwell.Start();
            }

            return;
        }

        var index = MainAt(p, click: false);
        SetHover(index);
        // Движение наружу от дольки с подпунктами — сразу открыть кольцо (намерение очевидно).
        if (index >= 0 && r >= OuterR - 6 && HasSub(index)) OpenSub(index, bySearch: false);
    }

    private void CancelSwitch()
    {
        _switchDwell.Stop();
        _pendingHover = -1;
    }

    private void OnSwitchDwell()
    {
        _switchDwell.Stop();
        var pending = _pendingHover;
        _pendingHover = -1;
        if (pending < 0 || _subOwner < 0 || _subBySearch) return;
        var p = CursorInRoot();
        if (RadiusOf(p) >= Boundary || MainAt(p, click: false) != pending) return;
        CloseSub();
        SetHover(pending, force: true);
        if (HasSub(pending)) OpenSub(pending, bySearch: false);
    }

    private void OnClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var r = RadiusOf(p);
        if (_subOwner >= 0 && r >= Boundary)
        {
            var sub = SubAt(p);
            if (sub >= 0) ActivateSub(sub, alt: false);
            else if (r > SubOuterR + 8) HideMenu();
            return;
        }

        if (r < CenterR)
        {
            if (_subOwner >= 0) CloseSub();
            else HideMenu();
            return;
        }

        var index = MainAt(p, click: true);
        if (index >= 0)
        {
            RunSlot(index);
            return;
        }

        if (r > DiscR + 4) HideMenu();
    }

    private void OnRightClick(WpfPoint p, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var sub = SubAt(p);
        if (sub >= 0)
        {
            ActivateSub(sub, alt: true);
            return;
        }

        if (_subOwner >= 0 && RadiusOf(p) >= Boundary) return;
        var index = MainAt(p, click: true);
        if (index >= 0 && _slots[index].Action?.AltRun is { } alt) Run(alt);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        var delta = e.Delta < 0 ? 1 : -1;
        if (_subOwner >= 0 && SubPageCount > 1) TurnSubPage(delta);
        else if (MainPageCount > 1 && !_subBySearch) TurnMainPage(delta);
    }

    private void RunSlot(int index)
    {
        var action = _slots[index].Action;
        if (action is null)
        {
            TurnMainPage(1);
            return;
        }

        if (action.Key == "connections")
        {
            if (_subOwner == index && !_subBySearch) CloseSub();
            else OpenSub(index, bySearch: false);
            return;
        }

        Run(action.Run);
    }

    // ---------- Клавиатура ----------

    private void OnSearchChanged()
    {
        var text = _search.Text.Trim();
        if (text.Length > 0)
        {
            if (_subOwner < 0 || !_subBySearch)
            {
                if (ConnectionsIndex < 0 && _mainPage != 0)
                {
                    _mainPage = 0;
                    BuildMain();
                }

                CloseSub();
                OpenSub(ConnectionsIndex, bySearch: true);
            }
            else
            {
                _subPage = 0;
                _subItems = SubMatches();
                BuildSub(animate: false);
            }
        }
        else if (_subOwner >= 0 && _subBySearch)
        {
            CloseSub();
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape:
                if (_search.Text.Length > 0) _search.Text = "";
                else if (_subOwner >= 0) CloseSub();
                else HideMenu();
                e.Handled = true;
                return;
            case Key.Enter:
                if (_subOwner >= 0 && _subSlots.Count > 0) ActivateSub(Math.Max(0, _subHover), alt: ctrl);
                else if (_hover >= 0) RunSlot(_hover);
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
                if (_subOwner >= 0) TurnSubPage(1);
                else TurnMainPage(1);
                e.Handled = true;
                return;
            case Key.PageUp:
                if (_subOwner >= 0) TurnSubPage(-1);
                else TurnMainPage(-1);
                e.Handled = true;
                return;
        }

        // 1–8 при открытом кольце (не поиском): номер дольки. Иначе цифры идут в поиск (IP-адреса).
        if (_subOwner >= 0 && !_subBySearch && _search.Text.Length == 0 && !ctrl &&
            e.Key is >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9)
        {
            var n = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            if (n < _subSlots.Count) ActivateSub(n, alt: false);
            e.Handled = true;
        }
    }

    private void Move(int delta)
    {
        if (_subOwner >= 0 && _subSlots.Count > 0)
        {
            SetSubHover(_subHover < 0 ? 0 : (_subHover + delta + _subSlots.Count) % _subSlots.Count);
            return;
        }

        var live = Enumerable.Range(0, _slots.Count).Where(i => !_slots[i].Empty).ToList();
        if (live.Count == 0) return;
        var at = live.IndexOf(_hover);
        SetHover(live[at < 0 ? 0 : (at + delta + live.Count) % live.Count]);
    }

    // ---------- Разное ----------

    private static void PlaceCircle(Ellipse e, double r)
    {
        e.Width = r * 2;
        e.Height = r * 2;
        Canvas.SetLeft(e, C - r);
        Canvas.SetTop(e, C - r);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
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
