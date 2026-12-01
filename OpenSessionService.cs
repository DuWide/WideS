using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DevCockpit;

/// <summary>
/// 2.3.3: подключение уже открыто — не запускаем второе, а переключаемся на его окно.
/// RDP: окно mstsc, запущенное с файлом этого подключения (rdp\&lt;id&gt;-…\имя.rdp) или с /v:адрес;
/// если командную строку прочитать нельзя — по заголовку «имя - …». AnyDesk: окно сеанса, в заголовке
/// которого есть ID. Другие окна и сеансы не трогаются: только показать и вывести вперёд нужное.
/// </summary>
internal static class OpenSessionService
{
    public static bool TryActivate(ConnectionItem connection)
    {
        try
        {
            var hwnd = connection.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? FindRdpWindow(connection)
                : connection.Type.Equals("AnyDesk", StringComparison.OrdinalIgnoreCase) ? FindAnyDeskWindow(connection)
                : IntPtr.Zero;
            if (hwnd == IntPtr.Zero) return false;
            BringToFront(hwnd);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- RDP ----------

    private static IntPtr FindRdpWindow(ConnectionItem connection)
    {
        var (host, port) = RdpHelper.ParseAddress(connection.Address);
        var target = port == 3389 ? host : $"{host}:{port}";
        var idMarker = $"\\rdp\\{connection.Id:N}-";
        var titlePrefix = RdpHelper.SafeFileName(connection.Name) + " - ";
        // 2.3.8: окно ищется по файлу запуска этой карточки (в пути — её Id), поэтому две карточки на один
        // адрес с разными логинами переключаются каждая на своё окно. «/v:адрес» — только у карточек без логина.
        var matchByAddress = string.IsNullOrWhiteSpace(connection.Login) && target.Length > 0;

        foreach (var process in Process.GetProcessesByName("mstsc"))
        {
            using (process)
            {
                var pid = (uint)process.Id;
                var commandLine = CommandLine(pid);
                bool match;
                if (commandLine is not null)
                {
                    match = commandLine.Contains(idMarker, StringComparison.OrdinalIgnoreCase) ||
                            (matchByAddress && HasArgument(commandLine, "/v:" + target));
                }
                else
                {
                    // Командная строка недоступна — по заголовку окна (mstsc берёт его из имени файла).
                    match = TopWindows(pid).Any(w => w.Title.StartsWith(titlePrefix, StringComparison.OrdinalIgnoreCase));
                }

                if (!match) continue;
                var windows = TopWindows(pid);
                var main = windows.FirstOrDefault(w => w.Class == "TscShellContainerClass");
                if (main.Handle == IntPtr.Zero) main = windows.FirstOrDefault();
                if (main.Handle != IntPtr.Zero) return main.Handle;
            }
        }

        return IntPtr.Zero;
    }

    private static bool HasArgument(string commandLine, string argument)
    {
        var index = commandLine.IndexOf(argument, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var end = index + argument.Length;
            if (end >= commandLine.Length || char.IsWhiteSpace(commandLine[end]) || commandLine[end] == '"') return true;
            index = commandLine.IndexOf(argument, end, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    // ---------- AnyDesk ----------

    private static IntPtr FindAnyDeskWindow(ConnectionItem connection)
    {
        var address = Normalize(connection.Address);
        if (address.Length < 6) return IntPtr.Zero;
        foreach (var process in Process.GetProcessesByName("AnyDesk"))
        {
            using (process)
            {
                foreach (var w in TopWindows((uint)process.Id))
                {
                    if (Normalize(w.Title).Contains(address, StringComparison.OrdinalIgnoreCase)) return w.Handle;
                }
            }
        }

        return IntPtr.Zero;
    }

    private static string Normalize(string text) =>
        new((text ?? "").Where(ch => !char.IsWhiteSpace(ch) && ch != '\u00A0').ToArray());

    // ---------- Окна ----------

    private readonly record struct TopWindow(IntPtr Handle, string Title, string Class);

    private static List<TopWindow> TopWindows(uint pid)
    {
        var result = new List<TopWindow>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
            var title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.Length == 0) return true;
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            result.Add(new TopWindow(hwnd, title.ToString(), cls.ToString()));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Развернуть из свёрнутого и вывести вперёд. Никаких нажатий клавиш — только оконные вызовы.</summary>
    private static void BringToFront(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        var foreground = GetForegroundWindow();
        var foreignThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var ownThread = GetCurrentThreadId();
        GetWindowThreadProcessId(hwnd, out var targetPid);
        AllowSetForegroundWindow(targetPid);
        var attached = foreignThread != 0 && foreignThread != ownThread && AttachThreadInput(ownThread, foreignThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(ownThread, foreignThread, false);
        }
    }

    // ---------- Командная строка процесса ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    private static string? CommandLine(uint pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var length);
            if (length <= 0 || length > 1 << 20) return null;
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, out _) != 0) return null;
                var text = Marshal.PtrToStructure<UnicodeString>(buffer);
                return text.Buffer == IntPtr.Zero ? null : Marshal.PtrToStringUni(text.Buffer, text.Length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const int SwRestore = 9;
    private const uint GwOwner = 4;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returnLength);
}
