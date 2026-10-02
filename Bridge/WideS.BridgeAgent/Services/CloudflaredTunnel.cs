using System.Diagnostics;
using System.IO;
using System.Net.Http;
using WideS.BridgeAgent.Core;

namespace WideS.BridgeAgent.Services;

/// <summary>Портативный cloudflared: поиск/скачивание рядом с агентом и запуск quick tunnel (без аккаунта).</summary>
public sealed class CloudflaredTunnel : IDisposable
{
    private Process? _process;
    private int _registered;
    public event Action<string>? Log;

    /// <summary>Сколько соединений cloudflared зарегистрировал на краю Cloudflare (&gt;0 — туннель точно поднят).</summary>
    public int RegisteredConnections => Volatile.Read(ref _registered);

    public static string AssetName => Environment.Is64BitOperatingSystem ? "cloudflared-windows-amd64.exe" : "cloudflared-windows-386.exe";

    public static async Task<string> EnsureExecutableAsync(string fallbackDir, Action<string> log, CancellationToken ct)
    {
        var exeDir = AppContext.BaseDirectory;
        foreach (var dir in new[] { exeDir, fallbackDir })
        foreach (var name in new[] { "cloudflared.exe", AssetName })
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) { log($"cloudflared найден: {candidate}"); return candidate; }
        }

        var url = "https://github.com/cloudflare/cloudflared/releases/latest/download/" + AssetName;
        log($"cloudflared не найден, скачиваю с GitHub (официальный релиз): {AssetName}…");
        var target = Path.Combine(exeDir, "cloudflared.exe");
        if (!CanWrite(exeDir))
        {
            Directory.CreateDirectory(fallbackDir);
            target = Path.Combine(fallbackDir, "cloudflared.exe");
        }

        var part = target + ".part";
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WideS-BridgeAgent");
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using (var dst = File.Create(part))
                await src.CopyToAsync(dst, ct);
        }
        File.Move(part, target, true);
        log($"cloudflared скачан: {target} ({new FileInfo(target).Length / 1024 / 1024} МБ)");
        return target;
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".wides-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Запускает туннель и ждёт адрес https://*.trycloudflare.com.</summary>
    public async Task<string> StartAsync(string exe, int localPort, TimeSpan timeout, CancellationToken ct)
    {
        var hostTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var psi = new ProcessStartInfo(exe, $"tunnel --no-autoupdate --url http://127.0.0.1:{localPort}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        };
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        DataReceivedEventHandler onLine = (_, e) =>
        {
            if (e.Data is null) return;
            if (CloudflaredOutput.TryGetTunnelHost(e.Data, out var host)) hostTcs.TrySetResult(host);
            else if (CloudflaredOutput.IsRegisteredConnection(e.Data))
            {
                var n = Interlocked.Increment(ref _registered);
                Log?.Invoke($"cloudflared: соединение с Cloudflare зарегистрировано ({n})");
            }
            else if (e.Data.Contains(" ERR ", StringComparison.Ordinal) || e.Data.Contains("error", StringComparison.OrdinalIgnoreCase))
                Log?.Invoke("cloudflared: " + Shorten(e.Data));
        };
        p.OutputDataReceived += onLine;
        p.ErrorDataReceived += onLine;
        p.Exited += (_, _) => hostTcs.TrySetException(new InvalidOperationException($"cloudflared завершился (код {SafeExitCode(p)})."));
        p.Start();
        _process = p;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        await using var reg = cts.Token.Register(() => hostTcs.TrySetException(new TimeoutException($"cloudflared не выдал адрес туннеля за {timeout.TotalSeconds:0} с.")));
        return await hostTcs.Task;
    }

    /// <summary>Сквозная проверка: GET /status через публичный адрес с ключом, повторы с нарастающей паузой.</summary>
    public static async Task<string?> VerifyAsync(BridgeLink link, TimeSpan timeout, CancellationToken ct, Action<string>? progress = null)
    {
        using var http = TunnelHttp.Create(TimeSpan.FromSeconds(15));
        await Task.Delay(2000, ct); // даём Cloudflare опубликовать DNS-запись
        var error = await TunnelHttp.WaitForOkAsync(http, link.BaseUrl + "/status", link.Key, timeout, ct, progress);
        return error is null ? null : $"{error}; DNS: {TunnelHttp.LastDiagnostics}";
    }

    private static int SafeExitCode(Process p) { try { return p.ExitCode; } catch { return -1; } }
    private static string Shorten(string s) => s.Length > 220 ? s[..220] + "…" : s;

    public void Dispose()
    {
        var p = _process;
        _process = null;
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
        p.Dispose();
    }
}
