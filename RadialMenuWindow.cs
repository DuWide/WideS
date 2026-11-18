using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace DevCockpit;

/// <summary>Сектор кругового меню. Key «connections» раскрывает подключения «лучами».</summary>
public sealed record RadialAction(string Key, string Title, string Icon, Action Run, string? Hint = null, int Badge = 0);

/// <summary>
/// 2.3.0: Dock — круговое меню у курсора. Кольцо разделов (весь сектор — цель, как в pie-меню: можно
/// «махнуть» мышью в сторону раздела), по «Серверы» подключения раскрываются вторым кольцом лучами.
/// Печать сразу фильтрует подключения; Enter — подключиться, Ctrl+Enter — пароль, 1–9 — номер луча,
/// колесо / PgUp / PgDn — страницы, Esc — шаг назад, щелчок вне меню — закрыть.
/// </summary>
public sealed class RadialMenuWindow : Window
{
    private const double Size = 660;
    private const double C = Size / 2;
    private const double CenterR = 58;
    private const double R0 = 66;
    private const double R1 = 150;
    private const double RayR = 236;
    private const double HitR = 318;
    private const int PageSize = 12;

    private static readonly WpfColor Accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);

    private readonly Canvas _root = new() { Width = Size, Height = Size };
    private readonly Canvas _sectorLayer = new() { Width = Size, Height = Size };
    private readonly Canvas _rayLayer = new() { Width = Size, Height = Size };
    private readonly WpfTextBox _search = new();
    private readonly TextBlock _placeholder = new();
    private readonly TextBlock _caption = new();
    private readonly TextBlock _title = new();
    private readonly List<(RadialAction Action, Path Wedge, FrameworkElement Label, double Angle)> _sectors = new();
    private readonly List<(ConnectionItem? Item, Border Bubble)> _bubbles = new();

    private IReadOnlyList<RadialAction> _actions = [];
    private IReadOnlyList<ConnectionItem> _connections = [];
    private Action<ConnectionItem>? _connect;
    private Action<ConnectionItem>? _showPassword;
    private List<ConnectionItem> _rayItems = [];
    private int _hoverSector = -1;
    private int _selectedBubble = -1;
    private int _page;
    private bool _raysOpen;
    private bool _raysBySearch;
    private double _raysAngle = -90;
    private bool _closing;
    private bool _running;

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

        // Почти прозрачный круг: внутри него меню получает мышь (для «взмаха» к сектору), снаружи — щелчок
        // уходит в окно под меню, меню теряет фокус и закрывается.
        var hitDisc = new Ellipse { Width = HitR * 2, Height = HitR * 2, Fill = new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0)) };
        Canvas.SetLeft(hitDisc, C - HitR);
        Canvas.SetTop(hitDisc, C - HitR);
        _root.Children.Add(hitDisc);
        _root.Children.Add(_rayLayer);
        _root.Children.Add(_sectorLayer);
        _root.Children.Add(BuildCenter());
        _root.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
        _root.RenderTransform = new ScaleTransform(1, 1);
        Content = _root;

        _root.MouseMove += (_, e) => OnMouseMove(e.GetPosition(_root));
        _root.MouseLeftButtonUp += (_, e) => OnClick(e.GetPosition(_root), e);
        _root.MouseRightButtonUp += (_, e) => OnRightClick(e);
        _root.MouseLeave += (_, _) => SetHoverSector(-1);
        _root.MouseWheel += (_, e) => { if (_raysOpen) { TurnPage(e.Delta < 0 ? 1 : -1); e.Handled = true; } };
        PreviewKeyDown += OnPreviewKeyDown;
        _search.TextChanged += (_, _) => OnSearchChanged();
        Deactivated += (_, _) => { if (!_closing && !_running) HideMenu(); };
        Closing += (_, _) => _closing = true;
    }

    public bool IsShown => IsVisible;

    public void Configure(IReadOnlyList<RadialAction> actions, IReadOnlyList<ConnectionItem> connections,
        Action<ConnectionItem> connect, Action<ConnectionItem> showPassword)
    {
        _actions = actions;
        _connections = connections;
        _connect = connect;
        _showPassword = showPassword;
        BuildSectors();
        if (_raysOpen) RefreshRays(animate: false);
    }

    // ---------- Показ ----------

    public void ShowAtCursor()
    {
        _search.Text = "";
        CloseRays();
        SetHoverSector(-1);
        _caption.Text = "";
        _title.Text = "WideS";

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
                    var work = info.Work;
                    var left = Math.Clamp(cursor.X - w / 2, work.Left, Math.Max(work.Left, work.Right - w));
                    var top = Math.Clamp(cursor.Y - h / 2, work.Top, Math.Max(work.Top, work.Bottom - h));
                    SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                }
            }
        }

        _closing = false;
        Opacity = 0;
        Show();
        Activate();
        Keyboard.Focus(_search);
        var fast = PerformanceProfile.ReducedEffects;
        var duration = TimeSpan.FromMilliseconds(fast ? 60 : 160);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        var scale = (ScaleTransform)_root.RenderTransform;
        var grow = new DoubleAnimation(fast ? 1 : 0.82, 1, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    public void HideMenu()
    {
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

        Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ---------- Центр ----------

    private FrameworkElement BuildCenter()
    {
        var disc = new Grid { Width = CenterR * 2, Height = CenterR * 2 };
        var ellipse = new Ellipse
        {
            Fill = new SolidColorBrush(WpfColor.FromArgb(0xF5, 0x16, 0x16, 0x17)),
            Stroke = new SolidColorBrush(WpfColor.FromArgb(0x66, 0xE1, 0x1D, 0x2E)),
            StrokeThickness = 1.2
        };
        if (!PerformanceProfile.ReducedEffects)
        {
            ellipse.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 22, ShadowDepth = 0, Opacity = 0.45 };
        }

        disc.Children.Add(ellipse);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _title.FontSize = 12.5;
        _title.FontWeight = FontWeights.SemiBold;
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.MaxWidth = 96;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(_title);

        var field = new Grid { Width = 92, Height = 26, Margin = new Thickness(0, 4, 0, 2) };
        var fieldBg = new Border { CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1) };
        fieldBg.SetResourceReference(Border.BackgroundProperty, "SurfaceSunkenBrush");
        fieldBg.SetResourceReference(Border.BorderBrushProperty, "HairlineStrongBrush");
        field.Children.Add(fieldBg);
        _placeholder.Text = "Поиск…";
        _placeholder.FontSize = 12;
        _placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.IsHitTestVisible = false;
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        field.Children.Add(_placeholder);
        _search.Background = System.Windows.Media.Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.FontSize = 12.5;
        _search.Padding = new Thickness(6, 0, 6, 0);
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.HorizontalContentAlignment = HorizontalAlignment.Center;
        _search.TextAlignment = TextAlignment.Center;
        _search.SetResourceReference(ForegroundProperty, "TextBrush");
        _search.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "TextBrush");
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск подключения");
        field.Children.Add(_search);
        stack.Children.Add(field);

        _caption.FontSize = 10.5;
        _caption.HorizontalAlignment = HorizontalAlignment.Center;
        _caption.TextTrimming = TextTrimming.CharacterEllipsis;
        _caption.MaxWidth = 100;
        _caption.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        stack.Children.Add(_caption);
        disc.Children.Add(stack);
        Canvas.SetLeft(disc, C - CenterR);
        Canvas.SetTop(disc, C - CenterR);
        return disc;
    }

    // ---------- Кольцо разделов ----------

    private void BuildSectors()
    {
        _sectorLayer.Children.Clear();
        _sectors.Clear();
        var n = Math.Max(1, _actions.Count);
        var step = 360.0 / n;
        for (var i = 0; i < _actions.Count; i++)
        {
            var action = _actions[i];
            var angle = -90 + i * step;
            var wedge = new Path
            {
                Data = Wedge(angle - step / 2 + 1.2, angle + step / 2 - 1.2, R0, R1),
                Fill = SectorFill(false),
                Stroke = new SolidColorBrush(WpfColor.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1,
                IsHitTestVisible = false
            };
            _sectorLayer.Children.Add(wedge);

            var label = new StackPanel { Width = 84, IsHitTestVisible = false };
            var iconHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            iconHost.Children.Add(UiIconFactory.Create(action.Icon, 22, "IconBrush"));
            if (action.Badge > 0)
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush(Accent),
                    CornerRadius = new CornerRadius(8),
                    MinWidth = 16,
                    Height = 16,
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(0, -6, -14, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = action.Badge > 99 ? "99+" : action.Badge.ToString(),
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = System.Windows.Media.Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                iconHost.Children.Add(badge);
            }

            label.Children.Add(iconHost);
            var text = new TextBlock
            {
                Text = action.Title,
                FontSize = 11.5,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 84
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            label.Children.Add(text);
            var mid = Polar(angle, (R0 + R1) / 2);
            Canvas.SetLeft(label, mid.X - 42);
            Canvas.SetTop(label, mid.Y - 22);
            _sectorLayer.Children.Add(label);
            _sectors.Add((action, wedge, label, angle));
        }
    }

    private static WpfBrush SectorFill(bool hover) => hover
        ? new RadialGradientBrush(WpfColor.FromArgb(0x70, 0xE1, 0x1D, 0x2E), WpfColor.FromArgb(0xF2, 0x2A, 0x14, 0x16))
        { GradientOrigin = new WpfPoint(0.5, 0.5), Center = new WpfPoint(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5, MappingMode = BrushMappingMode.RelativeToBoundingBox }
        : new SolidColorBrush(WpfColor.FromArgb(0xF0, 0x1A, 0x1A, 0x1B));

    private void SetHoverSector(int index)
    {
        if (index == _hoverSector) return;
        if (_hoverSector >= 0 && _hoverSector < _sectors.Count)
        {
            var old = _sectors[_hoverSector];
            old.Wedge.Fill = SectorFill(_raysOpen && !_raysBySearch && old.Action.Key == "connections");
            old.Wedge.Effect = null;
            old.Wedge.Stroke = new SolidColorBrush(WpfColor.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
        }

        _hoverSector = index;
        if (index >= 0 && index < _sectors.Count)
        {
            var s = _sectors[index];
            s.Wedge.Fill = SectorFill(true);
            s.Wedge.Stroke = new SolidColorBrush(WpfColor.FromArgb(0x99, 0xE1, 0x1D, 0x2E));
            if (!PerformanceProfile.ReducedEffects)
            {
                s.Wedge.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.55 };
            }

            _title.Text = s.Action.Title;
            _caption.Text = s.Action.Hint ?? "";
        }
        else if (!_raysOpen)
        {
            _title.Text = "WideS";
            _caption.Text = "";
        }
    }

    // ---------- Мышь ----------

    private int SectorAt(WpfPoint p)
    {
        if (_sectors.Count == 0) return -1;
        var dx = p.X - C;
        var dy = p.Y - C;
        var d = Math.Sqrt(dx * dx + dy * dy);
        // Пока лучи закрыты, сектор продолжается до края меню («взмах» мышью); с лучами — только кольцо.
        if (d < R0 - 2 || d > (_raysOpen ? R1 + 6 : HitR)) return -1;
        var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        var step = 360.0 / _sectors.Count;
        var rel = (angle + 90 + step / 2) % 360;
        if (rel < 0) rel += 360;
        return (int)(rel / step) % _sectors.Count;
    }

    private void OnMouseMove(WpfPoint p)
    {
        if (BubbleUnder(p) is { } bubble)
        {
            SetHoverSector(-1);
            SelectBubble(bubble);
            return;
        }

        SetHoverSector(SectorAt(p));
    }

    private int? BubbleUnder(WpfPoint p)
    {
        for (var i = 0; i < _bubbles.Count; i++)
        {
            var b = _bubbles[i].Bubble;
            var left = Canvas.GetLeft(b);
            var top = Canvas.GetTop(b);
            if (p.X >= left - 4 && p.X <= left + b.ActualWidth + 4 && p.Y >= top - 4 && p.Y <= top + b.ActualHeight + 4) return i;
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

        var sector = SectorAt(p);
        if (sector >= 0)
        {
            RunSector(sector);
            return;
        }

        var dx = p.X - C;
        var dy = p.Y - C;
        if (Math.Sqrt(dx * dx + dy * dy) > HitR - 2) HideMenu();
    }

    private void OnRightClick(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (BubbleUnder(e.GetPosition(_root)) is { } bubble) ActivateBubble(bubble, password: true);
    }

    private void RunSector(int index)
    {
        var action = _sectors[index].Action;
        if (action.Key == "connections")
        {
            if (_raysOpen && !_raysBySearch) CloseRays();
            else OpenRays(_sectors[index].Angle, bySearch: false);
            return;
        }

        Run(action.Run);
    }

    // ---------- Лучи подключений ----------

    private void OpenRays(double angle, bool bySearch)
    {
        _raysOpen = true;
        _raysBySearch = bySearch;
        _raysAngle = angle;
        _page = 0;
        RefreshRays(animate: true);
        var connections = _sectors.FindIndex(s => s.Action.Key == "connections");
        if (connections >= 0 && connections != _hoverSector) _sectors[connections].Wedge.Fill = SectorFill(!bySearch);
    }

    private void CloseRays()
    {
        _raysOpen = false;
        _raysBySearch = false;
        _rayLayer.Children.Clear();
        _bubbles.Clear();
        _selectedBubble = -1;
        var connections = _sectors.FindIndex(s => s.Action.Key == "connections");
        if (connections >= 0 && connections != _hoverSector) _sectors[connections].Wedge.Fill = SectorFill(false);
        if (_hoverSector < 0)
        {
            _title.Text = "WideS";
            _caption.Text = "";
        }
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
            _title.Text = "Не найдено";
            _caption.Text = _search.Text.Trim();
            return;
        }

        // Веер вокруг сектора «Серверы»; когда лучей много — полный круг.
        var stepAngle = Math.Min(31, 360.0 / count);
        var start = _raysAngle - stepAngle * (count - 1) / 2;
        var fast = PerformanceProfile.ReducedEffects || !animate;
        for (var i = 0; i < count; i++)
        {
            var angle = start + i * stepAngle;
            var item = items[i];
            var from = Polar(angle, R1 + 6);
            var to = Polar(angle, RayR - 22);
            var ray = new Line
            {
                X1 = from.X,
                Y1 = from.Y,
                X2 = fast ? to.X : from.X,
                Y2 = fast ? to.Y : from.Y,
                StrokeThickness = 1.3,
                Stroke = new LinearGradientBrush(WpfColor.FromArgb(0x10, 0xE1, 0x1D, 0x2E), WpfColor.FromArgb(0x90, 0xE1, 0x1D, 0x2E),
                    new WpfPoint(from.X, from.Y), new WpfPoint(to.X, to.Y)) { MappingMode = BrushMappingMode.Absolute },
                IsHitTestVisible = false
            };
            _rayLayer.Children.Add(ray);

            var bubble = BuildBubble(item, i, paged && item is null ? $"Ещё · {_page + 1}/{PageCount}" : null);
            bubble.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var center = Polar(angle, RayR);
            Canvas.SetLeft(bubble, center.X - bubble.DesiredSize.Width / 2);
            Canvas.SetTop(bubble, center.Y - bubble.DesiredSize.Height / 2);
            _rayLayer.Children.Add(bubble);
            _bubbles.Add((item, bubble));

            if (!fast)
            {
                var delay = TimeSpan.FromMilliseconds(i * 16);
                var duration = new Duration(TimeSpan.FromMilliseconds(220));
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
        else
        {
            _title.Text = "Серверы";
            _caption.Text = paged ? $"стр. {_page + 1}/{PageCount} · колесо" : $"{_rayItems.Count} · 1–9";
        }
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
            FontSize = 12,
            MaxWidth = 92,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, item is null ? "MutedBrush" : "TextBrush");
        row.Children.Add(text);
        var bubble = new Border
        {
            Child = row,
            Height = 32,
            Padding = new Thickness(11, 0, 12, 0),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x1A, 0x1A, 0x1B)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        };
        return bubble;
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
        bubble.Background = new SolidColorBrush(WpfColor.FromArgb(0xF2, 0x3A, 0x16, 0x1A));
        bubble.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xC0, 0xE1, 0x1D, 0x2E));
        if (!PerformanceProfile.ReducedEffects)
        {
            bubble.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.6 };
        }

        if (item is null)
        {
            _title.Text = "Ещё";
            _caption.Text = $"стр. {_page + 1}/{PageCount}";
        }
        else
        {
            _title.Text = item.Name;
            _caption.Text = $"{item.Type} · Enter";
        }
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
        _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_search.Text.Trim().Length > 0)
        {
            var angle = _sectors.FirstOrDefault(s => s.Action.Key == "connections").Angle;
            if (!_raysOpen || !_raysBySearch)
            {
                OpenRays(_sectors.Any(s => s.Action.Key == "connections") ? angle : -90, bySearch: true);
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
                else if (_hoverSector >= 0) RunSector(_hoverSector);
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

        // 1–9, пока лучи открыты щелчком по «Серверы»: номер луча. Иначе цифры идут в поиск (IP-адреса).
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

        if (_sectors.Count == 0) return;
        SetHoverSector(_hoverSector < 0 ? 0 : (_hoverSector + delta + _sectors.Count) % _sectors.Count);
    }

    // ---------- Геометрия ----------

    private static WpfPoint Polar(double angleDeg, double r)
    {
        var a = angleDeg * Math.PI / 180;
        return new WpfPoint(C + r * Math.Cos(a), C + r * Math.Sin(a));
    }

    private static Geometry Wedge(double a0, double a1, double r0, double r1)
    {
        var large = a1 - a0 > 180;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(Polar(a0, r1), true, true);
            ctx.ArcTo(Polar(a1, r1), new System.Windows.Size(r1, r1), 0, large, SweepDirection.Clockwise, true, true);
            ctx.LineTo(Polar(a1, r0), true, true);
            ctx.ArcTo(Polar(a0, r0), new System.Windows.Size(r0, r0), 0, large, SweepDirection.Counterclockwise, true, true);
        }

        g.Freeze();
        return g;
    }

    // ---------- Win32 ----------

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
}
