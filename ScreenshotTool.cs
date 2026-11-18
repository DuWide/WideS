using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfSize = System.Windows.Size;
using WpfTextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace DevCockpit;

/// <summary>Прямоугольник в физических пикселях экрана.</summary>
public readonly record struct ScreenPixelRect(int Left, int Top, int Width, int Height);

/// <summary>
/// 2.3.0: скриншот с пометками. Снимок всех мониторов в физических пикселях → затемнение и выделение области
/// на каждом мониторе своим окном (свой DPI) → редактор поверх того же места: стрелка, рамка, карандаш,
/// маркер, текст, пиксели, номера шагов; Enter — в буфер, Ctrl+S — файл, закрепить поверх окон.
/// </summary>
public static class ScreenshotService
{
    private static readonly List<ScreenshotOverlayWindow> Overlays = new();

    public static bool IsActive => Overlays.Count > 0 || ScreenshotEditorWindow.Current is not null;

    public static void Start(Func<string> saveFolder, Action<string> rememberFolder, Action<string> log)
    {
        if (IsActive) return;
        BitmapSource full;
        Drawing.Rectangle virtualScreen;
        try
        {
            virtualScreen = Forms.SystemInformation.VirtualScreen;
            full = CaptureScreen(virtualScreen);
        }
        catch (Exception ex)
        {
            log("Скриншот не получился: " + ex.Message);
            return;
        }

        foreach (var screen in Forms.Screen.AllScreens)
        {
            var b = screen.Bounds;
            var crop = new Int32Rect(b.Left - virtualScreen.Left, b.Top - virtualScreen.Top, b.Width, b.Height);
            if (crop.X < 0 || crop.Y < 0 || crop.X + crop.Width > full.PixelWidth || crop.Y + crop.Height > full.PixelHeight) continue;
            var image = new CroppedBitmap(full, crop);
            image.Freeze();
            var overlay = new ScreenshotOverlayWindow(image, new ScreenPixelRect(b.Left, b.Top, b.Width, b.Height));
            overlay.Selected += (bitmap, rect) =>
            {
                CloseOverlays();
                var editor = new ScreenshotEditorWindow(bitmap, rect, saveFolder, rememberFolder, log);
                editor.ShowAtSelection();
            };
            overlay.Cancelled += CloseOverlays;
            Overlays.Add(overlay);
        }

        foreach (var overlay in Overlays) overlay.ShowOnMonitor();
        // Фокус — окну на мониторе с курсором: там Esc и Enter.
        var cursor = Forms.Cursor.Position;
        (Overlays.FirstOrDefault(o => o.Contains(cursor.X, cursor.Y)) ?? Overlays.FirstOrDefault())?.Activate();
    }

    private static void CloseOverlays()
    {
        var copy = Overlays.ToList();
        Overlays.Clear();
        foreach (var overlay in copy) overlay.Close();
    }

    private static BitmapSource CaptureScreen(Drawing.Rectangle area)
    {
        using var bitmap = new Drawing.Bitmap(area.Width, area.Height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(area.Left, area.Top, 0, 0, area.Size, Drawing.CopyPixelOperation.SourceCopy);
        }

        var hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            converted.Freeze();
            return converted;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    internal static class Native
    {
        public const uint SwpNoSize = 0x0001;
        public const uint SwpNoZOrder = 0x0004;
        public const uint SwpNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)] public struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct NativePoint { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        public static NativeRect WorkAreaAt(int x, int y)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            var monitor = MonitorFromPoint(new NativePoint { X = x, Y = y }, 2);
            return GetMonitorInfo(monitor, ref info) ? info.Work : new NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        }
    }
}

