using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DevCockpit;

/// <summary>
/// Быстрые подключения без открытия раздела: избранное и частота, Jump List на значке панели задач,
/// меню трея, глобальные горячие клавиши на подключение и команды из командной строки
/// (--connect &lt;id&gt;, --search, --view &lt;раздел&gt;), переданные в уже запущенный экземпляр.
/// </summary>
public partial class MainWindow
{
    private const int ConnectionHotkeyBaseId = 3000;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private static readonly Regex CompanyServerName = new(@"^WS\s?\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly Dictionary<int, Guid> _connectionHotkeyIds = new();

    private static bool IsCompanyServer(ConnectionItem item) =>
        CompanyServerName.IsMatch(item.Name.Trim()) ||
        item.Tags.Contains("компан", StringComparison.OrdinalIgnoreCase);

    /// <summary>Порядок для быстрых списков: избранные, затем по частоте и давности.</summary>
    private List<ConnectionItem> RankedConnections() => _connections.Connections
        .OrderByDescending(c => c.IsFavorite)
        .ThenByDescending(c => c.ConnectCount)
        .ThenByDescending(c => IsCompanyServer(c))
        .ThenByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
        .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>Сначала избранные; если их нет — самые частые (до limit штук).</summary>
    /// <summary>3.0: только подключения с галочкой «Показывать в Dock».</summary>
    private List<ConnectionItem> DockConnections() =>
        RankedConnections().Where(c => c.ShowInDock).ToList();

    private void ToggleShowInDock(ConnectionItem item)
    {
        item.ShowInDock = !item.ShowInDock;
        _connectionsStore.Save(_connections);
        AddLog("OK", item.ShowInDock ? $"В Dock: {item.Name}" : $"Убрано из Dock: {item.Name}");
        RefreshQuickAccess(registerHotkeys: false);
    }

    private List<ConnectionItem> QuickConnections(int limit)
    {
        var favorites = _connections.Connections.Where(c => c.IsFavorite)
            .OrderByDescending(c => c.ConnectCount).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (favorites.Count > 0) return favorites.Take(limit).ToList();
        // Пока истории нет — серверы компании (WS2–WS5), к ним подключаются чаще всего.
        return RankedConnections().Where(c => c.ConnectCount > 0 || IsCompanyServer(c)).Take(limit).ToList();
    }

    private void RecordConnectionUse(ConnectionItem item)
    {
        item.LastConnectedAt = DateTime.Now;
        item.ConnectCount++;
        try
        {
            _connectionsStore.Save(_connections);
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"Не удалось сохранить статистику подключений: {ex.Message}");
        }

        RefreshQuickAccess(registerHotkeys: false);
    }

    private void ToggleFavorite(ConnectionItem item)
    {
        item.IsFavorite = !item.IsFavorite;
        _connectionsStore.Save(_connections);
        AddLog("OK", item.IsFavorite ? $"В избранном: {item.Name}" : $"Убрано из избранного: {item.Name}");
        RefreshQuickAccess(registerHotkeys: false);
    }

    /// <summary>Обновить всё, где видны быстрые подключения.</summary>
    private void RefreshQuickAccess(bool registerHotkeys = true)
    {
        RefreshDockConnections();
        UpdateJumpList();
        if (registerHotkeys) RegisterConnectionHotkeys();
        RenderSidebarQuickConnect();
    }

    // ---------- Jump List (правый клик по значку WideS на панели задач) ----------

    private void UpdateJumpList()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;
            var jumpList = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
            var favorites = _connections.Connections.Where(c => c.IsFavorite)
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Take(12).ToList();
            foreach (var item in favorites)
            {
                jumpList.JumpItems.Add(ConnectJumpTask(exe, item, "Избранные серверы"));
            }

            foreach (var item in RankedConnections().Where(c => !c.IsFavorite && (c.ConnectCount > 0 || IsCompanyServer(c))).Take(5))
            {
                jumpList.JumpItems.Add(ConnectJumpTask(exe, item, "Частые"));
            }

