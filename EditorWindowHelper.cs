using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DevCockpit;

public static class EditorWindowHelper
{
    private static readonly Dictionary<Guid, Window> OpenWindows = new();

    public static void MinimizeWindow(Window window) => window.WindowState = WindowState.Minimized;

    /// <summary>
    /// 2.1.1: окно целиком внутри рабочей области своего монитора (без панели задач):
    /// высота/ширина не больше экрана, края не уходят за границы. keepBottom — растущее окно
    /// у нижнего края (напоминание) поднимается вверх, а не уезжает под панель задач.
    /// </summary>
    public static void FitToWorkArea(Window window, bool keepBottom = false)
    {
        if (window.WindowState != WindowState.Normal) return;
        var source = PresentationSource.FromVisual(window);
        var handle = new WindowInteropHelper(window).Handle;
        if (source?.CompositionTarget is null || handle == IntPtr.Zero) return;
        var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var fromDevice = source.CompositionTarget.TransformFromDevice;
        var topLeft = fromDevice.Transform(new System.Windows.Point(area.Left, area.Top));
        var bottomRight = fromDevice.Transform(new System.Windows.Point(area.Right, area.Bottom));
        const double gap = 8;
        var maxWidth = bottomRight.X - topLeft.X - gap * 2;
        var maxHeight = bottomRight.Y - topLeft.Y - gap * 2;
        if (maxWidth <= 100 || maxHeight <= 100) return;

        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        if (double.IsNaN(width) || double.IsNaN(height)) return;
        if (window.MaxHeight > maxHeight) window.MaxHeight = maxHeight;
        if (window.MaxWidth > maxWidth) window.MaxWidth = maxWidth;
        if (window.MinHeight > maxHeight) window.MinHeight = maxHeight;
        if (window.MinWidth > maxWidth) window.MinWidth = maxWidth;
        if (height > maxHeight) { height = maxHeight; if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Width) window.Height = height; }
        if (width > maxWidth) { width = maxWidth; if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Height) window.Width = width; }

        var left = window.Left;
        var top = window.Top;
        if (keepBottom) top = bottomRight.Y - gap - height;
        if (double.IsNaN(left) || double.IsNaN(top)) return;
        left = Math.Min(Math.Max(left, topLeft.X + gap), bottomRight.X - gap - width);
        top = Math.Min(Math.Max(top, topLeft.Y + gap), bottomRight.Y - gap - height);
        if (Math.Abs(left - window.Left) > 0.5) window.Left = left;
        if (Math.Abs(top - window.Top) > 0.5) window.Top = top;
    }

    private static bool _fitHooked;

    /// <summary>Подключить FitToWorkArea ко всем окнам приложения, кроме главного и Dock (у них своё размещение).</summary>
    public static void HookFitToWorkAreaForAllWindows()
    {
        if (_fitHooked) return;
        _fitHooked = true;
        static bool Eligible(object sender) => sender is Window w && w is not MainWindow && w is not FloatingDockWindow && w is not RadialMenuWindow && w is not ClipboardHistoryWindow && w is not ScreenshotOverlayWindow && w is not ScreenshotEditorWindow && w is not PinnedImageWindow && w is not DynamicIslandWindow;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (!Eligible(sender)) return;
            var w = (Window)sender;
            w.Dispatcher.BeginInvoke(() => FitToWorkArea(w), System.Windows.Threading.DispatcherPriority.Loaded);
        }));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, e) =>
        {
            if (!Eligible(sender) || !e.HeightChanged || !((Window)sender).IsLoaded) return;
            var w = (Window)sender;
            w.Dispatcher.BeginInvoke(() => FitToWorkArea(w), System.Windows.Threading.DispatcherPriority.Loaded);
        }));
    }

    private sealed class RollUpState
    {
        public double Height;
        public double MinHeight;
        public GridLength BodyHeight;
        public GridLength FooterHeight;
        public ResizeMode ResizeMode;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, RollUpState> RollUps = new();

    public static bool IsRolledUp(Window window) => RollUps.TryGetValue(window, out _);

    /// <summary>
    /// «Свернуть в полоску»: окно заметки сжимается до шапки (как свёрнутое окно в macOS / roll-up в Linux),
    /// оставаясь на экране. Повторный вызов разворачивает в прежний размер. Возвращает true, если окно свёрнуто.
    /// </summary>
    public static bool ToggleRollUp(
        Window window,
        System.Windows.Controls.RowDefinition bodyRow,
        System.Windows.Controls.RowDefinition footerRow,
        params UIElement[] parts)
    {
        if (RollUps.TryGetValue(window, out var state))
        {
            foreach (var part in parts) part.Visibility = Visibility.Visible;
            bodyRow.Height = state.BodyHeight;
            footerRow.Height = state.FooterHeight;
            window.ResizeMode = state.ResizeMode;
            window.MinHeight = state.MinHeight;
            window.Height = state.Height;
            RollUps.Remove(window);
            return false;
        }

        if (window.WindowState == WindowState.Maximized)
        {
            window.WindowState = WindowState.Normal;
        }

        state = new RollUpState
        {
            Height = window.ActualHeight,
            MinHeight = window.MinHeight,
            BodyHeight = bodyRow.Height,
            FooterHeight = footerRow.Height,
            ResizeMode = window.ResizeMode
        };
        RollUps.Add(window, state);
        foreach (var part in parts) part.Visibility = Visibility.Collapsed;
        bodyRow.Height = new GridLength(0);
        footerRow.Height = new GridLength(0);
        window.MinHeight = 0;
        window.ResizeMode = ResizeMode.CanMinimize;
        // Шапка 56 + поля тени рамки (DialogFrame: Margin 12 со всех сторон) + рамка 1+1.
        window.Height = 56 + 24 + 2;
        return true;
    }

    public static void TitleBar_MouseLeftButtonDown(Window window, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            window.WindowState = window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        if (window.WindowState == WindowState.Maximized)
        {
            RestoreFromMaximizedForDrag(window, e.GetPosition(window));
        }

        try
        {
            window.DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove может бросить, если кнопка мыши уже отпущена.
        }
    }

    /// <summary>Стандарт Windows: drag с развёрнутого окна → restore под курсором, затем move.</summary>
    public static void RestoreFromMaximizedForDrag(Window window, System.Windows.Point mouseInWindow)
    {
        // PointToScreen возвращает физические пиксели, а Left/Top/Width/Height — DIP:
        // без пересчёта при масштабе 125–175% окно «отпрыгивало» от курсора.
        var screenPx = window.PointToScreen(mouseInWindow);
        var dpi = VisualTreeHelper.GetDpi(window);
        var cursorX = screenPx.X / dpi.DpiScaleX;
        var cursorY = screenPx.Y / dpi.DpiScaleY;
        // Рабочая область монитора под курсором, а не всегда основного (SystemParameters.WorkArea):
        // иначе окно со второго монитора перескакивало на первый.
        var wa = WindowBoundsService.GetWorkAreaForScreenPoint(window, (int)screenPx.X, (int)screenPx.Y);
        var restore = window.RestoreBounds;
        var widthRatio = window.ActualWidth > 0 ? mouseInWindow.X / window.ActualWidth : 0.5;
        var width = restore.IsEmpty ? window.Width : Math.Min(restore.Width, wa.Width);
        var height = restore.IsEmpty ? window.Height : Math.Min(restore.Height, wa.Height);

        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        window.Left = cursorX - (width * widthRatio);
        window.Top = Math.Max(cursorY - mouseInWindow.Y, wa.Top);

        if (window.Left < wa.Left) window.Left = wa.Left;
        if (window.Left + window.Width > wa.Right) window.Left = wa.Right - window.Width;
        if (window.Top < wa.Top) window.Top = wa.Top;
    }

    /// <summary>Показать окно на мониторе владельца и вывести на передний план только при открытии.</summary>
    public static void ShowNearOwner(Window window)
    {
        WindowPlacementService.PlaceNearOwner(window);
        window.Show();
        BringToFrontTemporarily(window);
    }

    /// <summary>Кратко Topmost + Activate, чтобы окно не оставалось «поверх всех» постоянно.</summary>
    public static void BringToFrontTemporarily(Window window)
    {
        try
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
            window.Focus();
            window.Topmost = true;
            window.Topmost = false;

            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                SetForegroundWindow(handle);
            }
        }
        catch
        {
            // ignore focus steal failures
        }
    }

    public static bool TryActivate(Guid entityId)
    {
        if (!OpenWindows.TryGetValue(entityId, out var window)) return false;
        try
        {
            if (!window.IsLoaded) return false;
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }
            BringToFrontTemporarily(window);
            return true;
        }
        catch
        {
            OpenWindows.Remove(entityId);
            return false;
        }
    }

    public static bool TryActivate<T>(Guid entityId) where T : Window
    {
        if (!OpenWindows.TryGetValue(entityId, out var window) || window is not T) return false;
        return TryActivate(entityId);
    }

    public static void Register(Guid entityId, Window window)
    {
        OpenWindows[entityId] = window;
        window.Closed += (_, _) => OpenWindows.Remove(entityId);
    }

    public static void CloseRegistered(Guid entityId)
    {
        if (!OpenWindows.TryGetValue(entityId, out var window)) return;
        try
        {
            window.Close();
        }
        catch
        {
            // ignore
        }
    }

    public static bool ConfirmClose(Window owner, bool isDirty, Func<bool> saveAction)
    {
        if (!isDirty) return true;

        var result = System.Windows.MessageBox.Show(
            owner,
            "Сохранить изменения?",
            "WideS",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        return result switch
        {
            MessageBoxResult.Yes => saveAction(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    public static void HookConfirmClose(Window window, Func<bool> isDirty, Func<bool> saveAction)
    {
        window.Closing += (_, e) =>
        {
            if (!ConfirmClose(window, isDirty(), saveAction))
            {
                e.Cancel = true;
            }
        };
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