/// <summary>Затемнённый снимок одного монитора с выделением области мышью.</summary>
public sealed class ScreenshotOverlayWindow : Window
{
    private readonly BitmapSource _image;
    private readonly ScreenPixelRect _bounds;
    private readonly Grid _root = new();
    private readonly Path _shade = new() { Fill = new SolidColorBrush(WpfColor.FromArgb(0x8C, 0, 0, 0)), IsHitTestVisible = false };
    private readonly System.Windows.Shapes.Rectangle _frame = new()
    {
        Stroke = new SolidColorBrush(WpfColor.FromRgb(0xE1, 0x1D, 0x2E)),
        StrokeThickness = 1.5,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Border _sizeLabel = new();
    private readonly TextBlock _sizeText = new() { FontSize = 12, Foreground = System.Windows.Media.Brushes.White };
    private WpfPoint? _start;
    private WpfRect _selection;

    public event Action<BitmapSource, ScreenPixelRect>? Selected;
    public event Action? Cancelled;

    public ScreenshotOverlayWindow(BitmapSource image, ScreenPixelRect bounds)
    {
        _image = image;
        _bounds = bounds;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "WideS — скриншот";
        Cursor = System.Windows.Input.Cursors.Cross;
        Background = System.Windows.Media.Brushes.Black;
        Width = 400;
        Height = 300;

        _root.Children.Add(new System.Windows.Controls.Image { Source = image, Stretch = Stretch.Fill });
        _root.Children.Add(_shade);
        _root.Children.Add(_frame);
        _sizeLabel.Background = new SolidColorBrush(WpfColor.FromArgb(0xE6, 0x1A, 0x1A, 0x1B));
        _sizeLabel.CornerRadius = new CornerRadius(6);
        _sizeLabel.Padding = new Thickness(8, 3, 8, 3);
        _sizeLabel.HorizontalAlignment = HorizontalAlignment.Left;
        _sizeLabel.VerticalAlignment = VerticalAlignment.Top;
        _sizeLabel.Visibility = Visibility.Collapsed;
        _sizeLabel.IsHitTestVisible = false;
        _sizeLabel.Child = _sizeText;
        _root.Children.Add(_sizeLabel);

        var hint = new Border
        {
            Background = new SolidColorBrush(WpfColor.FromArgb(0xEE, 0x1A, 0x1A, 0x1B)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x55, 0xE1, 0x1D, 0x2E)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 7, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 18, 0, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "Выделите область мышью  ·  Enter — весь экран  ·  Esc — отмена",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(0xE6, 0xE6, 0xE6))
            }
        };
        _root.Children.Add(hint);
        Content = _root;

        Loaded += (_, _) => UpdateShade();
        SizeChanged += (_, _) => UpdateShade();
        MouseLeftButtonDown += (_, e) => { _start = e.GetPosition(_root); CaptureMouse(); hint.Visibility = Visibility.Collapsed; };
        MouseMove += (_, e) => { if (_start is { } s && e.LeftButton == MouseButtonState.Pressed) UpdateSelection(s, e.GetPosition(_root)); };
        MouseLeftButtonUp += (_, e) =>
        {
            ReleaseMouseCapture();
            if (_start is null) return;
            _start = null;
            if (_selection.Width < 4 || _selection.Height < 4)
            {
                _selection = WpfRect.Empty;
                _frame.Visibility = Visibility.Collapsed;
                _sizeLabel.Visibility = Visibility.Collapsed;
                UpdateShade();
                return;
            }

            Finish(_selection);
        };
        MouseRightButtonUp += (_, _) => Cancelled?.Invoke();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Cancelled?.Invoke(); e.Handled = true; }
            else if (e.Key == Key.Enter) { Finish(new WpfRect(0, 0, _root.ActualWidth, _root.ActualHeight)); e.Handled = true; }
        };
    }

    public bool Contains(int x, int y) =>
        x >= _bounds.Left && x < _bounds.Left + _bounds.Width && y >= _bounds.Top && y < _bounds.Top + _bounds.Height;

    public void ShowOnMonitor()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        // Сначала на монитор (WPF примет его DPI), затем точный прямоугольник монитора в пикселях.
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, _bounds.Left + 10, _bounds.Top + 10, 0, 0,
            ScreenshotService.Native.SwpNoSize | ScreenshotService.Native.SwpNoZOrder | ScreenshotService.Native.SwpNoActivate);
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
            ScreenshotService.Native.SwpNoZOrder | ScreenshotService.Native.SwpNoActivate);
        Show();
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
            ScreenshotService.Native.SwpNoZOrder | ScreenshotService.Native.SwpNoActivate);
    }

    private void UpdateSelection(WpfPoint a, WpfPoint b)
    {
        _selection = new WpfRect(a, b);
        _frame.Visibility = Visibility.Visible;
        _frame.Margin = new Thickness(_selection.X, _selection.Y, 0, 0);
        _frame.Width = _selection.Width;
        _frame.Height = _selection.Height;
        var (sx, sy) = PixelScale();
        _sizeText.Text = $"{Math.Round(_selection.Width * sx)} × {Math.Round(_selection.Height * sy)}";
        _sizeLabel.Visibility = Visibility.Visible;
        var labelTop = _selection.Y > 30 ? _selection.Y - 28 : _selection.Bottom + 6;
        _sizeLabel.Margin = new Thickness(_selection.X, labelTop, 0, 0);
        UpdateShade();
    }

    private (double X, double Y) PixelScale() =>
        (_root.ActualWidth > 0 ? _image.PixelWidth / _root.ActualWidth : 1, _root.ActualHeight > 0 ? _image.PixelHeight / _root.ActualHeight : 1);

    private void UpdateShade()
    {
        var all = new RectangleGeometry(new WpfRect(0, 0, Math.Max(1, _root.ActualWidth), Math.Max(1, _root.ActualHeight)));
        _shade.Data = _selection.IsEmpty || _selection.Width <= 0
            ? all
            : new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(_selection));
    }

    private void Finish(WpfRect selection)
    {
        var (sx, sy) = PixelScale();
        var x = (int)Math.Clamp(Math.Round(selection.X * sx), 0, _image.PixelWidth - 1);
        var y = (int)Math.Clamp(Math.Round(selection.Y * sy), 0, _image.PixelHeight - 1);
        var w = (int)Math.Clamp(Math.Round(selection.Width * sx), 1, _image.PixelWidth - x);
        var h = (int)Math.Clamp(Math.Round(selection.Height * sy), 1, _image.PixelHeight - y);
        var crop = new CroppedBitmap(_image, new Int32Rect(x, y, w, h));
        crop.Freeze();
        Selected?.Invoke(crop, new ScreenPixelRect(_bounds.Left + x, _bounds.Top + y, w, h));
    }
}