            jumpList.JumpItems.Add(new JumpTask
            {
                Title = $"Поиск и подключение ({AppHotkeys.Text("global.search")})",
                Description = "Найти сервер по имени и подключиться",
                ApplicationPath = exe,
                Arguments = "--search",
                IconResourcePath = exe
            });
            jumpList.JumpItems.Add(new JumpTask
            {
                Title = "Все подключения",
                ApplicationPath = exe,
                Arguments = "--view connections",
                IconResourcePath = exe
            });
            JumpList.SetJumpList(System.Windows.Application.Current, jumpList);
            jumpList.Apply();
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"Jump List: {ex.Message}");
        }
    }

    private static JumpTask ConnectJumpTask(string exe, ConnectionItem item, string category) => new()
    {
        Title = string.IsNullOrWhiteSpace(item.Hotkey) ? item.Name : $"{item.Name}   ({item.Hotkey})",
        Description = $"Подключиться: {item.Type} {item.Address}",
        ApplicationPath = exe,
        Arguments = $"--connect {item.Id:D}",
        IconResourcePath = exe,
        CustomCategory = category
    };

    // ---------- Команды от второго экземпляра / Jump List ----------

    /// <summary>
    /// payload: «activate», «connect:&lt;id&gt;», «search», «view:&lt;раздел&gt;».
    /// Подключение не разворачивает окно WideS — сразу открывается RDP/AnyDesk.
    /// </summary>
    private void HandleExternalCommand(string? payload)
    {
        payload = payload?.Trim() ?? "";
        if (payload.StartsWith("connect:", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(payload["connect:".Length..], out var id))
        {
            var item = _connections.Connections.FirstOrDefault(c => c.Id == id);
            if (item is null)
            {
                ShowFromTray();
                AddLog("ERR", "Подключение из Jump List не найдено — возможно, его удалили.");
                ShowConnections();
                return;
            }

            Connect(item);
            return;
        }

        // Диагностика раскладки мессенджеров (только геометрия) — в %TEMP%\wides-geometry.txt, окно не трогаем.
        if (payload.StartsWith("diag:geometry:", StringComparison.OrdinalIgnoreCase))
        {
            if (_messengerWebApps is null) return;
            _ = int.TryParse(payload["diag:geometry:".Length..], out var simWidth);
            _ = DumpMessengerGeometryAsync(_messengerWebApps, simWidth);
            return;
        }

        if (payload.Equals("search", StringComparison.OrdinalIgnoreCase))
        {
            ShowFromTray();
            ShowGlobalSearch();
            return;
        }

        if (payload.StartsWith("view:", StringComparison.OrdinalIgnoreCase))
        {
            ShowFromTray();
            ActivateView(payload["view:".Length..].Trim().ToLowerInvariant());
            return;
        }

        ShowFromTray();
    }

    private static async Task DumpMessengerGeometryAsync(MessengerWebAppsView view, int simWidth)
    {
        try
        {
            var text = await view.DumpGeometryAsync(simWidth);
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wides-geometry.txt"), text);
        }
        catch
        {
        }
    }

    // ---------- Меню трея ----------

    private void BuildTrayMenu(Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var open = new Forms.ToolStripMenuItem("Открыть WideS") { Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold) };
        open.Click += (_, _) => ShowFromTray();
        menu.Items.Add(open);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var quick = QuickConnections(10);
        var anyFavorite = _connections.Connections.Any(c => c.IsFavorite);
        menu.Items.Add(new Forms.ToolStripLabel(anyFavorite ? "Избранные серверы" : "Частые подключения") { ForeColor = Drawing.Color.FromArgb(0x9A, 0x9A, 0x9A) });
        if (quick.Count == 0)
        {
            menu.Items.Add(new Forms.ToolStripLabel("Отметьте звёздочкой в «Подключениях»") { ForeColor = Drawing.Color.FromArgb(0x7A, 0x7A, 0x7A) });
        }

        foreach (var item in quick)
        {
            var entry = new Forms.ToolStripMenuItem(item.Name)
            {
                ShortcutKeyDisplayString = string.IsNullOrWhiteSpace(item.Hotkey) ? item.Type : item.Hotkey,
                ToolTipText = $"{item.Type}: {item.Address}"
            };
            var captured = item;
            entry.Click += (_, _) => Dispatcher.BeginInvoke(() => Connect(captured));
            menu.Items.Add(entry);
        }

        var search = new Forms.ToolStripMenuItem("Найти сервер…") { ShortcutKeyDisplayString = AppHotkeys.Get("global.search") };
        search.Click += (_, _) => Dispatcher.BeginInvoke(() => { ShowFromTray(); ShowGlobalSearch(); });
        menu.Items.Add(search);

        var islandToggle = new Forms.ToolStripMenuItem("Dynamic Island") { Checked = _settings.DynamicIslandEnabled };
        islandToggle.Click += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _settings.DynamicIslandEnabled = !_settings.DynamicIslandEnabled;
            SaveSettingsQuietly("Dynamic Island");
            ApplyDynamicIslandSetting();
        });
        menu.Items.Add(islandToggle);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var exit = new Forms.ToolStripMenuItem("Выход");
        exit.Click += (_, _) =>
        {
            _allowExit = true;
            _trayIcon?.Dispose();
            Close();
        };
        menu.Items.Add(exit);
    }

    /// <summary>Тёмное меню трея в цветах темы Raycast.</summary>
    private sealed class DarkTrayColors : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Bg = Drawing.Color.FromArgb(0x1C, 0x1C, 0x1C);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(0x5A, 0x16, 0x1D);
        private static readonly Drawing.Color Line = Drawing.Color.FromArgb(0x33, 0x33, 0x33);
        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color MenuBorder => Line;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color SeparatorDark => Line;
        public override Drawing.Color SeparatorLight => Bg;
    }

    private static Forms.ContextMenuStrip CreateTrayMenuShell()
    {
        var menu = new Forms.ContextMenuStrip
        {
            Renderer = new Forms.ToolStripProfessionalRenderer(new DarkTrayColors()) { RoundedEdges = false },
            ForeColor = Drawing.Color.FromArgb(0xF0, 0xF0, 0xF0),
            BackColor = Drawing.Color.FromArgb(0x1C, 0x1C, 0x1C),
            ShowImageMargin = false,
            Font = new Drawing.Font("Segoe UI", 9.5f)
        };
        return menu;
    }

    // ---------- Горячие клавиши на подключение ----------


    private void RegisterConnectionHotkeys()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        foreach (var id in _connectionHotkeyIds.Keys)
        {
            UnregisterHotKey(handle, id);
        }

        _connectionHotkeyIds.Clear();
        var nextId = ConnectionHotkeyBaseId;
        foreach (var item in _connections.Connections.Where(c => !string.IsNullOrWhiteSpace(c.Hotkey)))
        {
            if (!TryParseHotkey(item.Hotkey, out var modifiers, out var key)) continue;
            var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            if (RegisterHotKey(handle, nextId, modifiers | ModNoRepeat, vk))
            {
                _connectionHotkeyIds[nextId] = item.Id;
            }
            else
            {
                AddLog("ERR", $"Горячая клавиша {item.Hotkey} для «{item.Name}» занята другой программой.");
            }

            nextId++;
        }
    }

    private void UnregisterConnectionHotkeys(IntPtr handle)
    {
        foreach (var id in _connectionHotkeyIds.Keys)
        {
            UnregisterHotKey(handle, id);
        }

        _connectionHotkeyIds.Clear();
    }

    private bool TryHandleConnectionHotkey(int id)
    {
        if (!_connectionHotkeyIds.TryGetValue(id, out var connectionId)) return false;
        var item = _connections.Connections.FirstOrDefault(c => c.Id == connectionId);
        if (item is not null) Connect(item);
        return true;
    }

    private void EditConnectionHotkey(ConnectionItem item)
    {
        var captured = CaptureHotkey($"Горячая клавиша для «{item.Name}»", item.Hotkey);
        if (captured is null) return;
        var value = string.IsNullOrEmpty(captured) ? "" : AppHotkeys.Normalize(captured);
        var conflict = FindHotkeyConflict(value, exceptConnectionId: item.Id);
        if (conflict is not null)
        {
            WpfMessageBox.Show(this, $"{AppHotkeys.Pretty(value)} уже занято: {conflict}. Выберите другое сочетание.", "Горячая клавиша");
            return;
        }

        item.Hotkey = value;
        _connectionsStore.Save(_connections);
        RefreshQuickAccess();
        AddLog("OK", string.IsNullOrEmpty(value) ? $"Горячая клавиша убрана: {item.Name}" : $"Горячая клавиша {value} → {item.Name}");
    }

    public static bool TryParseHotkey(string text, out uint modifiers, out Key key)
    {
        modifiers = 0;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModControl; break;
                case "alt": modifiers |= ModAlt; break;
                case "shift": modifiers |= ModShift; break;
                case "win": modifiers |= ModWin; break;
                default: return false;
            }
        }

        var last = parts[^1];
        if (last.Length == 1 && char.IsDigit(last[0]))
        {
            key = Key.D0 + (last[0] - '0');
        }
        else if (!Enum.TryParse(last, true, out key))
        {
            return false;
        }

        return (modifiers & (ModControl | ModAlt | ModWin)) != 0 && key != Key.None;
    }

    public static string FormatHotkey(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key is >= Key.D0 and <= Key.D9 ? ((int)(key - Key.D0)).ToString()
            : key is >= Key.NumPad0 and <= Key.NumPad9 ? "NumPad" + (int)(key - Key.NumPad0)
            : key.ToString());
        return string.Join("+", parts);
    }
}

