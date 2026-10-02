using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace WideS.BridgeAgent.Services;

/// <summary>
/// Запускает встроенный помощник (net48, x64 или x86 — под разрядность comcntr.dll).
/// Exe распаковываются во временную папку сессии и удаляются при закрытии агента.
/// </summary>
public sealed class ComHelperHost : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WideS.BridgeAgent." + Environment.ProcessId);
    private readonly List<Process> _running = [];

    public string GetHelperPath(string bitness)
    {
        var path = Path.Combine(_dir, $"WideS.ComHelper.{bitness}.exe");
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(_dir);
        using var res = typeof(ComHelperHost).Assembly.GetManifestResourceStream($"ComHelper.{bitness}.exe")
            ?? throw new InvalidOperationException($"В агенте нет встроенного помощника {bitness}.");
        using var file = File.Create(path);
        res.CopyTo(file);
        return path;
    }

    /// <summary>Запуск помощника; возвращает разобранный JSON-ответ.</summary>
    public async Task<JsonElement> RunAsync(string bitness, string command, string? stdin, TimeSpan timeout, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(GetHelperPath(bitness), command)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = _dir
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить помощник COM.");
        lock (_running) _running.Add(p);
        try
        {
            await p.StandardInput.WriteAsync(stdin ?? "");
            p.StandardInput.Close();
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                throw new TimeoutException($"Помощник COM не ответил за {timeout.TotalSeconds:0} с.");
            }
            var stdout = (await stdoutTask).Trim();
            if (stdout.Length == 0)
                throw new InvalidOperationException($"Помощник COM завершился без ответа (код {p.ExitCode}). {(await stderrTask).Trim()}");
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.Clone();
        }
        finally
        {
            lock (_running) _running.Remove(p);
        }
    }

    public void Dispose()
    {
        lock (_running)
            foreach (var p in _running) { try { if (!p.HasExited) p.Kill(true); } catch { } }
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        try { if (Directory.Exists(BridgeApi.FilesDir)) Directory.Delete(BridgeApi.FilesDir, true); } catch { }
    }
}