// ================== Пометки ==================

internal abstract class Annotation
{
    public WpfColor Color { get; init; }
    public double Thickness { get; init; }
    public abstract void Render(DrawingContext dc, BitmapSource source);

    protected static WpfBrush MakeBrush(WpfColor color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    protected static System.Windows.Media.Pen MakePen(WpfColor color, double width)
    {
        var p = new System.Windows.Media.Pen(MakeBrush(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }
}

internal sealed class ArrowAnnotation : Annotation
{
    public WpfPoint From { get; set; }
    public WpfPoint To { get; set; }

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        var v = To - From;
        var length = v.Length;
        if (length < 2) return;
        v.Normalize();
        var head = Math.Max(14, Thickness * 4.2);
        var normal = new Vector(-v.Y, v.X);
        var basePoint = To - v * Math.Min(head, length);
        dc.DrawLine(MakePen(Color, Thickness), From, basePoint + v * 1);
        var tri = new StreamGeometry();
        using (var ctx = tri.Open())
        {
            ctx.BeginFigure(To, true, true);
            ctx.LineTo(basePoint + normal * head * 0.5, true, true);
            ctx.LineTo(basePoint - normal * head * 0.5, true, true);
        }

        tri.Freeze();
        dc.DrawGeometry(MakeBrush(Color), new System.Windows.Media.Pen(MakeBrush(Color), 1) { LineJoin = PenLineJoin.Round }, tri);
    }
}

internal sealed class RectAnnotation : Annotation
{
    public WpfRect Rect { get; set; }

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        if (Rect.Width < 1 || Rect.Height < 1) return;
        dc.DrawRoundedRectangle(null, MakePen(Color, Thickness), Rect, 3, 3);
    }
}

internal sealed class StrokeAnnotation : Annotation
{
    public List<WpfPoint> Points { get; } = new();
    public bool Highlighter { get; init; }

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        if (Points.Count < 2) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(Points[0], false, false);
            ctx.PolyLineTo(Points.Skip(1).ToList(), true, true);
        }

        g.Freeze();
        var color = Highlighter ? WpfColor.FromArgb(0x66, Color.R, Color.G, Color.B) : Color;
        dc.DrawGeometry(null, MakePen(color, Highlighter ? Thickness * 4 : Thickness), g);
    }
}

internal sealed class TextAnnotation : Annotation
{
    public WpfPoint At { get; init; }
    public string Text { get; init; } = "";
    public double FontSize => 14 + Thickness * 3;

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;
        var text = new FormattedText(Text, System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            FontSize, MakeBrush(Color), 1.0);
        var geometry = text.BuildGeometry(At);
        dc.DrawGeometry(null, new System.Windows.Media.Pen(MakeBrush(WpfColor.FromArgb(0xB0, 0, 0, 0)), Math.Max(3, FontSize / 7)) { LineJoin = PenLineJoin.Round }, geometry);
        dc.DrawGeometry(MakeBrush(Color), null, geometry);
    }
}

