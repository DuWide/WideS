using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfClipboard = System.Windows.Clipboard;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfButton = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace DevCockpit;

public enum ClipKind { Text, Image, Files }

public sealed class ClipItem
{
    public ClipKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string[] Files { get; init; } = [];
    public BitmapSource? Image { get; init; }
    public DateTime At { get; set; } = DateTime.Now;
    public bool Pinned { get; set; }

    public string Preview => Kind switch
    {
        ClipKind.Image => Image is null ? "Картинка" : $"Картинка {Image.PixelWidth}×{Image.PixelHeight}",
        ClipKind.Files => Files.Length == 1 ? Path.GetFileName(Files[0]) : $"Файлы: {Files.Length} — {string.Join(", ", Files.Take(3).Select(Path.GetFileName))}",
        _ => Text
    };

    public bool SameContent(ClipItem other) =>
        Kind == other.Kind && Kind switch
        {
            ClipKind.Text => Text == other.Text,
            ClipKind.Files => Files.SequenceEqual(other.Files, StringComparer.OrdinalIgnoreCase),
            _ => false
        };
}

/// <summary>
/// 2.3.1: история буфера обмена. Слушает WM_CLIPBOARDUPDATE (AddClipboardFormatListener) через своё скрытое
/// окно-сообщение. Последние 30 записей (закреплённые не вытесняются), текст, файлы и картинки (до 6 картинок —
/// только в памяти). Пароли, скопированные из WideS (и всё, что программы помечают «не сохранять в журнал»),
/// не попадают в историю. Сохранение между запусками — по желанию, зашифровано Windows (DPAPI, только текст и файлы).
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const int MaxItems = 30;
    private const int MaxImages = 6;
    private const int MaxTextLength = 200_000;

    private readonly HwndSource _source;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly string _storePath;
    private bool _ignoreNext;
    private bool _persist;

    public ClipboardHistoryService(string storePath, bool persist)
    {
        _storePath = storePath;
        _persist = persist;
        var parameters = new HwndSourceParameters("WideS clipboard") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        AddClipboardFormatListener(_source.Handle);
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Capture();
        };
        if (persist) Load();
    }

    public List<ClipItem> Items { get; } = new();

    public event Action? Changed;

    public bool Persist
    {
        get => _persist;
        set
        {
            _persist = value;
            if (value) Save();
            else DeleteStore();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            _debounce.Stop();
            _debounce.Start();
        }

        return IntPtr.Zero;
    }

    private void Capture()
    {
        if (_ignoreNext)
        {
            _ignoreNext = false;
            return;
        }

        ClipItem? item = null;
        for (var attempt = 0; attempt < 3 && item is null; attempt++)
        {
            try
            {
                var data = WpfClipboard.GetDataObject();
                if (data is null) return;
                var formats = data.GetFormats(false);
                // Пароли из WideS и других менеджеров паролей: Windows-маркеры «не сохранять в журнал».
                if (formats.Any(f => f is "ExcludeClipboardContentFromMonitorProcessing" or "Clipboard Viewer Ignore"))
                {
                    return;
                }

                if (formats.Contains("CanIncludeInClipboardHistory") && data.GetData("CanIncludeInClipboardHistory") is MemoryStream flag &&
                    flag.Length >= 4 && BitConverter.ToInt32(flag.ToArray(), 0) == 0)
                {
                    return;
                }

                if (WpfClipboard.ContainsFileDropList())
                {
                    var list = WpfClipboard.GetFileDropList();
                    var files = list.Cast<string>().ToArray();
                    if (files.Length > 0) item = new ClipItem { Kind = ClipKind.Files, Files = files };
                }
                else if (WpfClipboard.ContainsText())
                {
                    var text = WpfClipboard.GetText();
                    if (string.IsNullOrWhiteSpace(text)) return;
                    if (text.Length > MaxTextLength) text = text[..MaxTextLength];
                    item = new ClipItem { Kind = ClipKind.Text, Text = text };
                }
                else if (WpfClipboard.ContainsImage())
                {
                    var image = WpfClipboard.GetImage();
                    if (image is null || (long)image.PixelWidth * image.PixelHeight > 40_000_000) return;
                    var copy = new WriteableBitmap(image);
                    copy.Freeze();
                    item = new ClipItem { Kind = ClipKind.Image, Image = copy };
                }
                else
                {
                    return;
                }
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(40);
            }
            catch
            {
                return;
            }
        }

        if (item is not null) Add(item);
    }

    private void Add(ClipItem item)
    {
        var existing = Items.FirstOrDefault(i => i.SameContent(item));
        if (existing is not null)
        {
            Items.Remove(existing);
            existing.At = DateTime.Now;
            Items.Insert(0, existing);
        }
        else
        {
            Items.Insert(0, item);
        }

        Trim();
        Changed?.Invoke();
        if (_persist) Save();
    }

    private void Trim()
    {
        var images = Items.Where(i => i.Kind == ClipKind.Image && !i.Pinned).Skip(MaxImages).ToList();
        foreach (var i in images) Items.Remove(i);
        while (Items.Count(i => !i.Pinned) > MaxItems)
        {
            var last = Items.LastOrDefault(i => !i.Pinned);
            if (last is null) break;
            Items.Remove(last);
        }
    }

    /// <summary>Положить запись обратно в буфер (без нажатий в чужие окна); сама запись поднимается наверх.</summary>
    public bool CopyToClipboard(ClipItem item)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                _ignoreNext = true;
                switch (item.Kind)
                {
                    case ClipKind.Text:
                        WpfClipboard.SetText(item.Text, System.Windows.TextDataFormat.UnicodeText);
                        break;
                    case ClipKind.Image when item.Image is not null:
                        WpfClipboard.SetImage(item.Image);
                        break;
                    case ClipKind.Files:
                        var list = new StringCollection();
                        list.AddRange(item.Files);
                        WpfClipboard.SetFileDropList(list);
                        break;
                }

                Items.Remove(item);
                item.At = DateTime.Now;
                Items.Insert(0, item);
                Changed?.Invoke();
                if (_persist) Save();
                return true;
            }
            catch (COMException)
            {
                _ignoreNext = false;
                System.Threading.Thread.Sleep(50);
            }
        }

        return false;
    }

    public void Remove(ClipItem item)
    {
        Items.Remove(item);
        Changed?.Invoke();
        if (_persist) Save();
    }

    public void TogglePin(ClipItem item)
    {
        item.Pinned = !item.Pinned;
        Trim();
        Changed?.Invoke();
        if (_persist) Save();
    }

    /// <summary>Очистить всё, кроме закреплённого.</summary>
    public void ClearUnpinned()
    {
        Items.RemoveAll(i => !i.Pinned);
        Changed?.Invoke();
        if (_persist) Save();
    }

    // ---------- Сохранение (по желанию) ----------

    private sealed record Stored(ClipKind Kind, string Text, string[] Files, DateTime At, bool Pinned);

    private void Save()
    {
        try
        {
            var data = Items.Where(i => i.Kind != ClipKind.Image)
                .Select(i => new Stored(i.Kind, i.Text, i.Files, i.At, i.Pinned)).ToList();
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            var temp = _storePath + ".tmp";
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, _storePath, overwrite: true);
        }
        catch
        {
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_storePath)) return;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(_storePath), null, DataProtectionScope.CurrentUser);
            var data = JsonSerializer.Deserialize<List<Stored>>(Encoding.UTF8.GetString(bytes)) ?? [];
            Items.AddRange(data.Select(d => new ClipItem { Kind = d.Kind, Text = d.Text ?? "", Files = d.Files ?? [], At = d.At, Pinned = d.Pinned }));
        }
        catch
        {
        }
    }

    private void DeleteStore()
    {
        try
        {
            if (File.Exists(_storePath)) File.Delete(_storePath);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(_source.Handle);
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}

/// <summary>
/// Компактное окно истории буфера у курсора: поиск, список, закрепление, удаление, очистка.
/// Щелчок / Enter — положить в буфер и закрыть (вставляете сами, Ctrl+V). Esc или щелчок мимо — закрыть.
/// </summary>
public sealed class ClipboardHistoryWindow : Window
{
    private static readonly WpfColor Accent = WpfColor.FromRgb(0xE1, 0x1D, 0x2E);

    private readonly ClipboardHistoryService _service;
    private readonly WpfTextBox _search = new();
    private readonly TextBlock _placeholder = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll = new();
    private readonly TextBlock _status = new();
    private readonly List<(ClipItem Item, Border Row)> _rows = new();
    private int _selected;
    private bool _closingForGood;

    public ClipboardHistoryWindow(ClipboardHistoryService service)
    {
        _service = service;
        Title = "WideS — буфер обмена";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 380;
        Height = 460;

        var card = new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };
        // 2.3.2: полупрозрачное «стекло» вместо плотной плашки: сквозь окно виден фон.
        card.Background = new LinearGradientBrush(WpfColor.FromArgb(0xC8, 0x1E, 0x1E, 0x21), WpfColor.FromArgb(0xB4, 0x12, 0x12, 0x14), 90);
        card.BorderBrush = new LinearGradientBrush(WpfColor.FromArgb(0x90, 0xE1, 0x1D, 0x2E), WpfColor.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 60);
        if (!PerformanceProfile.ReducedEffects)
        {
            card.Effect = new DropShadowEffect { Color = Accent, BlurRadius = 24, ShadowDepth = 0, Opacity = 0.3 };
        }

        var layout = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 8) };
        var icon = UiIconFactory.Create("clipboard", 16, "AccentBrush");
        icon.Margin = new Thickness(0, 0, 8, 0);
        header.Children.Add(icon);
        var title = new TextBlock { Text = "Буфер обмена", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var close = SmallButton("close", "Закрыть (Esc)", HideWindow);
        DockPanel.SetDock(close, Dock.Right);
        var clear = SmallButton("delete", "Очистить всё, кроме закреплённого", () => { _service.ClearUnpinned(); Refresh(); });
        DockPanel.SetDock(clear, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(clear);
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var field = new Grid { Height = 32, Margin = new Thickness(0, 0, 0, 8) };
        _search.SetResourceReference(StyleProperty, "SearchTextBox");
        System.Windows.Automation.AutomationProperties.SetName(_search, "Поиск в буфере обмена");
        field.Children.Add(_search);
        _placeholder.Text = "Поиск…";
        _placeholder.Margin = new Thickness(12, 0, 0, 0);
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.IsHitTestVisible = false;
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        field.Children.Add(_placeholder);
        DockPanel.SetDock(field, Dock.Top);
        layout.Children.Add(field);

        _status.FontSize = 11;
        _status.Margin = new Thickness(2, 6, 0, 0);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        DockPanel.SetDock(_status, Dock.Bottom);
        layout.Children.Add(_status);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.Content = _list;
        layout.Children.Add(_scroll);
        card.Child = layout;
        Content = card;

        _search.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _selected = 0;
            Refresh();
        };
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (!_closingForGood) HideWindow(); };
        Closing += (_, _) => _closingForGood = true;
        _service.Changed += () => { if (IsVisible) Refresh(); };
    }

    public void ShowAtCursor()
    {
        _search.Text = "";
        _selected = 0;
        Refresh();
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (GetCursorPos(out var cursor))
        {
            var monitor = MonitorFromPoint(cursor, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                SetWindowPos(handle, IntPtr.Zero, cursor.X, cursor.Y, 0, 0, 0x0001 | 0x0004 | 0x0010);
                if (GetWindowRect(handle, out var rect))
                {
                    var w = rect.Right - rect.Left;
                    var h = rect.Bottom - rect.Top;
                    var work = info.Work;
                    var left = Math.Clamp(cursor.X - w / 2, work.Left, Math.Max(work.Left, work.Right - w));
                    var top = Math.Clamp(cursor.Y - 40, work.Top, Math.Max(work.Top, work.Bottom - h));
                    SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0, 0x0001 | 0x0004 | 0x0010);
                }
            }
        }

        Show();
        var foreground = GetForegroundWindow();
        var foreignThread = GetWindowThreadProcessId(foreground, out _);
        var own = GetCurrentThreadId();
        var attached = foreignThread != 0 && foreignThread != own && AttachThreadInput(own, foreignThread, true);
        SetForegroundWindow(handle);
        if (attached) AttachThreadInput(own, foreignThread, false);
        Activate();
        Keyboard.Focus(_search);
    }

    public void HideWindow()
    {
        if (IsVisible) Hide();
    }

    private void Refresh()
    {
        _list.Children.Clear();
        _rows.Clear();
        var query = _search.Text.Trim();
        var items = _service.Items
            .Where(i => query.Length == 0 || i.Preview.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Pinned)
            .ToList();
        foreach (var item in items)
        {
            var row = BuildRow(item);
            _rows.Add((item, row));
            _list.Children.Add(row);
        }

        if (items.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = _service.Items.Count == 0 ? "Пока пусто. Скопируйте что-нибудь — появится здесь." : "Ничего не найдено",
                Margin = new Thickness(6, 16, 6, 0),
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
            _list.Children.Add(empty);
        }

        _selected = Math.Clamp(_selected, 0, Math.Max(0, _rows.Count - 1));
        Highlight();
        _status.Text = $"Записей: {_service.Items.Count} · Enter — в буфер · Ctrl+P — закрепить · Del — удалить";
    }

    private Border BuildRow(ClipItem item)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement lead;
        if (item.Kind == ClipKind.Image && item.Image is not null)
        {
            lead = new Border
            {
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 10, 0),
                Child = new System.Windows.Controls.Image { Source = item.Image, Height = 40, MaxWidth = 72, Stretch = Stretch.Uniform }
            };
        }
        else
        {
            lead = UiIconFactory.Create(item.Kind == ClipKind.Files ? "folder" : "file-text", 14, "MutedBrush");
            lead.Margin = new Thickness(2, 2, 10, 0);
            lead.VerticalAlignment = VerticalAlignment.Top;
        }

        grid.Children.Add(lead);
        var texts = new StackPanel();
        var preview = new TextBlock
        {
            Text = item.Preview.Replace("\r", "").Replace('\n', ' ').Replace('\t', ' ').Trim(),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 36,
            FontSize = 12.5
        };
        preview.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        texts.Children.Add(preview);
        var meta = new TextBlock { Text = Ago(item.At) + (item.Pinned ? " · закреплено" : ""), FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        texts.Children.Add(meta);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var pin = SmallButton("pin", item.Pinned ? "Открепить" : "Закрепить", () => { _service.TogglePin(item); Refresh(); });
        if (item.Pinned) pin.SetResourceReference(ForegroundProperty, "AccentBrush");
        actions.Children.Add(pin);
        actions.Children.Add(SmallButton("close", "Удалить из истории", () => { _service.Remove(item); Refresh(); }));
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(8, 6, 4, 6),
            Margin = new Thickness(0, 0, 0, 2),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderBrush = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = item.Kind == ClipKind.Text && item.Text.Length > 60 ? (item.Text.Length > 1500 ? item.Text[..1500] + "…" : item.Text) : null
        };
        row.MouseEnter += (_, _) =>
        {
            var index = _rows.FindIndex(r => r.Row == row);
            if (index >= 0) { _selected = index; Highlight(); }
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<WpfButton>(d) is not null) return;
            Pick(item);
        };
        return row;
    }

    private void Highlight()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i].Row;
            if (i == _selected)
            {
                row.Background = new SolidColorBrush(WpfColor.FromArgb(0x48, 0xE1, 0x1D, 0x2E));
                row.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0xB0, 0xE1, 0x1D, 0x2E));
                row.BringIntoView();
            }
            else
            {
                row.Background = System.Windows.Media.Brushes.Transparent;
                row.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }
    }

    private void Pick(ClipItem item)
    {
        if (_service.CopyToClipboard(item))
        {
            HideWindow();
        }
        else
        {
            _status.Text = "Буфер занят другой программой — попробуйте ещё раз";
        }
    }

    private void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape:
                if (_search.Text.Length > 0) _search.Text = "";
                else HideWindow();
                e.Handled = true;
                break;
            case Key.Down:
                if (_rows.Count > 0) { _selected = (_selected + 1) % _rows.Count; Highlight(); }
                e.Handled = true;
                break;
            case Key.Up:
                if (_rows.Count > 0) { _selected = (_selected - 1 + _rows.Count) % _rows.Count; Highlight(); }
                e.Handled = true;
                break;
            case Key.Enter:
                if (_selected < _rows.Count) Pick(_rows[_selected].Item);
                e.Handled = true;
                break;
            case Key.Delete when _search.Text.Length == 0 || ctrl:
                if (_selected < _rows.Count) { _service.Remove(_rows[_selected].Item); Refresh(); }
                e.Handled = true;
                break;
            case Key.P when ctrl:
                if (_selected < _rows.Count) { _service.TogglePin(_rows[_selected].Item); Refresh(); }
                e.Handled = true;
                break;
        }
    }

    private static string Ago(DateTime at)
    {
        var span = DateTime.Now - at;
        if (span.TotalMinutes < 1) return "только что";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} мин назад";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} ч назад";
        return at.ToString("dd.MM HH:mm");
    }

    private WpfButton SmallButton(string iconName, string tooltip, Action action)
    {
        var button = new WpfButton
        {
            Content = UiIconFactory.CreateInherit(iconName, 14),
            Width = 26,
            Height = 26,
            MinWidth = 26,
            Padding = new Thickness(0),
            ToolTip = tooltip,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false
        };
        button.SetResourceReference(StyleProperty, "IconButton");
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => action();
        return button;
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
