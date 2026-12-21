using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;

namespace DevCockpit;

/// <summary>
/// Настройки 2.1: две панели (категории слева, параметры справа), каждая строка — «название + пояснение | элемент».
/// Переключатели и списки сохраняются сразу (автосохранение), поля — при выходе из поля.
/// Отдельные кнопки «Сохранить» остались только там, где нужно подтверждение (пароль, токен).
/// </summary>
public partial class MainWindow
{
    private string _settingsCategory = "appearance";

    private static readonly (string Key, string Title, string Icon, string Hint)[] SettingsCategories =
    [
        ("appearance", "Оформление", "layout", "Боковая панель, режим и производительность"),
        ("sections", "Разделы", "layers", "Чаты, музыка, TikTok, манга; сайт манги"),
        ("dock", "Dock и скриншот", "dock", "Круговое меню у курсора, скриншот с пометками"),
        ("notifications", "Уведомления", "bell", "Напоминания и мессенджеры"),
        ("hotkeys", "Горячие клавиши", "keyboard", "Все сочетания WideS"),
        ("startup", "Запуск", "power", "Автозапуск вместе с Windows"),
        ("account", "Вход и пароль", "lock", "Имя, пароль входа WideS"),
        ("anydesk", "AnyDesk", "nav-connections", "Путь к программе"),
        ("telegram", "Telegram", "send", "Импорт задач"),
        ("data", "Данные", "database", "Папка данных и экспорт")
    ];