internal sealed class CounterAnnotation : Annotation
{
    public WpfPoint At { get; init; }
    public int Number { get; init; }

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        var r = 12 + Thickness * 1.6;
        dc.DrawEllipse(MakeBrush(Color), new System.Windows.Media.Pen(MakeBrush(WpfColor.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)), 2), At, r, r);
        var light = Color.R * 0.299 + Color.G * 0.587 + Color.B * 0.114 > 170;
        var text = new FormattedText(Number.ToString(), System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            r * 1.15, MakeBrush(light ? Colors.Black : Colors.White), 1.0);
        dc.DrawText(text, new WpfPoint(At.X - text.Width / 2, At.Y - text.Height / 2));
    }
}

internal sealed class PixelateAnnotation : Annotation
{
    public WpfRect Rect { get; set; }
    private BitmapSource? _small;
    private Int32Rect _cached;

    public override void Render(DrawingContext dc, BitmapSource source)
    {
        var x = (int)Math.Max(0, Math.Floor(Rect.X));
        var y = (int)Math.Max(0, Math.Floor(Rect.Y));
        var w = (int)Math.Min(source.PixelWidth - x, Math.Ceiling(Rect.Width));
        var h = (int)Math.Min(source.PixelHeight - y, Math.Ceiling(Rect.Height));
        if (w < 2 || h < 2) return;
        var area = new Int32Rect(x, y, w, h);
        if (_small is null || !_cached.Equals(area))
        {
            var block = Math.Max(6.0, Math.Min(w, h) / 6.0);
            block = Math.Min(block, 14);
            var crop = new CroppedBitmap(source, area);
            _small = new TransformedBitmap(crop, new ScaleTransform(Math.Max(1.0 / w, 1.0 / block), Math.Max(1.0 / h, 1.0 / block)));
            _small.Freeze();
            _cached = area;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var g = group.Open())
        {
            g.DrawImage(_small, new WpfRect(x, y, w, h));
        }

        dc.DrawDrawing(group);
    }
}

/// <summary>Снимок + пометки в пикселях снимка. Тот же рендер — на экран и в итоговую картинку.</summary>
internal sealed class AnnotationSurface : FrameworkElement
{
    public AnnotationSurface(BitmapSource source)
    {
        Source = source;
        Width = source.PixelWidth;
        Height = source.PixelHeight;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public BitmapSource Source { get; }
    public List<Annotation> Items { get; } = new();
    public Annotation? Draft { get; set; }

    public void RenderAll(DrawingContext dc, bool includeDraft)
    {
        dc.DrawImage(Source, new WpfRect(0, 0, Source.PixelWidth, Source.PixelHeight));
        foreach (var item in Items) item.Render(dc, Source);
        if (includeDraft) Draft?.Render(dc, Source);
    }

    protected override void OnRender(DrawingContext dc) => RenderAll(dc, includeDraft: true);

    public BitmapSource Export()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) RenderAll(dc, includeDraft: false);
        var bitmap = new RenderTargetBitmap(Source.PixelWidth, Source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}

// ================== Редактор ==================

public sealed class ScreenshotEditorWindow : Window
{
    private static readonly (string Key, string Title, string Icon, Key Shortcut)[] Tools =
    [
        ("arrow", "Стрелка (A)", "arrow", Key.A),
        ("rect", "Рамка (R)", "square", Key.R),
        ("pen", "Карандаш (P)", "pen", Key.P),
        ("marker", "Маркер (M)", "highlighter", Key.M),
        ("text", "Текст (T)", "text", Key.T),
        ("pixelate", "Скрыть пикселями (B)", "pixelate", Key.B),
        ("counter", "Номер шага (N)", "counter", Key.N)
    ];

    private static readonly WpfColor[] Palette =
    [
        WpfColor.FromRgb(0xE1, 0x1D, 0x2E), WpfColor.FromRgb(0xFF, 0xC4, 0x00), WpfColor.FromRgb(0x22, 0xC5, 0x5E),
        WpfColor.FromRgb(0x3B, 0x82, 0xF6), WpfColor.FromRgb(0xFF, 0xFF, 0xFF), WpfColor.FromRgb(0x11, 0x11, 0x11)
    ];

