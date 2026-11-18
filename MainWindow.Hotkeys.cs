using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WpfButton = System.Windows.Controls.Button;
using WpfMessageBox = System.Windows.MessageBox;

namespace DevCockpit;

/// <summary>
/// 2.1.1: настраиваемые сочетания клавиш — глобальные (RegisterHotKey), внутри окна и на подключения.
/// Раздел «Настройки → Горячие клавиши»: записать новое сочетание, сбросить к стандартному, проверка конфликтов.
/// </summary>
public partial class MainWindow
{
    private static readonly (string Id, int NativeId)[] GlobalHotkeyIds =
    [
        ("global.note", HotkeyNewNote),
        ("global.task", HotkeyNewTask),
        ("global.dock", HotkeyDock),
        ("global.search", HotkeySearch),
        ("global.screenshot", HotkeyScreenshot)
    ];

    /// <summary>Ctrl+1…9 — разделы бокового меню, это сочетание не переназначается.</summary>
    private static bool IsSectionHotkey(string value) =>
        AppHotkeys.TryParse(value, out var modifiers, out var key, allowNoModifier: true) &&
        modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9;

    private void RegisterAppGlobalHotkeys()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        UnregisterAppGlobalHotkeys(handle);
        foreach (var (id, nativeId) in GlobalHotkeyIds)
        {
            var value = AppHotkeys.Get(id);
            if (!AppHotkeys.TryParse(value, out var modifiers, out var key)) continue;
            var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            if (!RegisterHotKey(handle, nativeId, AppHotkeys.ToNativeModifiers(modifiers), vk))
            {
                AddLog("ERR", $"Сочетание {value} («{AppHotkeys.Definition(id).Title}») занято другой программой.");
            }
        }
    }

    private static void UnregisterAppGlobalHotkeys(IntPtr handle)
    {
        foreach (var (_, nativeId) in GlobalHotkeyIds)
        {
            UnregisterHotKey(handle, nativeId);
        }
    }

    /// <summary>
    /// Окно записи сочетания. На время записи глобальные сочетания снимаются,
    /// иначе Windows перехватит, например, Ctrl+Alt+Space до окна.
    /// </summary>
    private string? CaptureHotkey(string title, string current, bool allowNoModifier = false)
    {
        var handle = new WindowInteropHelper(this).Handle;
        UnregisterAppGlobalHotkeys(handle);
        UnregisterConnectionHotkeys(handle);
        try
        {
            var dialog = new HotkeyCaptureWindow(title, current, allowNoModifier) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        }
        finally
        {
            RegisterAppGlobalHotkeys();
            RegisterConnectionHotkeys();
        }
    }

    /// <summary>Кто ещё использует это сочетание (null — свободно).</summary>
    private string? FindHotkeyConflict(string value, string? exceptHotkeyId = null, Guid? exceptConnectionId = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var target = exceptHotkeyId is null ? null : AppHotkeys.Definition(exceptHotkeyId);
        if (IsSectionHotkey(value))
        {
            return "переход по разделам бокового меню (Ctrl+1…9)";
        }

        foreach (var def in AppHotkeys.Definitions)
        {
            if (def.Id == exceptHotkeyId) continue;
            if (!AppHotkeys.Same(AppHotkeys.Get(def.Id), value)) continue;
            // Сочетания внутри окна разных разделов не мешают друг другу, но глобальное перехватывает всё.
            var bothLocal = target is not null && !target.Global && !def.Global && def.Group != target.Group;
            if (!bothLocal) return $"«{def.Title}»";
        }

        foreach (var connection in _connections.Connections)
        {
            if (connection.Id == exceptConnectionId) continue;
            if (AppHotkeys.Same(connection.Hotkey, value)) return $"подключение «{connection.Name}»";
        }

        return null;
    }

    private void ChangeAppHotkey(HotkeyDefinition def)
    {
        var value = CaptureHotkey($"Сочетание для «{def.Title}»", AppHotkeys.Get(def.Id), def.AllowNoModifier);
        if (value is null) return;
        value = string.IsNullOrEmpty(value) ? "" : AppHotkeys.Normalize(value);
        var conflict = FindHotkeyConflict(value, exceptHotkeyId: def.Id);
        if (conflict is not null)
        {
            WpfMessageBox.Show(this, $"{AppHotkeys.Pretty(value)} уже занято: {conflict}. Выберите другое сочетание.", "Горячие клавиши");
            return;
        }

        if (string.Equals(value, AppHotkeys.Normalize(def.Default), StringComparison.OrdinalIgnoreCase))
        {
            _settings.Hotkeys.Remove(def.Id);
        }
        else
        {
            _settings.Hotkeys[def.Id] = value;
        }

        ApplyHotkeyChange(string.IsNullOrEmpty(value) ? $"сочетание «{def.Title}» отключено" : $"{def.Title} — {AppHotkeys.Pretty(value)}");
    }

    private void ResetAppHotkey(HotkeyDefinition def)
    {
        var conflict = FindHotkeyConflict(def.Default, exceptHotkeyId: def.Id);
        if (conflict is not null)
        {
            WpfMessageBox.Show(this, $"Стандартное {AppHotkeys.Pretty(def.Default)} сейчас занято: {conflict}. Сначала измените то сочетание.", "Горячие клавиши");
            return;
        }

        _settings.Hotkeys.Remove(def.Id);
        ApplyHotkeyChange($"{def.Title} — по умолчанию ({AppHotkeys.Pretty(def.Default)})");
    }

    private void ResetAllAppHotkeys()
    {
        if (_settings.Hotkeys.Count == 0) return;
        if (WpfMessageBox.Show(this, "Вернуть все сочетания WideS к стандартным? Клавиши подключений не изменятся.", "Горячие клавиши",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var connectionConflict = AppHotkeys.Definitions
            .Select(d => (d, c: _connections.Connections.FirstOrDefault(c => AppHotkeys.Same(c.Hotkey, d.Default))))
            .FirstOrDefault(x => x.c is not null);
        if (connectionConflict.c is not null)
        {
            WpfMessageBox.Show(this, $"{AppHotkeys.Pretty(connectionConflict.d.Default)} назначено подключению «{connectionConflict.c.Name}». Сначала измените его.", "Горячие клавиши");
            return;
        }

        _settings.Hotkeys.Clear();
        ApplyHotkeyChange("все сочетания — по умолчанию");
    }

    private void ApplyHotkeyChange(string what)
    {
        AppHotkeys.Load(_settings.Hotkeys);
        _settingsStore.Save(_settings);
        RegisterAppGlobalHotkeys();
        RefreshHotkeyHints();
        AddLog("OK", $"Горячие клавиши: {what}.");
        ShowSettings();
    }

    /// <summary>Подсказки с сочетаниями в шапке и Dock.</summary>
    private void RefreshHotkeyHints()
    {
        if (FindName("SearchHotkeyHint") is TextBlock hint)
        {
            var value = AppHotkeys.Get("global.search");
            hint.Text = string.IsNullOrEmpty(value) ? "" : AppHotkeys.Pretty(value).Replace("+", " ");
        }

        DockToggleButton.ToolTip = $"Dock — кольцо ({DockTrigger.Pretty(DockTriggerValue)}; {AppHotkeys.Text("global.dock")})";
        _dockWindow?.RefreshHotkeyHints();
    }

    private IEnumerable<UIElement> BuildHotkeySettings()
    {
        var groups = AppHotkeys.Definitions.GroupBy(d => d.Group);
        foreach (var group in groups)
        {
            var rows = group.Select(def => (UIElement)HotkeySettingRow(def)).ToList();
            if (group.Key == AppHotkeys.GroupGlobal)
            {
                rows.Insert(0, DockTriggerRow());
            }

            if (group.Key == AppHotkeys.GroupApp)
            {
                rows.Insert(0, SettingRow("Разделы", "Номер — в подсказке пункта боковой панели. Не переназначается.", HotkeyChip("Ctrl 1…9")));
            }

            yield return SettingsGroup(group.Key, rows.ToArray());
        }

        // Подключения: свои глобальные сочетания на сервер.
        var withKeys = _connections.Connections.Where(c => !string.IsNullOrWhiteSpace(c.Hotkey)).OrderBy(c => c.Name).ToList();
        var connectionRows = new List<UIElement>();
        foreach (var item in withKeys)
        {
            connectionRows.Add(SettingRow(item.Name, item.Type, HotkeyControls(
                item.Hotkey,
                isDefault: false,
                change: () => { EditConnectionHotkey(item); ShowSettings(); },
                reset: null,
                clear: () =>
                {
                    item.Hotkey = "";
                    _connectionsStore.Save(_connections);
                    RefreshQuickAccess();
                    AddLog("OK", $"Горячая клавиша убрана: {item.Name}");
                    ShowSettings();
                },
                automationName: $"Сочетание подключения {item.Name}")));
        }

        var free = _connections.Connections.Where(c => string.IsNullOrWhiteSpace(c.Hotkey)).OrderBy(c => c.Name).ToList();
        if (free.Count > 0)
        {
            var picker = UiHelpers.CreateToolbarComboBox(240);
            picker.Width = 240;
            foreach (var c in free) picker.Items.Add(new SelectOption(c.Name, c.Id.ToString()));
            picker.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(picker, "Подключение для сочетания");
            var assign = SecondaryAction("Назначить…", "keyboard", () =>
            {
                if (picker.SelectedItem is not SelectOption option) return;
                var item = _connections.Connections.FirstOrDefault(c => c.Id.ToString() == option.Value);
                if (item is null) return;
                EditConnectionHotkey(item);
                ShowSettings();
            });
            assign.Margin = new Thickness(8, 0, 0, 0);
            var line = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            line.Children.Add(picker);
            line.Children.Add(assign);
            connectionRows.Add(SettingRow("Добавить сочетание", "Работает из любого окна, даже когда WideS свёрнут", line));
        }

        yield return SettingsGroup("Подключения — работают из любого окна", connectionRows.ToArray());

        var resetAll = SecondaryAction("Сбросить все", "reload", ResetAllAppHotkeys, "Вернуть стандартные сочетания WideS");
        resetAll.IsEnabled = _settings.Hotkeys.Count > 0;
        yield return SettingsGroup(null, SettingRow("Стандартные сочетания", "Вернуть все сочетания WideS по умолчанию", resetAll));
    }

    private FrameworkElement HotkeySettingRow(HotkeyDefinition def)
    {
        var description = def.Description;
        if (!AppHotkeys.IsDefault(def.Id))
        {
            description = (string.IsNullOrEmpty(description) ? "" : description + " · ") + $"по умолчанию {AppHotkeys.Pretty(def.Default)}";
        }

        return SettingRow(def.Title, description, HotkeyControls(
            AppHotkeys.Get(def.Id),
            AppHotkeys.IsDefault(def.Id),
            change: () => ChangeAppHotkey(def),
            reset: () => ResetAppHotkey(def),
            clear: def.Global && !string.IsNullOrEmpty(AppHotkeys.Get(def.Id))
                ? () => { _settings.Hotkeys[def.Id] = ""; ApplyHotkeyChange($"сочетание «{def.Title}» отключено"); }
                : null,
            automationName: $"Сочетание {def.Title}"));
    }

    private FrameworkElement HotkeyControls(string value, bool isDefault, Action change, Action? reset, Action? clear, string automationName)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var chip = HotkeyChip(string.IsNullOrEmpty(value) ? "не назначена" : AppHotkeys.Pretty(value).Replace("+", " "));
        chip.MinWidth = 96;
        chip.Cursor = System.Windows.Input.Cursors.Hand;
        chip.ToolTip = "Щёлкните, чтобы записать новое сочетание";
        chip.MouseLeftButtonUp += (_, _) => change();
        panel.Children.Add(chip);
        var record = IconButton("edit", change, "Записать новое сочетание", 28);
        System.Windows.Automation.AutomationProperties.SetName(record, $"Изменить: {automationName}");
        record.Margin = new Thickness(6, 0, 0, 0);
        panel.Children.Add(record);
        if (reset is not null)
        {
            var resetButton = IconButton("reload", reset, "Сбросить по умолчанию", 28);
            System.Windows.Automation.AutomationProperties.SetName(resetButton, $"Сбросить: {automationName}");
            resetButton.IsEnabled = !isDefault;
            resetButton.Opacity = isDefault ? 0.35 : 1;
            panel.Children.Add(resetButton);
        }

        if (clear is not null)
        {
            var clearButton = IconButton("close", clear, "Убрать сочетание", 28);
            System.Windows.Automation.AutomationProperties.SetName(clearButton, $"Убрать: {automationName}");
            panel.Children.Add(clearButton);
        }

        return panel;
    }
}