    private void ShowSettings()
    {
        EnterView("settings");
        SetTitle("Настройки", "Изменения сохраняются автоматически");
        UseFixedContentLayout();

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ----- Категории -----
        var nav = new StackPanel();
        foreach (var category in SettingsCategories)
        {
            var active = category.Key == _settingsCategory;
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var glyph = UiIconFactory.CreateInherit(category.Icon, 16);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            if (active) glyph.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush");
            content.Children.Add(glyph);
            var label = new TextBlock { Text = category.Title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
            var button = new WpfButton
            {
                Content = content,
                Style = RequireStyle(active ? "NavButtonActive" : "NavButton"),
                Margin = new Thickness(0, 0, 0, 2),
                ToolTip = category.Hint
            };
            System.Windows.Automation.AutomationProperties.SetName(button, category.Title);
            var key = category.Key;
            button.Click += (_, _) =>
            {
                _settingsCategory = key;
                ShowSettings();
            };
            nav.Children.Add(button);
        }

        var version = MetaText($"WideS {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}");
        version.Margin = new Thickness(12, 16, 0, 0);
        nav.Children.Add(version);
        root.Children.Add(nav);

        // ----- Параметры -----
        var current = SettingsCategories.First(c => c.Key == _settingsCategory);
        var page = new StackPanel { MaxWidth = 760, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        var head = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        head.Children.Add(IconTile(current.Icon, 40, "AccentSoftBgBrush", "AccentBrush"));
        var headText = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(new TextBlock { Text = current.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, FontFamily = (System.Windows.Media.FontFamily)FindResource("DisplayFont") });
        var hint = new TextBlock { Text = current.Hint, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        headText.Children.Add(hint);
        head.Children.Add(headText);
        page.Children.Add(head);

        foreach (var block in BuildSettingsCategory(_settingsCategory))
        {
            page.Children.Add(block);
        }

        var scroll = new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(scroll, 2);
        root.Children.Add(scroll);
        ContentHost.Content = root;
    }

    /// <summary>Строка параметра: слева название и пояснение, справа элемент управления.</summary>
    private FrameworkElement SettingRow(string title, string? description, UIElement? control, bool stacked = false)
    {
        var grid = new Grid { Margin = new Thickness(12, 10, 12, 10), MinHeight = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(description))
        {
            var desc = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            texts.Children.Add(desc);
        }

        grid.Children.Add(texts);
        if (control is FrameworkElement fe)
        {
            if (stacked)
            {
                Grid.SetColumnSpan(texts, 2);
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                fe.Margin = new Thickness(0, 10, 0, 0);
                Grid.SetRow(fe, 1);
                Grid.SetColumnSpan(fe, 2);
            }
            else
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(fe, 1);
            }

            grid.Children.Add(fe);
        }

        return grid;
    }

    private WpfCheckBox SettingSwitch(bool value, Action<bool> changed, string automationName)
    {
        var box = new WpfCheckBox { IsChecked = value };
        System.Windows.Automation.AutomationProperties.SetName(box, automationName);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    private System.Windows.Controls.ComboBox SettingCombo(IEnumerable<(string Label, string Value)> options, string current, Action<string> changed, double width = 280)
    {
        var combo = UiHelpers.CreateToolbarComboBox(width);
        combo.Width = width;
        foreach (var option in options) combo.Items.Add(new SelectOption(option.Label, option.Value));
        combo.SelectedItem = combo.Items.OfType<SelectOption>().FirstOrDefault(x => x.Value == current) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is SelectOption option) changed(option.Value);
        };
        return combo;
    }

    private void SaveSettingsQuietly(string what)
    {
        _settingsStore.Save(_settings);
        AddLog("OK", $"Сохранено: {what}.");
    }

    private FrameworkElement SettingsGroup(string? title, params UIElement?[] rows)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 8) };
            header.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            stack.Children.Add(header);
        }

        stack.Children.Add(GroupPanel(rows.Where(r => r is not null).Cast<UIElement>(), 12));
        return stack;
    }

    private IEnumerable<UIElement> BuildSettingsCategory(string key)
    {
        switch (key)
        {
            case "appearance":
            {
                void ApplyAppearance(string what)
                {
                    _settings.AccentTheme = ThemeService.NormalizePresetId(_settings.AccentTheme);
                    _settingsStore.Save(_settings);
                    PerformanceProfile.Apply(_settings.PerformanceMode);
                    _dockWindow?.ApplyPerformanceProfile();
                    ApplyTheme(_settings.AccentTheme);
                    UpdateResponsiveSidebar();
                    _ = UpdateNowPlaying();
                    AddLog("OK", $"Сохранено: {what}.");
                }

                var modeHint = WorkModeService.DescribeEffects(_settings.WorkMode);
                var perfValue = PerformanceProfile.Normalize(_settings.PerformanceMode);
                yield return SettingsGroup(null,
                    SettingRow("Тема оформления («Живое стекло»)", "Рабочий строгий графит, рубиновое стекло или тёплый ночной неон",
                        SettingCombo(ThemeService.Presets.Select(p => (p.DisplayName, p.Id)), ThemeService.NormalizePresetId(_settings.AccentTheme),
                            v => { _settings.AccentTheme = v; ApplyAppearance("тема оформления"); ShowSettings(); })),
                    SettingRow("Dynamic Island сверху экрана", "Стеклянная пилюля поверх окон: мини-плеер YouTube Music, быстрый таймер и уведомления буфера обмена",
                        SettingSwitch(_settings.DynamicIslandEnabled, v => { _settings.DynamicIslandEnabled = v; SaveSettingsQuietly("Dynamic Island"); ApplyDynamicIslandSetting(); }, "Dynamic Island")),
                    SettingRow("Компактная боковая панель", "Только иконки; подписи — во всплывающих подсказках",
                        SettingSwitch(_settings.CompactSidebar, v => { _settings.CompactSidebar = v; ApplyAppearance("боковая панель"); }, "Компактная боковая панель")));
                yield return SettingsGroup("Работа",
                    SettingRow("Режим интерфейса", modeHint,
                        SettingCombo(WorkModeService.ModeOptions().Select(o => (o.Label, o.Value)), _settings.WorkMode,
                            v => { _settings.WorkMode = v; ApplyAppearance("режим интерфейса"); ShowSettings(); })),
                    SettingRow("Производительность", PerformanceProfile.Describe(perfValue),
                        SettingCombo(PerformanceProfile.ModeOptions().Select(o => (o.Label, o.Value)), perfValue,
                            v => { _settings.PerformanceMode = v; ApplyAppearance("производительность"); ShowSettings(); })));
                break;
            }

            case "sections":
            {
                FrameworkElement SectionRow(string key, string title, string hint) =>
                    SettingRow(title, hint, SettingSwitch(SectionEnabled(key), v => SetSectionEnabled(key, v), title));

                yield return SettingsGroup("Показывать разделы",
                    SectionRow("media", "Медиа и хотелки", "Личная визуальная полка игр, фильмов, манги и гаджетов"),
                    SectionRow("whatsapp", "WhatsApp", "Вкладка в «Мессенджерах» и иконка в Dock. Выключенный не загружается, его счётчик и уведомления пропадают"),
                    SectionRow("telegram", "Telegram", "Вкладка в «Мессенджерах» и иконка в Dock. Выключены оба — раздел «Мессенджеры» скрыт"),
                    SectionRow("music", "Музыка", "YouTube Music. Мини-плеер для музыки из других программ остаётся"),
                    SectionRow("tiktok", "TikTok", "Раздел и его браузер"),
                    SectionRow("manga", "Манга", "Раздел и его браузер"));

                var site = new WpfTextBox { Text = MangaHomeUri().AbsoluteUri, MinWidth = 320 };
                void ApplySite()
                {
                    SetMangaSite(site.Text);
                    site.Text = MangaHomeUri().AbsoluteUri;
                }

                site.LostFocus += (_, _) => ApplySite();
                site.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplySite(); };
                var reset = SecondaryAction("MangaLib", "reload", () => { site.Text = DefaultMangaUrl; ApplySite(); });
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.Children.Add(site);
                reset.Margin = new Thickness(8, 0, 0, 0);
                reset.ToolTip = "Вернуть MangaLib";
                Grid.SetColumn(reset, 1);
                line.Children.Add(reset);
                yield return SettingsGroup("Манга",
                    SettingRow("Сайт", "Любой сайт с мангой или манхвой: откроется во встроенном браузере, вход сохраняется. " +
                                       "Ссылки на другие сайты открываются в обычном браузере. Последняя страница запоминается; " +
                                       "A/D листают главы, если в адресе читалки есть /read/", line, stacked: true));
                break;
            }

            case "dock":
                yield return SettingsGroup(null,
                    DockTriggerRow(),
                    SettingRow("Вид Dock", $"Колесо из долек у курсора или панель внизу экрана, как раньше. Дополнительно — {AppHotkeys.Text("global.dock")} (меняется в «Горячих клавишах»)",
                        SettingCombo([("Круговое меню", "Radial"), ("Панель внизу", "Bar")], UseRadialDock ? "Radial" : "Bar",
                            v => { _settings.DockStyle = v; SaveSettingsQuietly("вид Dock"); _radialMenu?.HideMenu(); _dockWindow?.HideDock(); ShowSettings(); })),
                    UseRadialDock ? null : SettingRow("Положение панели", "Где появляется панель",
                        SettingCombo([("По центру внизу экрана", "Center"), ("Над треем, справа", "Tray")], _settings.DockPosition,
                            v => { _settings.DockPosition = v; SaveSettingsQuietly("положение Dock"); })),
                    UseRadialDock ? null : SettingRow("Автоскрытие", "Прятать панель, когда фокус уходит в другое окно",
                        SettingSwitch(_settings.DockAutoHide, v => { _settings.DockAutoHide = v; SaveSettingsQuietly("автоскрытие Dock"); }, "Автоскрытие Dock")));
                yield return SettingsGroup("Колесо",
                    SettingRow("Дольки", "Подключения, проекты, музыка, WhatsApp, Telegram, буфер обмена, скриншот; дальше — «Ещё» или колесо мыши: задача, заметка, манга. Выключенные в «Разделах» не показываются", null),
                    SettingRow("Подключения", "Наведите — вокруг раскроется внешнее кольцо: избранные и частые первыми, 1–8 — по номеру, колесо мыши — страницы, печатайте — поиск, правый щелчок — пароль", null),
                    SettingRow("Музыка", "Щелчок — раздел, правый щелчок — играть / пауза", null));
                yield return SettingsGroup("Буфер обмена",
                    SettingRow("История буфера", "Последние 30 записей: текст, файлы, картинки. Пароли из WideS не запоминаются",
                        SettingSwitch(_settings.ClipboardHistoryEnabled, SetClipboardHistoryEnabled, "История буфера обмена")),
                    _settings.ClipboardHistoryEnabled
                        ? SettingRow("Помнить после перезапуска", "Текст и файлы сохраняются зашифрованными (только для вашей учётной записи Windows). Выключите — файл удалится",
                            SettingSwitch(_settings.ClipboardHistorySave, SetClipboardHistorySave, "Сохранять историю буфера"))
                        : null);
                yield return SettingsGroup("Скриншот",
                    SettingRow("Снять область", "Выделите область → стрелка, рамка, карандаш, маркер, текст, пиксели, номера шагов. Enter — в буфер, Ctrl+S — в файл, булавка — поверх окон",
                        HotkeyChip(AppHotkeys.Text("global.screenshot").Replace("+", " "))),
                    SettingRow("Папка для сохранения", ScreenshotFolder(), SecondaryAction("Открыть", "folder-open", () =>
                    {
                        try
                        {
                            Directory.CreateDirectory(ScreenshotFolder());
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = ScreenshotFolder(), UseShellExecute = true });
                        }
                        catch
                        {
                        }
                    })));
                break;

            case "notifications":
                yield return SettingsGroup(null,
                    SettingRow("Напоминания задач", "Уведомления Windows в срок задачи",
                        SettingSwitch(_settings.ToastNotificationsEnabled, v => { _settings.ToastNotificationsEnabled = v; SaveSettingsQuietly("напоминания"); }, "Напоминания задач")),
                    SettingRow("Новые сообщения", "WhatsApp и Telegram — только когда мессенджер не на экране",
                        SettingSwitch(_settings.MessengerNotifications, v => { _settings.MessengerNotifications = v; SaveSettingsQuietly("уведомления мессенджеров"); }, "Уведомления о сообщениях")),
                    SettingRow("Фоновая загрузка мессенджеров", "Нужна для счётчиков непрочитанного в боковой панели, панели задач и трее",
                        SettingSwitch(_settings.PreloadMessengers, v =>
                        {
                            _settings.PreloadMessengers = v;
                            SaveSettingsQuietly("фоновая загрузка мессенджеров");
                            if (v) ScheduleMessengerPreload();
                        }, "Фоновая загрузка мессенджеров")));
                yield return SettingsGroup("Мессенджеры в узком окне",
                    SettingRow("Режим как на телефоне", "Выключено: список чатов всегда сбоку, чат рядом. Включено: либо список, либо чат на всю ширину",
                        SettingSwitch(_settings.MessengerPhoneLayout, v =>
                        {
                            _settings.MessengerPhoneLayout = v;
                            SaveSettingsQuietly("компактный режим мессенджеров");
                            _messengerWebApps?.SetCompactMode(_settings.MessengerPhoneLayout, _settings.MessengerCompactWidth);
                        }, "Режим как на телефоне")),
                    SettingRow("Включать, когда ширина чата меньше", "Ширина области мессенджера без боковой панели WideS",
                        SettingCombo(
                            [("800 px", "800"), ("900 px", "900"), ("1000 px", "1000"), ("1100 px", "1100"), ("1200 px", "1200"), ("1400 px", "1400"), ("Всегда", "10000")],
                            _settings.MessengerCompactWidth.ToString(),
                            v =>
                            {
                                if (!int.TryParse(v, out var width)) return;
                                _settings.MessengerCompactWidth = width;
                                SaveSettingsQuietly("порог компактного режима");
                                _messengerWebApps?.SetCompactMode(_settings.MessengerPhoneLayout, _settings.MessengerCompactWidth);
                            }, 160)));
                break;

            case "hotkeys":
                foreach (var block in BuildHotkeySettings()) yield return block;
                break;

            case "hotkeys-legacy":
                yield return SettingsGroup("Везде",
                    SettingRow("Floating Dock", "Поиск и подключение к серверу", HotkeyChip("Ctrl Alt Space")),
                    SettingRow("Новая заметка", null, HotkeyChip("Alt F1")),
                    SettingRow("Новая задача", null, HotkeyChip("Alt F2")),
                    SettingRow("Сервер по своей клавише", "Назначается в «Подключениях»: ⋮ → «Горячая клавиша…»", null));
                yield return SettingsGroup("В окне WideS",
                    SettingRow("Поиск", "Проекты, заметки, серверы, задачи", HotkeyChip("Ctrl K")),
                    SettingRow("Разделы", "Номер — в подсказке пункта боковой панели", HotkeyChip("Ctrl 1…9")),
                    SettingRow("Назад / вперёд", null, HotkeyChip("Alt ← →")),
                    SettingRow("Мессенджеры", "Переключить · WhatsApp · Telegram", HotkeyChip("Ctrl Tab  ·  Alt 1  ·  Alt 2")),
                    SettingRow("Режим чтения манги", null, HotkeyChip("F11")));
                break;

            case "startup":
                yield return SettingsGroup(null,
                    SettingRow("Запускать с Windows", "WideS стартует свёрнутым в трей",
                        SettingSwitch(_settings.RunAtStartup || StartupService.IsRunAtStartup(), v =>
                        {
                            _settings.RunAtStartup = v;
                            StartupService.SetRunAtStartup(v, Environment.ProcessPath ?? "");
                            SaveSettingsQuietly("автозапуск");
                        }, "Запускать с Windows")));
                break;

            case "account":
            {
                var userName = new WpfTextBox { Text = _settings.UserName, Width = 280 };
                userName.LostFocus += (_, _) =>
                {
                    var value = string.IsNullOrWhiteSpace(userName.Text) ? "Олег" : userName.Text.Trim();
                    if (value == _settings.UserName) return;
                    _settings.UserName = value;
                    SaveSettingsQuietly("имя");
                };
                var password = new PasswordBox { Width = 280 };
                var confirm = new PasswordBox { Width = 280 };
                var passwordPanel = VStack(6, MetaText("Новый пароль"), password, MetaText("Повторите пароль"), confirm,
                    PrimaryAction("Сменить пароль", "key", () =>
                    {
                        if (string.IsNullOrEmpty(password.Password))
                        {
                            WpfMessageBox.Show(this, "Введите новый пароль.", "WideS");
                            return;
                        }

                        if (password.Password != confirm.Password)
                        {
                            WpfMessageBox.Show(this, "Пароли не совпадают.", "WideS");
                            return;
                        }

                        SecretService.SetLoginPassword(_settings, password.Password);
                        password.Clear();
                        confirm.Clear();
                        SaveSettingsQuietly("пароль входа");
                    }));
                ((FrameworkElement)passwordPanel.Children[^1]).HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                yield return SettingsGroup(null,
                    SettingRow("Имя для приветствия", "Показывается на экране входа", userName),
                    SettingRow("Вход по паролю", "Выключите, если компьютер только ваш",
                        SettingSwitch(!_settings.DisableLogin, v => { _settings.DisableLogin = !v; SaveSettingsQuietly("вход по паролю"); }, "Вход по паролю")));
                yield return SettingsGroup("Смена пароля", SettingRow("Новый пароль", "Пароль хранится зашифрованным (DPAPI Windows)", passwordPanel));
                break;
            }

            case "anydesk":
            {
                var path = new WpfTextBox { Text = _settings.AnyDeskPath, MinWidth = 320 };
                path.LostFocus += (_, _) =>
                {
                    if (path.Text.Trim() == _settings.AnyDeskPath) return;
                    _settings.AnyDeskPath = path.Text.Trim();
                    SaveSettingsQuietly("путь AnyDesk");
                };
                var browse = SecondaryAction("Выбрать…", "folder-open", () =>
                {
                    using var dialog = new Forms.OpenFileDialog { Filter = "AnyDesk.exe|AnyDesk.exe|Все файлы|*.*" };
                    if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                    path.Text = dialog.FileName;
                    _settings.AnyDeskPath = dialog.FileName;
                    SaveSettingsQuietly("путь AnyDesk");
                });
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.Children.Add(path);
                browse.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(browse, 1);
                line.Children.Add(browse);
                var exists = !string.IsNullOrWhiteSpace(_settings.AnyDeskPath) && File.Exists(_settings.AnyDeskPath);
                yield return SettingsGroup(null,
                    SettingRow("AnyDesk.exe", exists ? "Файл найден" : "Файл не найден — укажите путь, чтобы подключаться в один клик", line, stacked: true));
                break;
            }

            case "telegram":
                foreach (var block in BuildTelegramSettings()) yield return block;
                break;

            case "data":
                yield return SettingsGroup(null,
                    SettingRow("Папка данных", AppPaths.DataDirectory,
                        SecondaryAction("Открыть", "folder-open", () => ShellHelper.OpenPath(AppPaths.DataDirectory))),
                    SettingRow("Резервная копия", "Подключения, заметки, задачи и настройки в один ZIP. Пароли остаются зашифрованными.",
                        SecondaryAction("Экспорт ZIP", "download", ExportData)));
                break;
        }
    }

    private Border HotkeyChip(string keys)
    {
        var text = new TextBlock { Text = keys, FontSize = 11.5, FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont") };
        text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var border = new Border { Style = RequireStyle("KeyHint"), Child = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0) };
        return border;
    }

    private IEnumerable<UIElement> BuildTelegramSettings()
    {
        var pathBox = new WpfTextBox { Text = _settings.TelegramDesktopExportPath, MinWidth = 320 };
        var token = new PasswordBox { Width = 320 };
        if (!string.IsNullOrWhiteSpace(SecretService.Unprotect(_settings.TelegramBotTokenEncrypted)))
        {
            token.Password = "********";
        }

        void SaveTelegram(string what)
        {
            _settings.TelegramDesktopExportPath = pathBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(token.Password) && token.Password != "********")
            {
                _settings.TelegramBotTokenEncrypted = SecretService.Protect(token.Password.Trim());
            }

            _settingsStore.Save(_settings);
            RestartTelegramPolling();
            AddLog("OK", $"Сохранено: {what}.");
        }

        pathBox.LostFocus += (_, _) =>
        {
            if (pathBox.Text.Trim() != _settings.TelegramDesktopExportPath) SaveTelegram("файл экспорта Telegram");
        };

        var desktop = !_settings.TelegramSource.Equals("BotApi", StringComparison.OrdinalIgnoreCase);
        yield return SettingsGroup(null,
            SettingRow("Следить за источником", "Импортировать задачи со статусом «В работе»; дубли не создаются",
                SettingSwitch(_settings.TelegramEnabled, v => { _settings.TelegramEnabled = v; SaveTelegram("импорт Telegram"); }, "Импорт задач из Telegram")),
            SettingRow("Источник", desktop ? "Экспорт Telegram Desktop — без токена" : "Telegram Bot API — нужен токен BotFather",
                Segmented(
                [
                    new SegmentItem("Экспорт Desktop", desktop, () => { _settings.TelegramSource = "DesktopExport"; SaveTelegram("источник Telegram"); ShowSettings(); }),
                    new SegmentItem("Bot API", !desktop, () => { _settings.TelegramSource = "BotApi"; SaveTelegram("источник Telegram"); ShowSettings(); })
                ], "Источник задач")));

        if (desktop)
        {
            var browse = SecondaryAction("Выбрать…", "folder-open", () =>
            {
                using var dialog = new Forms.OpenFileDialog
                {
                    Filter = "Экспорт Telegram (result.json)|result.json|JSON-файлы|*.json",
                    CheckFileExists = true
                };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                pathBox.Text = dialog.FileName;
                SaveTelegram("файл экспорта Telegram");
            });
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(pathBox);
            browse.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(browse, 1);
            line.Children.Add(browse);
            yield return SettingsGroup("Экспорт Telegram Desktop",
                SettingRow("Файл result.json", "Telegram Desktop → Настройки → Продвинутые → Экспорт данных. Папку tdata WideS не читает.", line, stacked: true),
                SettingRow("Импорт сейчас", "Проверить файл и добавить новые задачи",
                    SecondaryAction("Импортировать", "download", async () =>
                    {
                        SaveTelegram("настройки Telegram");
                        await PollTelegramTasksAsync(force: true, showSummary: true);
                    })));
        }
        else
        {
            yield return SettingsGroup("Telegram Bot API",
                SettingRow("Bot Token", $"От BotFather · ожидаемый Bot ID: {_settings.TelegramBotId}", token),
                SettingRow("Проверка", "Сохранить токен и запросить задачи",
                    SecondaryAction("Проверить Bot API", "activity", async () =>
                    {
                        SaveTelegram("токен Telegram");
                        await PollTelegramTasksAsync(force: true, showSummary: true);
                    })));
        }
    }
}
