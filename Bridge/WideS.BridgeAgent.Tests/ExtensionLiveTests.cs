using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using WideS.BridgeAgent.Core;
using Xunit;
using Xunit.Abstractions;

namespace WideS.BridgeAgent.Tests;

/// <summary>
/// Живой сквозной тест pull → правка → push → проверка → откат (по умолчанию пропускается). Нужны:
///   WIDES_AGENT_EXE — путь к WideS.BridgeAgent.exe; WIDES_TEST_IB — файловая база; WIDES_TEST_EXT — расширение;
///   WIDES_CLOUDFLARED (необязательно) — гнать всё через настоящий туннель; WIDES_1CV8 (необязательно) — проверить занятость базы.
/// </summary>
public class ExtensionLiveTests(ITestOutputHelper output)
{
    private void Log(string s) => output.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");

    [Fact]
    public async Task ExtensionLive_PullPushRollback()
    {
        var agentExe = Environment.GetEnvironmentVariable("WIDES_AGENT_EXE");
        var ib = Environment.GetEnvironmentVariable("WIDES_TEST_IB");
        var ext = Environment.GetEnvironmentVariable("WIDES_TEST_EXT");
        if (string.IsNullOrEmpty(agentExe) || string.IsNullOrEmpty(ib) || string.IsNullOrEmpty(ext)) { Log("переменные не заданы — пропуск"); return; }

        var root = Path.Combine(Path.GetTempPath(), "wides-ext-live-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(root);
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var key = SessionKey.Generate();
        var agentLog = Path.Combine(root, "agent.log");
        using var agent = Process.Start(agentExe, $"--headless {port} {key.Value} \"{agentLog}\"");
        Process? cf = null;
        try
        {
            for (var i = 0; i < 120 && !(File.Exists(agentLog) && File.ReadAllText(agentLog).Contains("READY")); i++) await Task.Delay(500);
            Log("agent: " + (File.Exists(agentLog) ? File.ReadAllText(agentLog).Trim() : "нет лога"));
            Assert.Contains("READY", File.ReadAllText(agentLog));

            var baseUrl = $"http://127.0.0.1:{port}";
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var cfExe = Environment.GetEnvironmentVariable("WIDES_CLOUDFLARED");
            if (!string.IsNullOrEmpty(cfExe))
            {
                var hostTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                cf = new Process { StartInfo = new ProcessStartInfo(cfExe, $"tunnel --no-autoupdate --url http://127.0.0.1:{port}") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true } };
                DataReceivedEventHandler h = (_, e) => { if (CloudflaredOutput.TryGetTunnelHost(e.Data, out var host)) hostTcs.TrySetResult(host); };
                cf.ErrorDataReceived += h; cf.OutputDataReceived += h;
                cf.Start(); cf.BeginErrorReadLine(); cf.BeginOutputReadLine();
                var tunnelHost = await hostTcs.Task.WaitAsync(TimeSpan.FromSeconds(60));
                http = TunnelHttp.Create(TimeSpan.FromMinutes(5));
                var err = await TunnelHttp.WaitForOkAsync(http, $"https://{tunnelHost}/status", key.Value, TimeSpan.FromSeconds(120), CancellationToken.None);
                Assert.Null(err);
                baseUrl = $"https://{tunnelHost}";
                Log("через туннель: " + baseUrl);
            }

            var api = new AgentApiClient(http, baseUrl, key.Value);
            var conn = new BaseConnectionRequest { File = ib };
            ExtensionOps Ops(string name) => new(api, conn, ext, Path.Combine(root, name), Path.Combine(root, name + "-state"));
            var ops = Ops("work");

            var sw = Stopwatch.StartNew();
            var pull = await ops.PullAsync(false, CancellationToken.None, Log);
            Log($"PULL {sw.Elapsed.TotalSeconds:0.0}s: {pull.ToJsonString()}");
            Assert.True(pull["ok"]!.GetValue<bool>());

            var folder = Path.Combine(root, "work");
            var module = Directory.GetFiles(folder, "Module.bsl", SearchOption.AllDirectories).FirstOrDefault()
                         ?? Directory.GetFiles(folder, "*.bsl", SearchOption.AllDirectories).First();
            var rel = Path.GetRelativePath(folder, module).Replace('\\', '/');
            var original = File.ReadAllBytes(module);
            var initialTree = ExtensionOps.HashTree(folder);
            var marker = "// WideS bridge test " + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.AppendAllText(module, Environment.NewLine + marker + Environment.NewLine);
            Log("изменён " + rel);

            sw.Restart();
            var push = await ops.PushAsync(CancellationToken.None, Log);
            Log($"PUSH {sw.Elapsed.TotalSeconds:0.0}s: {Trim(push.ToJsonString())}");
            Assert.Equal("applied", push["status"]!.GetValue<string>());

            sw.Restart();
            var check = Ops("check1");
            Assert.True((await check.PullAsync(false, CancellationToken.None))["ok"]!.GetValue<bool>());
            var inBase = File.ReadAllText(Path.Combine(root, "check1", rel));
            Log($"проверка pull {sw.Elapsed.TotalSeconds:0.0}s: маркер в базе = {inBase.Contains(marker)}");
            Assert.Contains(marker, inBase);

            var lockExe = Environment.GetEnvironmentVariable("WIDES_1CV8");
            if (!string.IsNullOrEmpty(lockExe))
            {
                // Держим базу другим конфигуратором (режим агента, без окна) и пробуем применить.
                var lp = new TcpListener(IPAddress.Loopback, 0); lp.Start(); var lport = ((IPEndPoint)lp.LocalEndpoint).Port; lp.Stop();
                using var holder = Process.Start(new ProcessStartInfo(lockExe, $"DESIGNER /F \"{ib}\" /DisableStartupDialogs /AgentMode /AgentPort {lport} /AgentSSHHostKeyAuto /AgentBaseDir \"{root}\"") { UseShellExecute = false });
                await Task.Delay(8000);
                sw.Restart();
                var apply = await ops.ApplyAsync(CancellationToken.None);
                Log($"APPLY при занятой базе {sw.Elapsed.TotalSeconds:0.0}s: status={apply["status"]} error={apply["error"]}");
                try { holder!.Kill(true); holder.WaitForExit(10000); } catch { }
                await Task.Delay(2000);
            }

            Log("бэкапы: " + string.Join(", ", ops.ListBackups().Select(b => $"{b.Name} {b.Size}")));
            sw.Restart();
            var rb = await ops.RollbackAsync(null, CancellationToken.None, Log);
            Log($"ROLLBACK {sw.Elapsed.TotalSeconds:0.0}s: {Trim(rb.ToJsonString())}");
            Assert.Equal("applied", rb["status"]!.GetValue<string>());

            var check2 = Ops("check2");
            Assert.True((await check2.PullAsync(false, CancellationToken.None))["ok"]!.GetValue<bool>());
            var restored = File.ReadAllBytes(Path.Combine(root, "check2", rel));
            var same = restored.AsSpan().SequenceEqual(original);
            Log($"после отката модуль совпадает с исходным: {same}; маркер есть: {System.Text.Encoding.UTF8.GetString(restored).Contains(marker)}");
            Assert.DoesNotContain(marker, System.Text.Encoding.UTF8.GetString(restored));
            var diff = ExtensionOps.Diff(initialTree, ExtensionOps.HashTree(Path.Combine(root, "check2")));
            Log($"полное сравнение выгрузки с исходной: отличий {diff.Count} ({string.Join(", ", diff.Changed.Concat(diff.Added).Concat(diff.Deleted).Take(10))})");
            Assert.False(diff.Any);
        }
        finally
        {
            try { File.Delete(agentLog + ".run"); } catch { }
            try { cf?.Kill(true); } catch { }
            if (!agent!.WaitForExit(10000)) try { agent.Kill(true); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static string Trim(string s) => s.Length > 1500 ? s[..1500] + "…" : s;
}
