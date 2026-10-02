using System.Diagnostics;
using WideS.BridgeAgent.Core;
using Xunit;
using Xunit.Abstractions;

namespace WideS.BridgeAgent.Tests;

/// <summary>
/// Живая проверка туннеля (по умолчанию пропускается). Запуск:
///   set WIDES_CLOUDFLARED=путь\к\cloudflared.exe
///   dotnet test Bridge\WideS.BridgeAgent.Tests --filter TunnelLive --logger "console;verbosity=detailed"
/// </summary>
public class TunnelLiveTests(ITestOutputHelper output)
{
    [Fact]
    public async Task TunnelLive_EndToEnd()
    {
        var exe = Environment.GetEnvironmentVariable("WIDES_CLOUDFLARED");
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) { output.WriteLine("WIDES_CLOUDFLARED не задан — пропуск"); return; }

        var key = SessionKey.Generate();
        await using var srv = new MiniHttpServer(key, (r, _) => Task.FromResult(BridgeResponse.Json(200, "{\"ok\":true}")));
        srv.Start();
        var hostTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = 0;
        using var p = new Process { StartInfo = new ProcessStartInfo(exe, $"tunnel --no-autoupdate --url http://127.0.0.1:{srv.Port}") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true } };
        DataReceivedEventHandler h = (_, e) =>
        {
            if (e.Data is null) return;
            if (CloudflaredOutput.TryGetTunnelHost(e.Data, out var host)) hostTcs.TrySetResult(host);
            if (CloudflaredOutput.IsRegisteredConnection(e.Data)) Interlocked.Increment(ref registered);
        };
        p.ErrorDataReceived += h; p.OutputDataReceived += h;
        p.Start(); p.BeginErrorReadLine(); p.BeginOutputReadLine();
        try
        {
            var host = await hostTcs.Task.WaitAsync(TimeSpan.FromSeconds(60));
            var sw = Stopwatch.StartNew();
            output.WriteLine($"host={host}");
            using var http = TunnelHttp.Create(TimeSpan.FromSeconds(15));
            var err = await TunnelHttp.WaitForOkAsync(http, $"https://{host}/status", key.Value, TimeSpan.FromSeconds(90), CancellationToken.None, output.WriteLine);
            output.WriteLine($"result={(err ?? "OK")} after {sw.Elapsed.TotalSeconds:0}s registered={registered}");
            output.WriteLine($"resolve: {TunnelHttp.LastDiagnostics}");
            Assert.Null(err);
        }
        finally { try { p.Kill(true); } catch { } }
    }
}
