using System.IO;
using System.Windows;
using WideS.BridgeAgent.Core;
using WideS.BridgeAgent.Services;

namespace WideS.BridgeAgent;

public partial class App : System.Windows.Application
{
    /// <summary>
    /// Без окна, для проверок: WideS.BridgeAgent.exe --headless &lt;порт&gt; &lt;ключ&gt; [&lt;лог&gt;]
    /// Поднимает только локальный API (без туннеля, без регистрации COM). Завершается, когда удалён файл-маркер &lt;лог&gt;.run.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 3 && e.Args[0] == "--headless")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var log = e.Args.Length >= 4 ? e.Args[3] : Path.Combine(Path.GetTempPath(), "WideS.BridgeAgent.headless.log");
            void Log(string s) { try { File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {s}{Environment.NewLine}"); } catch { } }
            var helpers = new ComHelperHost();
            try
            {
                var api = new BridgeApi(helpers);
                var platforms = OneCPlatforms.Detect();
                api.Platforms = platforms;
                if (platforms.Count > 0)
                {
                    api.Platform = ComConnectorRegistry.Choose(platforms);
                    api.Com = ComConnectorRegistry.Check(api.Platform);
                    if (api.Com.State == ComState.Registered)
                    {
                        var probe = await helpers.RunAsync(api.Platform.Bitness, "probe", null, TimeSpan.FromSeconds(60));
                        api.ComProbeOk = probe.TryGetProperty("ok", out var ok) && ok.GetBoolean();
                    }
                }
                await using var server = new MiniHttpServer(new SessionKey(e.Args[2]), api.HandleAsync, int.Parse(e.Args[1]));
                server.Start();
                var marker = log + ".run";
                File.WriteAllText(marker, "");
                Log($"READY port={server.Port} platform={api.Platform} com={api.Com?.StateCode} probe={api.ComProbeOk}");
                while (File.Exists(marker)) await Task.Delay(500);
                Log("STOP");
            }
            catch (Exception ex) { Log("FAIL " + ex); }
            finally { helpers.Dispose(); Shutdown(); }
            return;
        }

        base.OnStartup(e);
        new MainWindow().Show();
    }
}
