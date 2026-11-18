using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;

namespace DevCockpit;

/// <summary>
/// 2.3.1: вызов Dock одной кнопкой — боковой кнопкой мыши (по умолчанию «Назад», XButton1) или одиночной
/// клавишей (F13–F24, Pause, ScrollLock, Insert, CapsLock, правый Ctrl/Alt…). Низкоуровневые хуки
/// WH_MOUSE_LL / WH_KEYBOARD_LL живут в отдельном потоке со своим циклом сообщений, чтобы занятый
/// интерфейс WideS никогда не тормозил мышь и клавиатуру в системе. Назначенная кнопка поглощается
/// (её обычное действие, например «Назад» в браузере, не срабатывает), автоповтор клавиши игнорируется.
/// Пока меню открыто, хук мыши ещё и сообщает о щелчке мимо меню (сам щелчок не трогает).
/// </summary>
public sealed class DockTrigger : IDisposable
{
    public const string DefaultTrigger = "XButton1";

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const int WmLButtonDown = 0x0201, WmRButtonDown = 0x0204, WmMButtonDown = 0x0207;
    private const int WmXButtonDown = 0x020B, WmXButtonUp = 0x020C;
    private const int WmQuit = 0x0012;
    private const uint LlkhfInjected = 0x10;
    private const int VkShift = 0x10, VkCapital = 0x14, VkEscape = 0x1B;

    private readonly Dispatcher _ui;
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;

    // Читаются из потока хука: простые поля, запись — атомарная.
    private volatile int _xButton;      // 1 или 2, 0 — не мышь
    private volatile int _vk;           // виртуальная клавиша, 0 — не клавиша
    private volatile bool _down;
    private volatile bool _capturing;
    private volatile bool _watchOutside;
    private Action<string?>? _captureDone;

    public DockTrigger(Dispatcher ui)
    {
        _ui = ui;
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
    }

    /// <summary>Нажата назначенная кнопка (не автоповтор).</summary>
    public event Action? Pressed;

    /// <summary>Отпущена назначенная кнопка.</summary>
    public event Action? Released;

    /// <summary>Щелчок мышью где-то на экране, пока включено <see cref="WatchOutsideClicks"/> (экранные пиксели).</summary>
    public event Action<int, int>? MouseDownAnywhere;

    public string Trigger { get; private set; } = "";

    public bool WatchOutsideClicks
    {
        get => _watchOutside;
        set => _watchOutside = value;
    }

    /// <summary>Назначить кнопку: «XButton1», «XButton2», «VK:0x7C» (F13) или пусто — выключено.</summary>
    public void SetTrigger(string? trigger)
    {
        Trigger = trigger?.Trim() ?? "";
        _down = false;
        _xButton = 0;
        _vk = 0;
        if (Trigger.Equals("XButton1", StringComparison.OrdinalIgnoreCase)) _xButton = 1;
        else if (Trigger.Equals("XButton2", StringComparison.OrdinalIgnoreCase)) _xButton = 2;
        else if (TryParseVk(Trigger, out var vk)) _vk = vk;
        EnsureThread();
    }

    /// <summary>Записать новую кнопку: следующее нажатие клавиши или боковой кнопки мыши. Esc — отмена (null).</summary>
    public void BeginCapture(Action<string?> done)
    {
        _captureDone = done;
        _capturing = true;
        EnsureThread();
    }

    public void CancelCapture()
    {
        _capturing = false;
        _captureDone = null;
    }

    public static string Pretty(string? trigger)
    {
        if (string.IsNullOrWhiteSpace(trigger)) return "не назначена";
        if (trigger.Equals("XButton1", StringComparison.OrdinalIgnoreCase)) return "Мышь: боковая «Назад»";
        if (trigger.Equals("XButton2", StringComparison.OrdinalIgnoreCase)) return "Мышь: боковая «Вперёд»";
        if (!TryParseVk(trigger, out var vk)) return trigger;
        return vk switch
        {
            0xA2 => "Левый Ctrl",
            0xA3 => "Правый Ctrl",
            0xA4 => "Левый Alt",
            0xA5 => "Правый Alt",
            0xA0 => "Левый Shift",
            0xA1 => "Правый Shift",
            0x5B => "Левый Win",
            0x5C => "Правый Win",
            0x5D => "Меню (Apps)",
            VkCapital => "CapsLock",
            0x13 => "Pause",
            0x91 => "ScrollLock",
            0x90 => "NumLock",
            0x2D => "Insert",
            0x2C => "PrintScreen",
            0xC0 => "Ё (`)",
            _ => KeyInterop.KeyFromVirtualKey(vk) switch
            {
                Key.None => $"Клавиша {vk:X2}",
                var k => k.ToString()
            }
        };
    }

