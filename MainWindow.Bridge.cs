using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WideS.BridgeAgent.Core;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;

namespace DevCockpit;

/// <summary>Раздел «1С-мост»: клиенты, подключение к агенту по строке из буфера, локальный MCP-сервер для Cursor.</summary>
public partial class MainWindow : IBridgeContext
{
    private readonly JsonFileStore<BridgeStoreData> _bridgeStore = new(AppPaths.BridgeClientsJson);
    private BridgeStoreData _bridge = new();
    private BridgeClipboardWatcher? _bridgeClipboard;
    private readonly BridgeMcpHost _bridgeMcp = new();
    private string? _bridgeMcpError;
    private readonly DispatcherTimer _bridgeHealthTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private int _bridgeHealthFailures;
    private BridgeLink? _bridgeLink;
    private Guid? _bridgeConnectedId;
    private JsonNode? _bridgeAgentStatus;
    private DateTime? _bridgeStatusAt;
    private BridgeLink? _bridgePendingLink;
    private bool _bridgeConnecting;
    private readonly List<string> _bridgeLog = [];
    private BridgeExtensionService? _bridgeExtSvc;
    private BridgeExtensionService BridgeExt => _bridgeExtSvc ??= new BridgeExtensionService(this);
    private readonly DispatcherTimer _bridgeDeferredTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private TextBlock? _bridgeDumpProgressText;
    private WpfTextBox? _bridgeLogBox;

    private void InitializeBridge()
    {
        try
        {
            _bridge = _bridgeStore.Load();
        }
        catch (Exception ex)
        {
            AddLog("ERR", "1С-мост: " + ex.Message);
        }

        _ = StartBridgeMcpAsync();
        try
        {
            _bridgeClipboard = new BridgeClipboardWatcher(Dispatcher);
            _bridgeClipboard.LinkDetected += link => _ = OnBridgeLinkDetectedAsync(link);
        }
        catch (Exception ex)
        {
            BridgeLog("ERR", "Не удалось включить слежение за буфером обмена: " + ex.Message);
        }

        _bridgeHealthTimer.Tick += async (_, _) => await BridgeHealthCheckAsync();
        _bridgeDeferredTimer.Tick += async (_, _) =>
        {
            if (_bridgeLink is null || _bridgeConnectedId is not Guid id) return;
            try { await BridgeExt.RetryDueAsync(id); }
            catch (Exception ex) { BridgeLog("ERR", "Отложенная операция: " + ex.Message); }
        };
        _bridgeDeferredTimer.Start();
    }

    private void ShutdownBridge()
    {
        _bridgeHealthTimer.Stop();
        _bridgeDeferredTimer.Stop();
        _bridgeClipboard?.Dispose();
        try { _bridgeMcp.StopAsync().Wait(2000); } catch { }
    }

    private int BridgeMcpPort => _settings.BridgeMcpPort is > 0 and < 65536 ? _settings.BridgeMcpPort : BridgeMcpHost.DefaultPort;

    private async Task StartBridgeMcpAsync()
    {
        try
        {
            await _bridgeMcp.StartAsync(BridgeMcpTools.CreateRegistry(this, BridgeExt), BridgeMcpPort);
            _bridgeMcpError = null;
            BridgeLog("OK", $"MCP для Cursor запущен: {_bridgeMcp.Url}");
        }
        catch (SocketException ex)
        {
            _bridgeMcpError = $"порт {BridgeMcpPort} занят ({ex.SocketErrorCode})";
            BridgeLog("ERR", $"MCP не запущен: {_bridgeMcpError}. Смените порт в разделе «1С-мост».");
        }
        catch (Exception ex)
        {
            _bridgeMcpError = ex.Message;
            BridgeLog("ERR", "MCP не запущен: " + ex.Message);
        }
        if (_currentViewKey == "bridge") ShowBridge();
    }

    // ---------- IBridgeContext (вызывается из потоков MCP) ----------

    Task<BridgeSnapshot> IBridgeContext.GetSnapshotAsync() => Dispatcher.InvokeAsync(() =>
    {
        var client = ActiveBridgeClient();
        var link = client is not null && client.Id == _bridgeConnectedId ? _bridgeLink : null;
        return new BridgeSnapshot(client?.Clone(), link, _bridgeAgentStatus?.DeepClone(), _bridgeStatusAt);
    }).Task;

    void IBridgeContext.Log(string status, string message) => Dispatcher.BeginInvoke(() => BridgeLog(status, message));

