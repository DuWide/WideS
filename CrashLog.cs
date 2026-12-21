using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace DevCockpit;

/// <summary>
/// 3.0.3: журнал падений и завершений %APPDATA%\WideS\crash.log.
/// Пишет необработанные исключения UI, фоновых потоков и задач, а также выход из приложения.
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "crash.log");

    public static void Install(System.Windows.Application app)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("AppDomain.UnhandledException" + (e.IsTerminating ? " (процесс завершается)" : ""), e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
        app.Exit += (_, e) => Write($"Exit (код {e.ApplicationExitCode})", null, includeStack: true);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Write("ProcessExit", null);
        Write("Start", null);
    }

    public static void Write(string kind, Exception? ex, bool includeStack = false)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" [").Append(kind).Append("] pid=")
              .Append(Environment.ProcessId).AppendLine();
            if (ex is not null) sb.AppendLine(ex.ToString());
            else if (includeStack) sb.AppendLine(new StackTrace(2, true).ToString());
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > 512 * 1024) file.Delete();
                File.AppendAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Журнал не должен мешать работе.
        }
    }
}