    public static ScreenshotEditorWindow? Current { get; private set; }

    private readonly AnnotationSurface _surface;
    private readonly Grid _stage = new();
    private readonly Canvas _overlay = new();
    private readonly ScreenPixelRect _rect;
    private readonly Func<string> _saveFolder;
    private readonly Action<string> _rememberFolder;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Border> _toolButtons = new();
    private readonly List<Border> _swatches = new();
    private readonly TextBlock _status = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private string _tool = "arrow";
    private WpfColor _color = Palette[0];
    private double _thickness = 4;
    private WpfPoint? _down;
    private int _counter = 1;
    private WpfTextBox? _textInput;
    private WpfPoint _textAt;

    public ScreenshotEditorWindow(BitmapSource image, ScreenPixelRect rect, Func<string> saveFolder, Action<string> rememberFolder, Action<string> log)
    {
        Current = this;
        _rect = rect;
        _saveFolder = saveFolder;
        _rememberFolder = rememberFolder;
        _log = log;
        _surface = new AnnotationSurface(image);
        Title = "WideS — скриншот";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;

        _overlay.Width = image.PixelWidth;
        _overlay.Height = image.PixelHeight;
        _stage.Children.Add(_surface);
        _stage.Children.Add(_overlay);
        _stage.LayoutTransform = _scale;
        _stage.Cursor = System.Windows.Input.Cursors.Cross;
        _stage.Background = System.Windows.Media.Brushes.Transparent;

        var frame = new Border
        {
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xCC, 0xE1, 0x1D, 0x2E)),
            Child = _stage,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var layout = new StackPanel { Margin = new Thickness(14) };
        layout.Children.Add(frame);
        layout.Children.Add(BuildToolbar());
        Content = layout;

