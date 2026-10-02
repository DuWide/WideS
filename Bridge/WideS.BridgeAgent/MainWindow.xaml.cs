using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using WideS.BridgeAgent.Core;
using WideS.BridgeAgent.Services;

namespace WideS.BridgeAgent;

public sealed record LogEntry(string Text, Brush Brush);

public partial class MainWindow : Window
{
    private readonly ObservableCollection<LogEntry> _log = [];
    private readonly ComHelperHost _helpers = new();
    private readonly string _sessionDir = Path.Combine(Path.GetTempPath(), "WideS.BridgeAgent.cf");
    private CancellationTokenSource? _cts;
    private MiniHttpServer? _server;
    private CloudflaredTunnel? _tunnel;
    private bool _connected;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = _log;
        VersionText.Text = "v" + BridgeApi.AgentVersion;
        Closing += (_, _) => Shutdown();
    }

    private Brush B(string key) => (Brush)FindResource(key);
    private void Info(string text) => Add(text, "MutedBrush");
    private void Ok(string text) => Add(text, "SuccessBrush");
    private void Warn(string text) => Add(text, "WarningBrush");
    private void Fail(string text) => Add(text, "DangerBrush");

    private void Add(string text, string brushKey)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Add(text, brushKey)); return; }
        _log.Add(new LogEntry($"{DateTime.Now:HH:mm:ss}  {text}", B(brushKey)));
        LogList.ScrollIntoView(_log[^1]);
    }

    private void SetStatus(string title, string detail, string brushKey = "TextBrush")
    {
        StatusTitle.Text = title;
        StatusTitle.Foreground = B(brushKey);
        StatusDetail.Text = detail;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_connected) { await StopSessionAsync(); Info("Отключено."); SetStatus("Не подключено", "Туннель остановлен."); return; }

        _busy = true;
        ConnectButton.IsEnabled = false;
        ConnectButton.Content = "Подключаюсь…";
        LinkPanel.Visibility = Visibility.Collapsed;
        _cts = new CancellationTokenSource();
        try
        {
            var error = await ConnectAsync(_cts.Token);
            if (error is null)
            {
                _connected = true;
                ConnectButton.Content = "Отключиться";
            }
            else
            {
                Fail(error);
                SetStatus("Ошибка", error, "DangerBrush");
                await StopSessionAsync();
                ConnectButton.Content = "Повторить";
            }
        }
        catch (Exception ex)
        {
            Fail("Непредвиденная ошибка: " + ex.Message);
            SetStatus("Ошибка", ex.Message, "DangerBrush");
            await StopSessionAsync();
            ConnectButton.Content = "Повторить";
        }
        finally
        {
            _busy = false;
            ConnectButton.IsEnabled = true;
        }
    }

    /// <summary>Возвращает null при успехе или понятный текст ошибки.</summary>
    private async Task<string?> ConnectAsync(CancellationToken ct)
    {
        var api = new BridgeApi(_helpers);

        // 1. Платформы 1С
        SetStatus("Поиск платформы 1С…", "Program Files\\1cv8 и Program Files (x86)\\1cv8");
        var platforms = await Task.Run(OneCPlatforms.Detect, ct);
        if (platforms.Count == 0) return "Платформа 1С:Предприятие 8.3 не найдена (Program Files\\1cv8, Program Files (x86)\\1cv8).";
        foreach (var p in platforms) Info($"Платформа {p}{(p.HasComConnector ? "" : " (нет comcntr.dll)")}");
        var platform = ComConnectorRegistry.Choose(platforms);
        if (!platform.HasComConnector) return $"В платформе {platform} нет comcntr.dll — установите компонент «Сервер 1С:Предприятия» / COM-соединение.";
        api.Platforms = platforms;
        api.Platform = platform;
        Info($"Выбрана платформа {platform}");

        // 2. COM-коннектор (обязательно)
        SetStatus("Проверка COM-коннектора…", $"V83.COMConnector {platform.Bitness}");
        var com = ComConnectorRegistry.Check(platform);
        if (com.State != ComState.Registered)
        {
            Warn(com.State == ComState.OtherVersion
                ? $"V83.COMConnector ({platform.Bitness}) зарегистрирован на другую версию: {com.RegisteredPath}"
                : $"V83.COMConnector ({platform.Bitness}) не зарегистрирован.");
            Info("Регистрирую comcntr.dll — подтвердите запрос прав администратора (UAC)…");
            var regError = await ComConnectorRegistry.RegisterElevatedAsync(platform);
            com = ComConnectorRegistry.Check(platform);
            if (regError is not null || com.State != ComState.Registered)
                return $"Не удалось зарегистрировать COM-коннектор {platform}: {regError ?? "после regsvr32 регистрация не видна"}. " +
                       $"Без COM-коннектора мост работать не может. Выполните от администратора: regsvr32 \"{platform.ComConnectorDll}\"";
            Ok("COM-коннектор зарегистрирован.");
        }
        else Ok($"V83.COMConnector ({platform.Bitness}) зарегистрирован: {com.RegisteredPath}");
        api.Com = com;

        var probe = await _helpers.RunAsync(platform.Bitness, "probe", null, TimeSpan.FromSeconds(60), ct);
        api.ComProbeOk = probe.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
        if (!api.ComProbeOk)
        {
            api.ComProbeError = probe.TryGetProperty("error", out var err) ? err.GetString() : "неизвестная ошибка";
            return $"COM-коннектор не создаётся ({platform.Bitness}): {api.ComProbeError}";
        }
        Ok($"Тест CreateObject(\"V83.COMConnector\") в {platform.Bitness}-помощнике прошёл.");

        // 3. Локальный HTTP-сервер с ключом сессии
        var key = SessionKey.Generate();
        _server = new MiniHttpServer(key, api.HandleAsync);
        _server.Log += Warn;
        _server.Start();
        Info($"Локальный сервер: http://127.0.0.1:{_server.Port} (требует ключ сессии)");

        // 4. cloudflared quick tunnel
        SetStatus("Запуск туннеля…", "Cloudflare quick tunnel (trycloudflare.com)");
        string exe;
        try { exe = await CloudflaredTunnel.EnsureExecutableAsync(_sessionDir, Info, ct); }
        catch (Exception ex)
        {
            return $"Не удалось получить cloudflared.exe: {ex.Message}. Скачайте вручную {CloudflaredTunnel.AssetName} " +
                   "с github.com/cloudflare/cloudflared/releases и положите рядом с агентом под именем cloudflared.exe.";
        }

        _tunnel = new CloudflaredTunnel();
        _tunnel.Log += Info;
        string host;
        try { host = await _tunnel.StartAsync(exe, _server.Port, TimeSpan.FromSeconds(60), ct); }
        catch (Exception ex)
        {
            return $"Туннель не запустился: {ex.Message} Возможно, антивирус или файрвол блокирует cloudflared.exe " +
                   "или исходящие подключения к Cloudflare (порт 7844/443).";
        }
        Info($"Туннель: https://{host}");

        var link = BridgeLink.Create(host, key.Value);
        SetStatus("Проверка через интернет…", link.BaseUrl + "/status");
        var verifyError = await CloudflaredTunnel.VerifyAsync(link, TimeSpan.FromSeconds(90), ct, m => Info("Проверка: " + m));
        var warning = false;
        if (verifyError is not null)
        {
            if (_tunnel.RegisteredConnections == 0)
                return $"Туннель не подтвердился: проверка /status через интернет не прошла ({verifyError}), " +
                       "и cloudflared не сообщил о зарегистрированных соединениях. Скорее всего, антивирус/файрвол или прокси блокирует cloudflared.";
            warning = true;
            Warn($"Самопроверка через интернет не прошла ({verifyError}), но cloudflared зарегистрировал соединений: {_tunnel.RegisteredConnections}. " +
                 "Туннель, скорее всего, работает — на этом сервере просто не резолвится/не открывается адрес trycloudflare.com. WideS проверит связь со своей стороны.");
        }
        else Ok("Сквозная проверка /status через туннель прошла.");

        // 5. Буфер обмена
        var text = link.ToString();
        LinkBox.Text = text;
        LinkPanel.Visibility = Visibility.Visible;
        if (TrySetClipboard(text)) Ok("Строка подключения скопирована в буфер обмена — вставьте её в WideS.");
        else Warn("Не удалось записать буфер обмена, нажмите «Копировать».");
        if (warning)
            SetStatus("Подключено (с предупреждением)", "Самопроверка не прошла, но туннель зарегистрирован. Строка в буфере — WideS проверит связь сам.", "WarningBrush");
        else
            SetStatus("Подключено", "Строка wides-bridge:// в буфере обмена. Не закрывайте окно, пока работаете.", "SuccessBrush");
        return null;
    }

    private static bool TrySetClipboard(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(100); }
        }
        return false;
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(LinkBox.Text) && TrySetClipboard(LinkBox.Text)) Ok("Скопировано.");
    }

    private async Task StopSessionAsync()
    {
        _connected = false;
        _cts?.Cancel();
        _tunnel?.Dispose();
        _tunnel = null;
        if (_server is not null) { await _server.DisposeAsync(); _server = null; }
        LinkPanel.Visibility = Visibility.Collapsed;
        ConnectButton.Content = "Подключиться";
    }

    private void Shutdown()
    {
        _cts?.Cancel();
        _tunnel?.Dispose();
        try { _server?.DisposeAsync().AsTask().Wait(2000); } catch { }
        _helpers.Dispose();
        try { if (Directory.Exists(_sessionDir)) Directory.Delete(_sessionDir, true); } catch { } // ничего не оставляем на сервере
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
}