    Task<string> IBridgeContext.EnsureExtensionFolderAsync(Guid clientId) => Dispatcher.InvokeAsync(() =>
    {
        var c = _bridge.Clients.First(x => x.Id == clientId);
        if (string.IsNullOrWhiteSpace(c.ExtensionFolder))
        {
            c.ExtensionFolder = BridgeExtensionService.DefaultExtensionFolder(c);
            SaveBridge();
            BridgeLog("OK", $"Папка расширения для «{c.Name}»: {c.ExtensionFolder}");
        }
        Directory.CreateDirectory(c.ExtensionFolder);
        return c.ExtensionFolder;
    }).Task;

    void IBridgeContext.ExtensionStateChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_currentViewKey == "bridge") ShowBridge();
    });

    void IBridgeContext.DumpProgressChanged(string? text) => Dispatcher.BeginInvoke(() =>
    {
        if (text is not null && _bridgeDumpProgressText is not null) _bridgeDumpProgressText.Text = "Выгрузка конфигурации: " + text;
        else if (_currentViewKey == "bridge") ShowBridge();
    });

    Task IBridgeContext.SaveMetadataDumpAsync(Guid clientId, string folder, string config, string version, DateTime dumpedAt) => Dispatcher.InvokeAsync(() =>
    {
        var c = _bridge.Clients.FirstOrDefault(x => x.Id == clientId);
        if (c is null) return;
        c.MetadataDumpFolder = folder;
        c.MetadataConfigName = config;
        c.MetadataConfigVersion = version;
        c.MetadataDumpedAt = dumpedAt;
        SaveBridge();
    }).Task;

    private async Task BridgeDumpFromUiAsync(bool force)
    {
        var r = await BridgeExt.DumpBaseConfigAsync(force);
        if (r["cancelled"]?.GetValue<bool>() == true) return;
        WpfMessageBox.Show(this, r["ok"]?.GetValue<bool>() == true
                ? $"Конфигурация {r["config"]} {r["version"]}: " +
                  (r["reused"]?.GetValue<bool>() == true ? $"выгрузка этой версии уже есть ({r["dumpedAt"]}), повторно не скачивал." : $"выгружена ({r["files"]} файлов, {r["timings"]?["total"]} с).") +
                  $"\n\nПапка: {r["folder"]}"
                : "Не удалось выгрузить конфигурацию: " + r["error"],
            "WideS");
    }

    private static string MetadataLine(BridgeClientItem c) => c.MetadataFromBase
        ? (string.IsNullOrWhiteSpace(c.MetadataDumpFolder)
            ? "Метаданные: из базы — ещё не выгружались"
            : $"Метаданные: из базы — {c.MetadataConfigName} {c.MetadataConfigVersion}, выгружено {c.MetadataDumpedAt:dd.MM.yyyy HH:mm}")
        : $"Метаданные: моя выгрузка — {(string.IsNullOrWhiteSpace(c.ConfigDumpFolder) ? "папка не указана" : c.ConfigDumpFolder)}";

    // ---------- Cursor ----------

    private void ConnectCursor()
    {
        try
        {
            var r = CursorMcpConfig.Apply(BridgeMcpPort);
            BridgeLog("OK", $"Cursor: {r.Message} {r.Path}" + (r.BackupPath is null ? "" : $" (копия: {r.BackupPath})"));
            WpfMessageBox.Show(this, r.Changed ? r.Message : r.Message + "\nЕсли инструменты WideS в Cursor не видны — перезапустите Cursor.", "WideS",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            BridgeLog("ERR", "Cursor: " + ex.Message);
            WpfMessageBox.Show(this, "Не удалось записать настройку Cursor: " + ex.Message, "WideS", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Расширение (из раздела) ----------

    private async Task BridgePullFromUiAsync()
    {
        var r = await BridgeExt.PullAsync(false);
        if (r["ok"]?.GetValue<bool>() != true && r["localChanges"] is not null &&
            WpfMessageBox.Show(this, r["error"] + "\n\nПерезаписать локальные изменения версией из базы?", "WideS",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            await BridgeExt.PullAsync(true);
    }

    private async Task BridgePushFromUiAsync()
    {
        var r = await BridgeExt.PushAsync();
        var msg = r["status"]?.ToString() switch
        {
            "applied" => $"Расширение обновлено и применено ({r["loadMode"]}, {r["seconds"]} с). Резервная копия: {r["backup"]}.",
            "no-changes" => "Изменений нет.",
            "locked" => r["message"]?.ToString() ?? "База занята — операция отложена.",
            _ => "Ошибка: " + r["error"]
        };
        WpfMessageBox.Show(this, msg, "WideS");
    }

    private async Task BridgeRollbackFromUiAsync()
    {
        var list = await BridgeExt.ListBackupsAsync();
        var items = (list["backups"] as JsonArray ?? [])
            .Select(b => ($"{b!["name"]}  ·  {b["sizeKb"]} КБ", (object)b["name"]!.ToString())).ToList();
        if (items.Count == 0) { WpfMessageBox.Show(this, "Резервных копий пока нет (они делаются перед каждой отправкой).", "WideS"); return; }
        if (PickFromList("Откатить расширение из копии", items) is not string name) return;
        if (WpfMessageBox.Show(this, $"Загрузить в базу расширение из копии {name} и применить?", "WideS",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var r = await BridgeExt.RollbackAsync(name);
        WpfMessageBox.Show(this, r["status"]?.ToString() switch
        {
            "applied" => $"Откат выполнен ({name}).",
            "locked" => r["message"]?.ToString() ?? "База занята — откат отложен.",
            _ => "Ошибка: " + r["error"]
        }, "WideS");
    }

    private Border? BridgeDeferredCard()
    {
        _bridgeDumpProgressText = null;
        var items = BridgeExt.Queue.Load().OrderByDescending(i => i.CreatedAt).Take(10).ToList();
        if (items.Count == 0 && BridgeExt.BusyWith is null && !BridgeExt.IsDumping) return null;
        var card = BridgePanel();
        var stack = new StackPanel();
        stack.Children.Add(Text("Операции", 14, (WpfBrush)FindResource("TextBrush"), new Thickness(0, 0, 0, 8), FontWeights.SemiBold));
        if (BridgeExt.IsDumping)
        {
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var cancel = CompactActionButton("Отмена", () => { BridgeExt.CancelDump(); BridgeLog("WARN", "Выгрузка конфигурации: отмена…"); });
            DockPanel.SetDock(cancel, Dock.Right);
            line.Children.Add(cancel);
            _bridgeDumpProgressText = Text("Выгрузка конфигурации: " + (BridgeExt.DumpProgress ?? "…"), 12, (WpfBrush)FindResource("TextBrush"), new Thickness(0, 0, 8, 0));
            _bridgeDumpProgressText.TextWrapping = TextWrapping.Wrap;
            line.Children.Add(_bridgeDumpProgressText);
            stack.Children.Add(line);
        }
        if (BridgeExt.BusyWith is not null) stack.Children.Add(Muted("Выполняется: " + BridgeExt.BusyWith));
        foreach (var i in items)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            if (i.Status == "pending")
                buttons.Children.Add(CompactActionButton("Повторить сейчас", () => _ = BridgeExt.RetryAsync(i.Id)));
            buttons.Children.Add(CompactActionButton("Удалить", () => BridgeExt.RemoveDeferred(i.Id)));
            DockPanel.SetDock(buttons, Dock.Right);
            line.Children.Add(buttons);
            var info = i.Status == "pending"
                ? $"Ждёт: {BridgeExtensionService.KindTitle(i.Kind)} · {i.ClientName} / {i.Extension} · следующая попытка {i.NextAttemptAt:dd.MM HH:mm} (каждые {i.IntervalMinutes} мин) · попыток {i.Attempts}"
                : $"Выполнено {i.DoneAt:dd.MM HH:mm}: {BridgeExtensionService.KindTitle(i.Kind)} · {i.ClientName} / {i.Extension}";
            var tb = Text(info, 12, (WpfBrush)FindResource(i.Status == "pending" ? "TextBrush" : "MutedBrush"), new Thickness(0, 0, 8, 0));
            tb.TextWrapping = TextWrapping.Wrap;
            tb.ToolTip = string.IsNullOrWhiteSpace(i.LastError) ? null : i.LastError;
            line.Children.Add(tb);
            stack.Children.Add(line);
        }
        card.Child = stack;
        return card;
    }

    /// <summary>Активный клиент: подключённый, иначе выбранный.</summary>
    private BridgeClientItem? ActiveBridgeClient() =>
        _bridge.Clients.FirstOrDefault(c => c.Id == _bridgeConnectedId) ??
        _bridge.Clients.FirstOrDefault(c => c.Id == _bridge.SelectedClientId);

    private bool IsBridgeConnected(BridgeClientItem c) => _bridgeLink is not null && _bridgeConnectedId == c.Id;

    private void BridgeLog(string status, string message)
    {
        _bridgeLog.Add($"[{DateTime.Now:HH:mm:ss}] {status,-4} {message}");
        if (_bridgeLog.Count > 300) _bridgeLog.RemoveRange(0, _bridgeLog.Count - 300);
        if (_bridgeLogBox is not null)
        {
            _bridgeLogBox.Text = string.Join(Environment.NewLine, _bridgeLog);
            _bridgeLogBox.ScrollToEnd();
        }
        AddLog(status, "1С-мост: " + message);
    }

    private void SaveBridge() => _bridgeStore.Save(_bridge);

    // ---------- Подключение по строке из буфера ----------

    private async Task OnBridgeLinkDetectedAsync(BridgeLink link)
    {
        if (_bridgeLink == link && _bridgeConnectedId is not null) return;
        BridgeLog("OK", $"В буфере строка моста: {link.Host}");
        var client = PickClientForLink();
        if (client is null)
        {
            _bridgePendingLink = link;
            BridgeLog("WARN", _bridge.Clients.Count == 0
                ? "Нет клиентов: добавьте клиента в разделе «1С-мост», затем нажмите «Подключить» у него."
                : "Клиент не выбран: нажмите «Подключить» у нужного клиента в разделе «1С-мост».");
            if (_currentViewKey == "bridge") ShowBridge();
            return;
        }
        await ConnectBridgeAsync(client, link);
    }

    private BridgeClientItem? PickClientForLink()
    {
        var selected = _bridge.Clients.FirstOrDefault(c => c.Id == _bridge.SelectedClientId);
        if (selected is not null) return selected;
        if (_bridge.Clients.Count == 1) return _bridge.Clients[0];
        if (_bridge.Clients.Count == 0) return null;
        return PickFromList("К какому клиенту подключить?", _bridge.Clients.Select(c => (c.Name + "  ·  " + c.BaseDisplay, (object)c)).ToList()) as BridgeClientItem;
    }

    private async Task ConnectBridgeAsync(BridgeClientItem client, BridgeLink link)
    {
        if (_bridgeConnecting) return;
        _bridgeConnecting = true;
        try
        {
            BridgeLog("OK", $"Проверяю агента для «{client.Name}»…");
            var status = await BridgeAgentClient.GetStatusWithRetryAsync(link, TimeSpan.FromSeconds(90), m => BridgeLog("WARN", m), CancellationToken.None);
            _bridgeLink = link;
            _bridgeConnectedId = client.Id;
            _bridgeAgentStatus = status;
            _bridgeStatusAt = DateTime.Now;
            _bridgePendingLink = null;
            _bridgeHealthFailures = 0;
            _bridge.SelectedClientId = client.Id;
            SaveBridge();
            _bridgeHealthTimer.Start();
            var platform = status["selectedPlatform"];
            BridgeLog("OK", $"Подключено: «{client.Name}» · агент {status["agentVersion"]} на {status["machine"]}" +
                            (platform is null ? "" : $" · платформа {platform["version"]} {platform["bitness"]}") +
                            $" · COM: {status["comConnector"]?["state"]}");
        }
        catch (Exception ex)
        {
            BridgeLog("ERR", $"Агент не отвечает ({link.Host}): {ex.Message}");
        }
        finally
        {
            _bridgeConnecting = false;
            if (_currentViewKey == "bridge") ShowBridge();
        }
    }

    private void DisconnectBridge()
    {
        _bridgeHealthTimer.Stop();
        _bridgeLink = null;
        _bridgeConnectedId = null;
        _bridgeAgentStatus = null;
        _bridgeClipboard?.ResetLast();
        BridgeLog("OK", "Отключено от агента.");
        if (_currentViewKey == "bridge") ShowBridge();
    }

    private async Task BridgeHealthCheckAsync()
    {
        if (_bridgeLink is null) { _bridgeHealthTimer.Stop(); return; }
        try
        {
            _bridgeAgentStatus = await BridgeAgentClient.GetStatusAsync(_bridgeLink, CancellationToken.None);
            _bridgeStatusAt = DateTime.Now;
            _bridgeHealthFailures = 0;
        }
        catch (Exception ex)
        {
            if (++_bridgeHealthFailures < 2) return;
            BridgeLog("WARN", "Связь с агентом потеряна: " + ex.Message);
            _bridgeHealthTimer.Stop();
            _bridgeLink = null;
            _bridgeConnectedId = null;
            _bridgeClipboard?.ResetLast();
            if (_currentViewKey == "bridge") ShowBridge();
        }
    }

    private async Task<IReadOnlyList<string>> LoadBridgeExtensionNamesAsync(BridgeClientItem draft)
    {
        if (_bridgeLink is null) throw new InvalidOperationException("агент не подключён");
        var json = await BridgeAgentClient.ListExtensionsAsync(_bridgeLink, draft, CancellationToken.None);
        var names = json["extensions"]?.AsArray().Select(e => e?["name"]?.GetValue<string>() ?? "").Where(n => n.Length > 0).ToList() ?? [];
        BridgeLog("OK", $"Расширения «{draft.Name}»: {(names.Count == 0 ? "нет" : string.Join(", ", names))}");
        return names;
    }

    private async Task PickBridgeExtensionAsync(BridgeClientItem client)
    {
        if (!IsBridgeConnected(client))
        {
            BridgeLog("WARN", $"«{client.Name}» не подключён: запустите агента у клиента и скопируйте строку моста.");
            return;
        }
        try
        {
            var json = await BridgeAgentClient.ListExtensionsAsync(_bridgeLink!, client, CancellationToken.None);
            var items = json["extensions"]?.AsArray()
                .Select(e => ($"{e?["name"]}  ·  v{e?["version"]}  ·  {(e?["active"]?.GetValue<bool?>() == true ? "активно" : "не активно")}", (object)(e?["name"]?.GetValue<string>() ?? "")))
                .ToList() ?? [];
            BridgeLog("OK", $"Расширений в базе «{client.Name}»: {items.Count}");
            if (items.Count == 0) return;
            if (PickFromList($"Расширение для «{client.Name}»", items) is string name && name.Length > 0)
            {
                client.ExtensionName = name;
                SaveBridge();
                BridgeLog("OK", $"«{client.Name}»: привязано расширение {name}");
                ShowBridge();
            }
        }
        catch (Exception ex)
        {
            BridgeLog("ERR", $"Список расширений «{client.Name}»: {ex.Message}");
        }
    }

    // ---------- Раздел ----------

    private void ShowBridge()
    {
        EnterView("bridge");
        _viewScope = "bridge";
        SetTitle("1С-мост", "Клиенты 1С, подключение через агента и MCP для Cursor");
        var root = new StackPanel();

        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(ActionButton("Новый клиент", AddBridgeClient));
        top.Children.Add(ActionButton("Строка из буфера", () => { _bridgeClipboard?.ResetLast(); _bridgeClipboard?.CheckClipboard(); }, false));
        if (_bridgeLink is not null)
        {
            top.Children.Add(ActionButton("Проверить связь", () => _ = BridgeHealthCheckAndShowAsync(), false));
            top.Children.Add(ActionButton("Отключить", DisconnectBridge, false));
        }
        root.Children.Add(top);

        root.Children.Add(BridgeStatusCard());
        if (BridgeDeferredCard() is { } deferredCard) root.Children.Add(deferredCard);

        if (_bridgePendingLink is not null)
        {
            var banner = BridgePanel();
            banner.BorderBrush = (WpfBrush)FindResource("AccentBorderBrush");
            banner.BorderThickness = new Thickness(1);
            var stack = new StackPanel();
            stack.Children.Add(Text($"Получена строка моста ({_bridgePendingLink.Host}). Нажмите «Подключить» у нужного клиента.", 13, (WpfBrush)FindResource("TextBrush"), new Thickness()));
            banner.Child = stack;
            root.Children.Add(banner);
        }

        if (_bridge.Clients.Count == 0)
        {
            root.Children.Add(UiHelpers.EmptyState("Клиентов нет", "Добавьте клиента: база 1С, логин администратора, расширение и локальные папки.", "Новый клиент", AddBridgeClient));
        }
        else
        {
            foreach (var client in _bridge.Clients.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                root.Children.Add(BridgeClientRow(client));
        }

        var logCard = BridgePanel();
        var logStack = new StackPanel();
        logStack.Children.Add(Text("Журнал моста", 14, (WpfBrush)FindResource("TextBrush"), new Thickness(0, 0, 0, 8), FontWeights.SemiBold));
        _bridgeLogBox = new WpfTextBox
        {
            IsReadOnly = true,
            Height = 200,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
            FontSize = 11,
            Text = string.Join(Environment.NewLine, _bridgeLog)
        };
        logStack.Children.Add(_bridgeLogBox);
        logCard.Child = logStack;
        root.Children.Add(logCard);
        _bridgeLogBox.ScrollToEnd();

        root.Children.Add(BridgeSettingsCard());
        ContentHost.Content = root;
    }

    private async Task BridgeHealthCheckAndShowAsync()
    {
        _bridgeHealthFailures = 1; // одна неудача — сразу считаем связь потерянной
        await BridgeHealthCheckAsync();
        if (_bridgeLink is not null) BridgeLog("OK", "Агент на связи.");
        if (_currentViewKey == "bridge") ShowBridge();
    }

    private Border BridgePanel() => new()
    {
        Background = (WpfBrush)FindResource("CardBrush"),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(14, 12, 14, 12),
        Margin = new Thickness(0, 0, 0, 8)
    };

    private Ellipse BridgeDot(bool on) => new()
    {
        Width = 10,
        Height = 10,
        Margin = new Thickness(0, 0, 12, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Fill = (WpfBrush)FindResource(on ? "SuccessBrush" : "SubtleBrush")
    };

    private Border BridgeStatusCard()
    {
        var card = BridgePanel();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var connected = _bridge.Clients.FirstOrDefault(c => c.Id == _bridgeConnectedId);
        var dot = BridgeDot(connected is not null && _bridgeLink is not null);
        grid.Children.Add(dot);

        var text = new StackPanel();
        text.Children.Add(Text(connected is not null && _bridgeLink is not null
                ? $"Подключено: {connected.Name}"
                : _bridgeConnecting ? "Подключаюсь…" : "Нет подключения к агенту",
            14, (WpfBrush)FindResource("TextBrush"), new Thickness(), FontWeights.SemiBold));
        string detail;
        if (connected is not null && _bridgeLink is not null)
        {
            var p = _bridgeAgentStatus?["selectedPlatform"];
            detail = $"{_bridgeLink.Host} · агент {_bridgeAgentStatus?["agentVersion"]} на {_bridgeAgentStatus?["machine"]}" +
                     (p is null ? "" : $" · 1С {p["version"]} {p["bitness"]}") +
                     (_bridgeStatusAt is null ? "" : $" · проверено {_bridgeStatusAt:HH:mm:ss}");
        }
        else
        {
            detail = "На сервере клиента запустите WideS.BridgeAgent.exe и нажмите «Подключиться» — строка из буфера подхватится сама.";
        }
        text.Children.Add(Text(detail, 11, (WpfBrush)FindResource("MutedBrush"), new Thickness(0, 4, 0, 0)));
        text.Children.Add(Text(_bridgeMcp.IsRunning
                ? $"MCP для Cursor: {_bridgeMcp.Url} · работает"
                : $"MCP для Cursor: не запущен{(_bridgeMcpError is null ? "" : " — " + _bridgeMcpError)}",
            11, (WpfBrush)FindResource(_bridgeMcp.IsRunning ? "MutedBrush" : "DangerBrush"), new Thickness(0, 4, 0, 0)));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var copy = CompactActionButton("Подключить Cursor", ConnectCursor);
        copy.ToolTip = $"Записать сервер «{CursorMcpConfig.ServerKey}» в {CursorMcpConfig.DefaultPath} (остальные серверы не трогаются, старый файл сохраняется копией)";
        copy.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(copy, 2);
        grid.Children.Add(copy);
        card.Child = grid;
        return card;
    }

    private Border BridgeClientRow(BridgeClientItem client)
    {
        var isSelected = _bridge.SelectedClientId == client.Id;
        var isConnected = IsBridgeConnected(client);
        var row = BridgePanel();
        row.Cursor = System.Windows.Input.Cursors.Hand;
        row.BorderThickness = new Thickness(1);
        row.BorderBrush = isSelected ? (WpfBrush)FindResource("AccentBorderBrush") : System.Windows.Media.Brushes.Transparent;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(BridgeDot(isConnected));

        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = client.Name + (isSelected ? "  · выбран" : ""),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        left.Children.Add(new TextBlock
        {
            Text = client.BaseDisplay + (string.IsNullOrWhiteSpace(client.Login) ? "" : $"  ·  логин {client.Login}"),
            FontSize = 11,
            Foreground = (WpfBrush)FindResource("MutedBrush"),
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        left.Children.Add(new TextBlock
        {
            Text = $"Расширение: {(string.IsNullOrWhiteSpace(client.ExtensionName) ? "не выбрано" : client.ExtensionName)}" +
                   $"  ·  папка расширения: {(string.IsNullOrWhiteSpace(client.ExtensionFolder) ? "—" : client.ExtensionFolder)}",
            FontSize = 11,
            Foreground = (WpfBrush)FindResource("SubtleBrush"),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        left.Children.Add(new TextBlock
        {
            Text = MetadataLine(client),
            FontSize = 11,
            Foreground = (WpfBrush)FindResource("SubtleBrush"),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(left, 1);
        grid.Children.Add(left);

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        if (!isConnected && _bridgePendingLink is not null)
        {
            var link = _bridgePendingLink;
            actions.Children.Add(CompactActionButton("Подключить", () => _ = ConnectBridgeAsync(client, link)));
        }
        if (isConnected)
            actions.Children.Add(CompactActionButton("Расширения", () => _ = PickBridgeExtensionAsync(client)));
        if (isConnected && client.MetadataFromBase && !BridgeExt.IsDumping)
        {
            var hasDump = !string.IsNullOrWhiteSpace(client.MetadataDumpFolder);
            var dumpButton = CompactActionButton(hasDump ? "Обновить выгрузку" : "Выгрузить конфигурацию", () => _ = BridgeDumpFromUiAsync(hasDump));
            dumpButton.ToolTip = "Выгрузить основную конфигурацию базы в файлы (метаданные для Cursor)";
            actions.Children.Add(dumpButton);
        }
        var menu = new List<(string, Action)>();
        if (isConnected && !string.IsNullOrWhiteSpace(client.ExtensionName))
        {
            menu.Add(("Выгрузить расширение в папку (pull)", () => _ = BridgePullFromUiAsync()));
            menu.Add(("Отправить изменения в базу (push)", () => _ = BridgePushFromUiAsync()));
            menu.Add(("Откатить из резервной копии…", () => _ = BridgeRollbackFromUiAsync()));
        }
        if (isConnected && client.MetadataFromBase && !BridgeExt.IsDumping)
        {
            menu.Add(("Выгрузить конфигурацию (если версия сменилась)", () => _ = BridgeDumpFromUiAsync(false)));
            menu.Add(("Обновить выгрузку конфигурации (заново)", () => _ = BridgeDumpFromUiAsync(true)));
        }
        menu.AddRange(new List<(string, Action)>
        {
            ("Сделать выбранным", () => SelectBridgeClient(client)),
            ("Изменить", () => EditBridgeClient(client)),
            ("Открыть папку расширения", () => OpenBridgeFolder(client.ExtensionFolder)),
            ("Открыть папку метаданных конфигурации", () => OpenBridgeFolder(client.EffectiveMetadataFolder)),
            ("Удалить", () => DeleteBridgeClient(client))
        });
        actions.Children.Add(RowOverflowButton(menu.ToArray()));
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        row.Child = grid;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsInsideButton(e.OriginalSource as DependencyObject)) SelectBridgeClient(client);
        };
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && !IsInsideButton(e.OriginalSource as DependencyObject)) EditBridgeClient(client);
        };
        return row;
    }

    private Border BridgeSettingsCard()
    {
        var card = BridgePanel();
        var stack = new StackPanel();
        stack.Children.Add(Text("Настройки моста", 14, (WpfBrush)FindResource("TextBrush"), new Thickness(0, 0, 0, 8), FontWeights.SemiBold));
        stack.Children.Add(Muted("Порт MCP-сервера для Cursor (только этот компьютер). При смене порта запись WideS в mcp.json Cursor обновится сама."));
        var line = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var portBox = new WpfTextBox { Text = BridgeMcpPort.ToString(), Width = 120, Margin = new Thickness(0, 3, 8, 3), VerticalContentAlignment = VerticalAlignment.Center };
        line.Children.Add(portBox);
        line.Children.Add(ActionButton("Сохранить и перезапустить MCP", () =>
        {
            if (!int.TryParse(portBox.Text.Trim(), out var port) || port < 1024 || port > 65535)
            {
                WpfMessageBox.Show(this, "Порт — число от 1024 до 65535.", "WideS");
                return;
            }
            _settings.BridgeMcpPort = port;
            _settingsStore.Save(_settings);
            try
            {
                var r = CursorMcpConfig.Apply(port, onlyIfPresent: true);
                BridgeLog("OK", r.Changed ? $"mcp.json Cursor обновлён на порт {port} — перезапустите Cursor." : "Cursor: " + r.Message);
            }
            catch (Exception ex) { BridgeLog("ERR", "Cursor mcp.json: " + ex.Message); }
            _ = StartBridgeMcpAsync();
        }, false));
        stack.Children.Add(line);
        stack.Children.Add(Muted($"Клиенты хранятся в {AppPaths.BridgeClientsJson}, пароли 1С — зашифрованы DPAPI."));
        card.Child = stack;
        return card;
    }

    private void SelectBridgeClient(BridgeClientItem client)
    {
        if (_bridge.SelectedClientId == client.Id) return;
        _bridge.SelectedClientId = client.Id;
        SaveBridge();
        ShowBridge();
    }

    private void OpenBridgeFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            BridgeLog("WARN", $"Папка не найдена: {(string.IsNullOrWhiteSpace(path) ? "(не указана)" : path)}");
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private Func<BridgeClientItem, Task<IReadOnlyList<string>>>? BridgeExtensionLoader() =>
        _bridgeLink is null ? null : LoadBridgeExtensionNamesAsync;

    private void AddBridgeClient()
    {
        var win = new BridgeClientEditorWindow(null, BridgeExtensionLoader()) { Owner = this };
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            _bridge.Clients.Add(win.Client);
            _bridge.SelectedClientId ??= win.Client.Id;
            SaveBridge();
            BridgeLog("OK", $"Клиент добавлен: {win.Client.Name}");
            ShowBridge();
        };
        EditorWindowHelper.ShowNearOwner(win);
    }

    private void EditBridgeClient(BridgeClientItem client)
    {
        if (EditorWindowHelper.TryActivate(client.Id)) return;
        var win = new BridgeClientEditorWindow(client, BridgeExtensionLoader()) { Owner = this };
        EditorWindowHelper.Register(client.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            var index = _bridge.Clients.FindIndex(c => c.Id == client.Id);
            if (index >= 0) _bridge.Clients[index] = win.Client;
            SaveBridge();
            BridgeLog("OK", $"Клиент изменён: {win.Client.Name}");
            ShowBridge();
        };
        EditorWindowHelper.ShowNearOwner(win);
    }

    private void DeleteBridgeClient(BridgeClientItem client)
    {
        if (WpfMessageBox.Show(this, $"Удалить клиента «{client.Name}»? Папки на диске не трогаются.", "WideS",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (IsBridgeConnected(client)) DisconnectBridge();
        _bridge.Clients.RemoveAll(c => c.Id == client.Id);
        if (_bridge.SelectedClientId == client.Id) _bridge.SelectedClientId = null;
        SaveBridge();
        BridgeLog("OK", $"Клиент удалён: {client.Name}");
        ShowBridge();
    }

    /// <summary>Небольшое окно выбора из списка (прозрачный диалог в стиле WideS). Возвращает Value или null.</summary>
    private object? PickFromList(string title, IReadOnlyList<(string Label, object Value)> items)
    {
        var list = new System.Windows.Controls.ListBox
        {
            ItemsSource = items.Select(i => i.Label).ToList(),
            SelectedIndex = 0,
            Margin = new Thickness(18, 12, 18, 12),
            MinHeight = 120,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (WpfBrush)FindResource("TextBrush")
        };
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 520,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Topmost = !IsVisible
        };
        if (IsVisible) dialog.Owner = this;
        object? result = null;
        void Accept()
        {
            if (list.SelectedIndex < 0) return;
            result = items[list.SelectedIndex].Value;
            dialog.Close();
        }
        list.MouseDoubleClick += (_, _) => Accept();

        var header = new Border { Style = (Style)FindResource("DialogHeader"), Height = 42 };
        header.MouseLeftButtonDown += (_, _) => { try { dialog.DragMove(); } catch { } };
        header.Child = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = (WpfBrush)FindResource("TextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        var footer = new Border { Style = (Style)FindResource("DialogFooter"), Height = 56 };
        var buttons = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        var ok = new WpfButton { Content = "Выбрать", Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        ok.Click += (_, _) => Accept();
        var cancel = new WpfButton { Content = "Отмена", Style = (Style)FindResource("GhostButton"), IsCancel = true };
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        footer.Child = buttons;
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 400 });
        dialog.Content = new Border { Style = (Style)FindResource("DialogFrame"), Child = layout };
        dialog.ShowDialog();
        return result;
    }
}