        _stage.MouseLeftButtonDown += Stage_MouseDown;
        _stage.MouseMove += Stage_MouseMove;
        _stage.MouseLeftButtonUp += Stage_MouseUp;
        PreviewMouseWheel += (_, e) => ChangeThickness(e.Delta > 0 ? 1 : -1);
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) => { if (Current == this) Current = null; };
        Deactivated += (_, _) => CommitText();
    }

    public void ShowAtSelection()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, _rect.Left, _rect.Top, 0, 0,
            ScreenshotService.Native.SwpNoSize | ScreenshotService.Native.SwpNoZOrder | ScreenshotService.Native.SwpNoActivate);
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = ScreenshotService.Native.WorkAreaAt(_rect.Left + _rect.Width / 2, _rect.Top + _rect.Height / 2);
        // 1 пиксель снимка = 1 пиксель экрана; если область не помещается с панелью — уменьшаем.
        var fit = Math.Min(1.0, Math.Min((work.Right - work.Left - 60) / (double)_rect.Width, (work.Bottom - work.Top - 120) / (double)_rect.Height));
        _scale.ScaleX = _scale.ScaleY = fit / dpi.DpiScaleX;
        Show();
        UpdateLayout();
        PlaceOverSelection(handle, work);
        Activate();
        _status.Text = "Enter — в буфер";
    }

    private void PlaceOverSelection(IntPtr handle, ScreenshotService.Native.NativeRect work)
    {
        if (!ScreenshotService.Native.GetWindowRect(handle, out var r)) return;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        var dpi = VisualTreeHelper.GetDpi(this);
        var inset = (int)Math.Round((14 + 1.5) * dpi.DpiScaleX);
        var left = Math.Clamp(_rect.Left - inset, work.Left, Math.Max(work.Left, work.Right - w));
        var top = Math.Clamp(_rect.Top - inset, work.Top, Math.Max(work.Top, work.Bottom - h));
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0,
            ScreenshotService.Native.SwpNoSize | ScreenshotService.Native.SwpNoZOrder);
    }

    // ---------- Панель ----------

    private FrameworkElement BuildToolbar()
    {
        var bar = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        bar.SetResourceReference(Border.BackgroundProperty, "SurfaceSolidBrush");
        bar.SetResourceReference(Border.BorderBrushProperty, "HairlineStrongBrush");
        if (!PerformanceProfile.ReducedEffects)
        {
            bar.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black };
        }

        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        foreach (var tool in Tools)
        {
            var key = tool.Key;
            var button = ToolButton(tool.Icon, tool.Title, () => SelectTool(key));
            _toolButtons[key] = button;
            row.Children.Add(button);
        }

        row.Children.Add(Divider());
        foreach (var color in Palette)
        {
            var c = color;
            var swatch = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(3, 0, 3, 0),
                Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Цвет",
                Tag = c
            };
            swatch.MouseLeftButtonUp += (_, _) => SelectColor(c);
            _swatches.Add(swatch);
            row.Children.Add(swatch);
        }

        row.Children.Add(Divider());
        row.Children.Add(ToolButton("undo", "Отменить (Ctrl+Z)", Undo));
        row.Children.Add(ToolButton("pin", "Закрепить поверх окон", Pin));
        row.Children.Add(ToolButton("download", "Сохранить файл (Ctrl+S)", Save));
        row.Children.Add(Divider());

        var copyContent = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        copyContent.Children.Add(UiIconFactory.CreateInherit("copy", 16));
        copyContent.Children.Add(new TextBlock { Text = "Копировать", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var copy = new System.Windows.Controls.Button { Content = copyContent, Margin = new Thickness(2, 0, 4, 0), ToolTip = "В буфер обмена (Enter, Ctrl+C)" };
        copy.SetResourceReference(StyleProperty, "PrimaryButton");
        copy.Click += (_, _) => CopyAndClose();
        row.Children.Add(copy);
        row.Children.Add(ToolButton("close", "Закрыть (Esc)", Close));

        _status.FontSize = 11;
        _status.Margin = new Thickness(8, 0, 6, 0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        row.Children.Add(_status);

        bar.Child = row;
        SelectTool(_tool);
        SelectColor(_color);
        return bar;
    }

    private static FrameworkElement Divider()
    {
        var line = new Border { Width = 1, Height = 22, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        line.SetResourceReference(Border.BackgroundProperty, "HairlineStrongBrush");
        return line;
    }

    private Border ToolButton(string icon, string tip, Action click)
    {
        var button = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(1, 0, 1, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = System.Windows.Media.Brushes.Transparent,
            Background = System.Windows.Media.Brushes.Transparent,
            ToolTip = tip,
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = UiIconFactory.CreateInherit(icon, 18)
        };
        ((FrameworkElement)button.Child).HorizontalAlignment = HorizontalAlignment.Center;
        ((FrameworkElement)button.Child).VerticalAlignment = VerticalAlignment.Center;
        button.SetResourceReference(TextElement.ForegroundProperty, "IconBrush");
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.MouseEnter += (_, _) => { if (!IsActiveTool(button)) button.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush"); };
        button.MouseLeave += (_, _) => { if (!IsActiveTool(button)) button.Background = System.Windows.Media.Brushes.Transparent; };
        button.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return button;
    }

    private bool IsActiveTool(Border button) => _toolButtons.TryGetValue(_tool, out var active) && active == button;

    private void SelectTool(string key)
    {
        CommitText();
        _tool = key;
        foreach (var (k, b) in _toolButtons)
        {
            var active = k == key;
            if (active)
            {
                b.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
                b.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
                b.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            }
            else
            {
                b.Background = System.Windows.Media.Brushes.Transparent;
                b.BorderBrush = System.Windows.Media.Brushes.Transparent;
                b.SetResourceReference(TextElement.ForegroundProperty, "IconBrush");
            }
        }

        _stage.Cursor = key == "text" ? System.Windows.Input.Cursors.IBeam : System.Windows.Input.Cursors.Cross;
    }

    private void SelectColor(WpfColor color)
    {
        _color = color;
        foreach (var s in _swatches)
        {
            s.BorderBrush = (WpfColor)s.Tag == color
                ? new SolidColorBrush(Colors.White)
                : new SolidColorBrush(WpfColor.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        }

        if (_textInput is not null) _textInput.Foreground = new SolidColorBrush(color);
    }

    private void ChangeThickness(int delta)
    {
        _thickness = Math.Clamp(_thickness + delta, 1, 14);
        _status.Text = $"Толщина {_thickness:0}";
    }

    // ---------- Рисование ----------

    private WpfPoint Clamp(WpfPoint p) => new(Math.Clamp(p.X, 0, _surface.Width), Math.Clamp(p.Y, 0, _surface.Height));

    private void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var p = Clamp(e.GetPosition(_surface));
        if (_textInput is not null)
        {
            CommitText();
            return;
        }

        switch (_tool)
        {
            case "text":
                BeginText(p);
                e.Handled = true;
                return;
            case "counter":
                _surface.Items.Add(new CounterAnnotation { At = p, Number = _counter++, Color = _color, Thickness = _thickness });
                _surface.InvalidateVisual();
                e.Handled = true;
                return;
        }

        _down = p;
        _surface.Draft = _tool switch
        {
            "rect" => new RectAnnotation { Rect = new WpfRect(p, p), Color = _color, Thickness = _thickness },
            "pixelate" => new PixelateAnnotation { Rect = new WpfRect(p, p), Color = _color, Thickness = _thickness },
            "pen" => NewStroke(p, false),
            "marker" => NewStroke(p, true),
            _ => new ArrowAnnotation { From = p, To = p, Color = _color, Thickness = _thickness }
        };
        _stage.CaptureMouse();
        e.Handled = true;
    }

    private StrokeAnnotation NewStroke(WpfPoint p, bool highlighter)
    {
        var stroke = new StrokeAnnotation { Highlighter = highlighter, Color = highlighter && _color == Palette[0] ? Palette[1] : _color, Thickness = _thickness };
        stroke.Points.Add(p);
        return stroke;
    }

    private void Stage_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_down is not { } start || _surface.Draft is null) return;
        var p = Clamp(e.GetPosition(_surface));
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (_surface.Draft)
        {
            case ArrowAnnotation arrow: arrow.To = shift ? Snap(start, p) : p; break;
            case RectAnnotation rect: rect.Rect = new WpfRect(start, p); break;
            case PixelateAnnotation pix: pix.Rect = new WpfRect(start, p); break;
            case StrokeAnnotation stroke:
                if ((stroke.Points[^1] - p).Length >= 1.5) stroke.Points.Add(p);
                break;
        }

        _surface.InvalidateVisual();
    }

    /// <summary>Shift — стрелка по горизонтали, вертикали или под 45°.</summary>
    private static WpfPoint Snap(WpfPoint a, WpfPoint b)
    {
        var v = b - a;
        var angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
        return a + new Vector(Math.Cos(angle), Math.Sin(angle)) * v.Length;
    }

    private void Stage_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _stage.ReleaseMouseCapture();
        if (_down is null || _surface.Draft is null) return;
        _down = null;
        var draft = _surface.Draft;
        _surface.Draft = null;
        var keep = draft switch
        {
            ArrowAnnotation a => (a.To - a.From).Length > 4,
            RectAnnotation r => r.Rect.Width > 2 && r.Rect.Height > 2,
            PixelateAnnotation p => p.Rect.Width > 2 && p.Rect.Height > 2,
            StrokeAnnotation s => s.Points.Count > 1,
            _ => true
        };
        if (keep) _surface.Items.Add(draft);
        _surface.InvalidateVisual();
    }

    private void BeginText(WpfPoint p)
    {
        _textAt = p;
        var size = 14 + _thickness * 3;
        _textInput = new WpfTextBox
        {
            MinWidth = 60,
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            Foreground = new SolidColorBrush(_color),
            Background = new SolidColorBrush(WpfColor.FromArgb(0x66, 0, 0, 0)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xAA, 0xE1, 0x1D, 0x2E)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
            AcceptsReturn = true,
            CaretBrush = System.Windows.Media.Brushes.White
        };
        Canvas.SetLeft(_textInput, p.X - 2);
        Canvas.SetTop(_textInput, p.Y - 2);
        _overlay.Children.Add(_textInput);
        _textInput.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { CommitText(); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
        };
        _textInput.Loaded += (_, _) => _textInput?.Focus();
        _status.Text = "Enter — готово, Shift+Enter — новая строка";
    }

    private void CommitText()
    {
        if (_textInput is null) return;
        var text = _textInput.Text;
        _overlay.Children.Remove(_textInput);
        _textInput = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            _surface.Items.Add(new TextAnnotation { At = _textAt, Text = text, Color = _color, Thickness = _thickness });
            _surface.InvalidateVisual();
        }

        _status.Text = "Enter — в буфер";
    }

    private void CancelText()
    {
        if (_textInput is null) return;
        _overlay.Children.Remove(_textInput);
        _textInput = null;
        _status.Text = "Enter — в буфер";
    }

    private void Undo()
    {
        if (_textInput is not null) { CancelText(); return; }
        if (_surface.Items.Count == 0) return;
        if (_surface.Items[^1] is CounterAnnotation) _counter = Math.Max(1, _counter - 1);
        _surface.Items.RemoveAt(_surface.Items.Count - 1);
        _surface.InvalidateVisual();
    }

    // ---------- Действия ----------

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_textInput is not null && _textInput.IsKeyboardFocusWithin) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (e.Key == Key.Enter || ctrl && e.Key == Key.C) { CopyAndClose(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Z) { Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; return; }
        if (!ctrl && Keyboard.Modifiers == ModifierKeys.None)
        {
            var tool = Tools.FirstOrDefault(t => t.Shortcut == e.Key);
            if (tool.Key is not null) { SelectTool(tool.Key); e.Handled = true; }
        }
    }

    private BitmapSource Result()
    {
        CommitText();
        return _surface.Export();
    }

    private void CopyAndClose()
    {
        var image = Result();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetImage(image);
                _log("Скриншот скопирован в буфер обмена.");
                Close();
                return;
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(80);
            }
        }

        _status.Text = "Буфер обмена занят — попробуйте ещё раз";
    }

    private void Save()
    {
        var image = Result();
        var folder = _saveFolder();
        try { Directory.CreateDirectory(folder); } catch { }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить скриншот",
            Filter = "PNG|*.png|JPEG|*.jpg",
            FileName = $"Скриншот {DateTime.Now:yyyy-MM-dd HHmmss}.png",
            InitialDirectory = Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };
        Topmost = false;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
        }
        finally
        {
            Topmost = true;
        }

        BitmapEncoder encoder = dialog.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            ? new JpegBitmapEncoder { QualityLevel = 92 }
            : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(dialog.FileName)) encoder.Save(stream);
        var dir = System.IO.Path.GetDirectoryName(dialog.FileName);
        if (!string.IsNullOrEmpty(dir)) _rememberFolder(dir);
        _log("Скриншот сохранён: " + dialog.FileName);
        Close();
    }

    private void Pin()
    {
        var image = Result();
        var handle = new WindowInteropHelper(this).Handle;
        ScreenshotService.Native.GetWindowRect(handle, out var r);
        var dpi = VisualTreeHelper.GetDpi(this);
        var inset = (int)Math.Round((14 + 1.5) * dpi.DpiScaleX);
        var pin = new PinnedImageWindow(image, _scale.ScaleX, _log);
        pin.ShowAt(r.Left + inset, r.Top + inset);
        Close();
    }
}