/// <summary>Небольшое стеклянное окно: «нажмите сочетание клавиш».</summary>
public sealed class HotkeyCaptureWindow : Window
{
    private readonly TextBlock _combo;
    private readonly WpfButton _save;

    public string Result { get; private set; } = "";

    private readonly bool _allowNoModifier;

    public HotkeyCaptureWindow(string title, string current, bool allowNoModifier = false)
    {
        _allowNoModifier = allowNoModifier;
        Title = "Горячая клавиша";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Result = current ?? "";

        var stack = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = DesignTokens.FontTitle,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var hint = new TextBlock
        {
            Text = allowNoModifier
                ? "Нажмите клавишу или сочетание, например F11 или Ctrl+Shift+F. Enter — сохранить, Esc — отмена."
                : "Нажмите сочетание с Ctrl или Alt, например Ctrl+Alt+2. Enter — сохранить, Esc — отмена, Backspace — убрать.",
            FontSize = DesignTokens.FontSmall,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 14)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        stack.Children.Add(hint);

        _combo = new TextBlock
        {
            Text = string.IsNullOrEmpty(Result) ? "Не назначена" : Result,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        var comboShell = new Border
        {
            CornerRadius = new CornerRadius(DesignTokens.RadiusControl),
            Padding = new Thickness(12, 14, 12, 14),
            Child = _combo
        };
        comboShell.SetResourceReference(Border.BackgroundProperty, "InputBgBrush");
        stack.Children.Add(comboShell);

        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var clear = new WpfButton { Content = "Убрать", Focusable = false };
        clear.SetResourceReference(StyleProperty, "GhostButton");
        clear.Click += (_, _) => { Result = ""; _combo.Text = "Не назначена"; };
        var cancel = new WpfButton { Content = "Отмена", Focusable = false };
        cancel.SetResourceReference(StyleProperty, "GhostButton");
        cancel.Click += (_, _) => DialogResult = false;
        _save = new WpfButton { Content = "Сохранить", Focusable = false };
        _save.SetResourceReference(StyleProperty, "PrimaryButton");
        _save.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(clear);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_save);
        stack.Children.Add(buttons);

        var frame = new Border { Child = stack };
        frame.SetResourceReference(StyleProperty, "DialogFrame");
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceSolidBrush");
        frame.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Content = frame;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            DialogResult = false;
            return;
        }

        if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            DialogResult = true;
            return;
        }

        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            Result = "";
            _combo.Text = "Не назначена";
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (!_allowNoModifier && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
        {
            _combo.Text = "Нужен Ctrl или Alt";
            return;
        }

        Result = MainWindow.FormatHotkey(modifiers, key);
        _combo.Text = Result;
    }
}
