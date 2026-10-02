using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using WideS.BridgeAgent.Core;
using Xunit;
using Xunit.Abstractions;

namespace WideS.BridgeAgent.Tests;

/// <summary>Живой тест выгрузки основной конфигурации (по умолчанию пропускается; переменные — как в ExtensionLiveTests).</summary>
public class ConfigDumpLiveTests(ITestOutputHelper output)
{
    private void Log(string s) => output.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");

    [Fact]
    public async Task ConfigDumpLive_DumpReuseCancel()
    {
        var agentExe = Environment.GetEnvironmentVariable("WIDES_AGENT_EXE");
        var ib = Environment.GetEnvironmentVariable("WIDES_TEST_IB");
        if (string.IsNullOrEmpty(agentExe) || string.IsNullOrEmpty(ib)) { Log("переменные не заданы — пропуск"); return; }

        var root = Path.Combine(Path.GetTempPath(), "wides-cfg-live-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(root);
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var key = SessionKey.Generate();
        var agentLog = Path.Combine(root, "agent.log");
        using var agent = Process.Start(agentExe, $"--headless {port} {key.Value} \"{agentLog}\"");
        try
        {
            for (var i = 0; i < 120 && !(File.Exists(agentLog) && File.ReadAllText(agentLog).Contains("READY")); i++) await Task.Delay(500);
            Assert.Contains("READY", File.ReadAllText(agentLog));
            var api = new AgentApiClient(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, $"http://127.0.0.1:{port}", key.Value);
            var conn = new BaseConnectionRequest { File = ib };
            var cache = Path.Combine(root, "_configs");

            var info = await ConfigDump.GetInfoAsync(api, conn, CancellationToken.None);
            Log("COM: " + info.ToJsonString());

            var last = "";
            var sw = Stopwatch.StartNew();
            var r = await ConfigDump.DumpAsync(api, conn, cache, "Тест", false, CancellationToken.None, p => { if (p != last) { last = p; Log("  " + p); } });
            Log($"DUMP {sw.Elapsed.TotalSeconds:0.0}s: {r.ToJsonString()}");
            Assert.True(r["ok"]!.GetValue<bool>());
            var folder = r["folder"]!.GetValue<string>();
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            Log($"в кэше {files.Length} файлов, {files.Sum(f => new FileInfo(f).Length) / 1048576.0:0.0} МБ; Configuration.xml: {File.Exists(Path.Combine(folder, "Configuration.xml"))}");
            Assert.True(File.Exists(Path.Combine(folder, "Configuration.xml")));

            sw.Restart();
            var again = await ConfigDump.DumpAsync(api, conn, cache, "Тест", false, CancellationToken.None);
            Log($"ПОВТОР {sw.Elapsed.TotalSeconds:0.0}s: reused={again["reused"]}");
            Assert.True(again["reused"]!.GetValue<bool>());

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            sw.Restart();
            try
            {
                var c = await ConfigDump.DumpAsync(api, conn, cache, "Тест", true, cts.Token);
                Log($"ОТМЕНА не успела: {c["ok"]}");
            }
            catch (OperationCanceledException) { Log($"ОТМЕНА через {sw.Elapsed.TotalSeconds:0.0}s — ок"); }
            await Task.Delay(3000);
            var designers = Process.GetProcessesByName("1cv8").Length;
            Log($"после отмены: кэш цел = {ConfigDump.ReadMarker(folder) is not null}; процессов 1cv8 = {designers}; лишних папок: {string.Join(",", Directory.GetDirectories(Path.GetDirectoryName(folder)!).Select(Path.GetFileName).Where(n => n != Path.GetFileName(folder)))}");
            Assert.NotNull(ConfigDump.ReadMarker(folder));
        }
        finally
        {
            try { File.Delete(agentLog + ".run"); } catch { }
            if (!agent!.WaitForExit(15000)) try { agent.Kill(true); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