/// <summary>Скриншот, закреплённый поверх окон: перетаскивание мышью, колесо — масштаб, двойной щелчок или Esc — закрыть.</summary>
public sealed class PinnedImageWindow : Window
{
    private readonly BitmapSource _image;
    private readonly ScaleTransform _scale;
    private readonly Action<string> _log;

    public PinnedImageWindow(BitmapSource image, double scale, Action<string> log)
    {
        _image = image;
        _log = log;
        _scale = new ScaleTransform(scale, scale);
        Title = "WideS — закреплённый скриншот";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = new SolidColorBrush(WpfColor.FromRgb(0xE1, 0x1D, 0x2E));
        var picture = new System.Windows.Controls.Image { Source = image, Width = image.PixelWidth, Height = image.PixelHeight, LayoutTransform = _scale };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        Content = new Border { BorderThickness = new Thickness(1.5), BorderBrush = Background, Child = picture };
        ToolTip = "Перетащите мышью · колесо — масштаб · двойной щелчок или Esc — закрыть";

        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "Копировать" };
        copy.Click += (_, _) =>
        {
            try { System.Windows.Clipboard.SetImage(_image); _log("Скриншот скопирован в буфер обмена."); } catch (COMException) { }
        };
        var close = new MenuItem { Header = "Закрыть" };
        close.Click += (_, _) => Close();
        menu.Items.Add(copy);
        menu.Items.Add(close);
        ContextMenu = menu;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { Close(); return; }
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        MouseWheel += (_, e) =>
        {
            var next = Math.Clamp(_scale.ScaleX * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.1, 4);
            _scale.ScaleX = _scale.ScaleY = next;
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public void ShowAt(int left, int top)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0,
            ScreenshotService.Native.SwpNoSize | ScreenshotService.Native.SwpNoZOrder | ScreenshotService.Native.SwpNoActivate);
        Show();
        ScreenshotService.Native.SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0,
            ScreenshotService.Native.SwpNoSize | ScreenshotService.Native.SwpNoZOrder);
        Activate();
    }
}
