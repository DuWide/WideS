using System.Windows.Input;

namespace DevCockpit;

/// <summary>Описание одного сочетания клавиш WideS.</summary>
public sealed record HotkeyDefinition(string Id, string Title, string? Description, string Group, string Default, bool Global, bool AllowNoModifier = false);

/// <summary>
/// 2.1.1: все сочетания WideS в одном месте. Пользовательские значения лежат в settings.json (Hotkeys):
/// нет ключа — сочетание по умолчанию, пустая строка — сочетание отключено.
/// </summary>
public static class AppHotkeys
{
    public const string GroupGlobal = "Везде — работают из любого окна";
    public const string GroupApp = "В окне WideS";
    public const string GroupMessengers = "Мессенджеры";
    public const string GroupEditor = "Заметки";

    public static readonly HotkeyDefinition[] Definitions =
    [
        new("global.dock", "Dock — сочетанием", "Дополнительно к кнопке Dock; можно отключить", GroupGlobal, "Ctrl+Alt+Space", true),
        new("global.screenshot", "Скриншот с пометками", "Выделить область, нарисовать стрелку, скопировать", GroupGlobal, "Ctrl+Alt+S", true),
        new("global.note", "Новая заметка", null, GroupGlobal, "Alt+F1", true),
        new("global.task", "Новая задача", null, GroupGlobal, "Alt+F2", true),
        new("global.search", "Поиск по WideS", "Проекты, заметки, серверы, задачи", GroupGlobal, "Ctrl+K", true),
        new("nav.back", "Назад", null, GroupApp, "Alt+Left", false),
        new("nav.forward", "Вперёд", null, GroupApp, "Alt+Right", false),
        new("view.immersive", "Режим чтения манги", "Во весь экран и обратно", GroupApp, "F11", false, AllowNoModifier: true),
        new("messengers.toggle", "Другой мессенджер", null, GroupMessengers, "Ctrl+Tab", false),
        new("messengers.whatsapp", "WhatsApp", null, GroupMessengers, "Alt+1", false),
        new("messengers.telegram", "Telegram", null, GroupMessengers, "Alt+2", false),
        new("note.save", "Сохранить заметку", "В редакторе, просмотре и в панели заметок", GroupEditor, "Ctrl+S", false),
    ];

    private static Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public static void Load(Dictionary<string, string>? overrides)
    {
        _overrides = new Dictionary<string, string>(overrides ?? new(), StringComparer.OrdinalIgnoreCase);
    }

    public static HotkeyDefinition Definition(string id) => Definitions.First(d => d.Id == id);

    /// <summary>Текущее сочетание («Ctrl+K») или пустая строка, если отключено.</summary>
    public static string Get(string id)
    {
        if (_overrides.TryGetValue(id, out var value)) return value ?? "";
        return Definitions.FirstOrDefault(d => d.Id == id)?.Default ?? "";
    }

    public static bool IsDefault(string id) => !_overrides.ContainsKey(id);

    /// <summary>Подпись для подсказок: «Ctrl+K» или «не назначена».</summary>
    public static string Text(string id)
    {
        var value = Get(id);
        return string.IsNullOrEmpty(value) ? "не назначена" : Pretty(value);
    }

    public static string Pretty(string value) => value.Replace("Left", "←").Replace("Right", "→");

    public static bool TryParse(string? text, out ModifierKeys modifiers, out Key key, bool allowNoModifier = false)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win": modifiers |= ModifierKeys.Windows; break;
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

        if (key == Key.None) return false;
        return allowNoModifier || (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
    }

    /// <summary>Единый вид сочетания для сравнения (NumPad1 = 1, порядок модификаторов).</summary>
    public static string Normalize(string? text)
    {
        if (!TryParse(text, out var modifiers, out var key, allowNoModifier: true)) return (text ?? "").Trim();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) key = Key.D0 + (key - Key.NumPad0);
        return MainWindow.FormatHotkey(modifiers, key);
    }

    public static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Нажато ли сейчас сочетание <paramref name="id"/> (для PreviewKeyDown).</summary>
    public static bool Matches(string id, System.Windows.Input.KeyEventArgs e)
    {
        var value = Get(id);
        if (!TryParse(value, out var modifiers, out var key, allowNoModifier: true)) return false;
        var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
        if (pressed is >= Key.NumPad0 and <= Key.NumPad9) pressed = Key.D0 + (pressed - Key.NumPad0);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) key = Key.D0 + (key - Key.NumPad0);
        return pressed == key && Keyboard.Modifiers == modifiers;
    }

    /// <summary>Флаги RegisterHotKey (MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8).</summary>
    public static uint ToNativeModifiers(ModifierKeys modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= 0x0001;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= 0x0002;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= 0x0004;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= 0x0008;
        return result;
    }
}
