using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using WideS.BridgeAgent.Core;

namespace DevCockpit;

/// <summary>
/// Следит за буфером обмена (общий с RDP/AnyDesk) и сообщает о строке <c>wides-bridge://host#key</c>.
/// Отдельное невидимое окно сообщений — главное окно и его WndProc не трогаем.
/// </summary>
public sealed class BridgeClipboardWatcher : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private static readonly IntPtr HwndMessage = new(-3);
    private readonly HwndSource _source;
    private readonly Dispatcher _dispatcher;
    private string? _lastText;

    public event Action<BridgeLink>? LinkDetected;

    public BridgeClipboardWatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _source = new HwndSource(new HwndSourceParameters("WideS.BridgeClipboard") { ParentWindow = HwndMessage, Width = 0, Height = 0 });
        _source.AddHook(WndProc);
        AddClipboardFormatListener(_source.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            // Буфер ещё может быть занят владельцем — читаем чуть позже.
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => CheckClipboard(3)));
        }
        return IntPtr.Zero;
    }

    public void CheckClipboard(int attempts = 1)
    {
        string? text = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText()) text = System.Windows.Clipboard.GetText();
        }
        catch (COMException)
        {
            if (attempts > 1)
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (_, _) => { timer.Stop(); CheckClipboard(attempts - 1); };
                timer.Start();
            }
            return;
        }

        if (text is null || text.Length > 4096 || text == _lastText) return;
        _lastText = text;
        if (BridgeLink.TryParse(text, out var link)) LinkDetected?.Invoke(link!);
    }

    /// <summary>Разрешить повторно принять ту же строку (например, после ручного отключения).</summary>
    public void ResetLast() => _lastText = null;

    public void Dispose()
    {
        try { RemoveClipboardFormatListener(_source.Handle); } catch { }
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