    /// <summary>Клавиши, которые можно отдать под Dock: F1–F24, Pause, ScrollLock, Insert, CapsLock, PrintScreen, NumLock, Apps, правые Ctrl/Alt/Win.</summary>
    public static bool IsAssignableKey(int vk) =>
        vk is >= 0x70 and <= 0x87 or 0x13 or 0x91 or 0x2D or VkCapital or 0x2C or 0x90 or 0x5D or 0xA3 or 0xA5 or 0x5C;

    public static string FromVk(int vk) => $"VK:0x{vk:X2}";

    private static bool TryParseVk(string text, out int vk)
    {
        vk = 0;
        if (!text.StartsWith("VK:0x", StringComparison.OrdinalIgnoreCase)) return false;
        return int.TryParse(text[5..], System.Globalization.NumberStyles.HexNumber, null, out vk) && vk is > 0 and < 0xFF;
    }

    // ---------- Поток хуков ----------

    private void EnsureThread()
    {
        if (_thread is not null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            var module = GetModuleHandle(null);
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, module, 0);
            _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, module, 0);
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
            _mouseHook = _keyboardHook = IntPtr.Zero;
        })
        {
            IsBackground = true,
            Name = "WideS Dock trigger",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(2000);
    }

    private void Post(Action action) => _ui.BeginInvoke(action, DispatcherPriority.Input);

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var msg = wParam.ToInt32();
            var data = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            if (msg is WmXButtonDown or WmXButtonUp)
            {
                var button = (int)((data.MouseData >> 16) & 0xFFFF);
                if (_capturing && msg == WmXButtonDown && button is 1 or 2)
                {
                    FinishCapture(button == 1 ? "XButton1" : "XButton2");
                    return 1;
                }

                if (_capturing && msg == WmXButtonUp) return 1;

                if (button == _xButton)
                {
                    if (msg == WmXButtonDown)
                    {
                        if (!_down)
                        {
                            _down = true;
                            Post(() => Pressed?.Invoke());
                        }
                    }
                    else if (_down)
                    {
                        _down = false;
                        Post(() => Released?.Invoke());
                    }

                    return 1;
                }
            }
            else if (_watchOutside && msg is WmLButtonDown or WmRButtonDown or WmMButtonDown)
            {
                var x = data.X;
                var y = data.Y;
                Post(() => MouseDownAnywhere?.Invoke(x, y));
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var msg = wParam.ToInt32();
            var isDown = msg is WmKeyDown or WmSysKeyDown;
            var isUp = msg is WmKeyUp or WmSysKeyUp;
            var injected = (data.Flags & LlkhfInjected) != 0;
            var vk = (int)data.VkCode;

            if (_capturing && !injected)
            {
                if (vk == VkEscape)
                {
                    if (isDown) FinishCapture(null);
                    return 1;
                }

                // Только «свободные» клавиши: обычные буквы, Enter, пробел и т.п. назначить нельзя —
                // иначе они перестали бы печататься. Остальное проходит как обычно.
                if (!IsAssignableKey(vk)) return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                if (isDown) FinishCapture(FromVk(vk));
                return 1;
            }

            if (_vk != 0 && vk == _vk && !injected)
            {
                // Shift+CapsLock — обычный CapsLock (если назначен CapsLock).
                if (vk == VkCapital && (GetAsyncKeyState(VkShift) & 0x8000) != 0 && !_down)
                {
                    return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                }

                if (isDown)
                {
                    if (!_down)
                    {
                        _down = true;
                        Post(() => Pressed?.Invoke());
                    }

                    return 1; // автоповтор тоже поглощаем
                }

                if (isUp && _down)
                {
                    _down = false;
                    Post(() => Released?.Invoke());
                    return 1;
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void FinishCapture(string? value)
    {
        _capturing = false;
        var done = _captureDone;
        _captureDone = null;
        if (done is not null) Post(() => done(value));
    }

    public void Dispose()
    {
        if (_thread is null) return;
        PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(500);
        _thread = null;
    }

    // ---------- Win32 ----------

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct { public int X; public int Y; public uint MouseData; public uint Flags; public uint Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct { public uint VkCode; public uint ScanCode; public uint Flags; public uint Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg { public IntPtr Hwnd; public uint Message; public IntPtr WParam; public IntPtr LParam; public uint Time; public int X; public int Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out NativeMsg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref NativeMsg msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref NativeMsg msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
