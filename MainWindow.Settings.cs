using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;

namespace DevCockpit;

public partial class MainWindow
{
    private void ShowSettings()
    {
        EnterView("settings");
        SetTitle("Настройки", "Вид, горячие клавиши, уведомления и вход");

        var panel = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Left };

        var accountCard = Card("WideS");
        accountCard.Width = 720;
        var account = BaseCardStack("WideS");
        account.Children.Add(Muted("Имя для приветствия"));
        var userName = new WpfTextBox { Text = _settings.UserName, Margin = new Thickness(0, 8, 0, 12), MinWidth = 520 };
        account.Children.Add(userName);
        account.Children.Add(Muted("Новый пароль входа. Оставьте пустым, если пароль менять не нужно."));
        var loginPassword = new PasswordBox
        {
            Margin = new Thickness(0, 8, 0, 8),
            MinWidth = 520,
            Padding = new Thickness(10),
            Background = (WpfBrush)FindResource("PanelBrush"),
            Foreground = (WpfBrush)FindResource("TextBrush")
        };
        account.Children.Add(loginPassword);
        account.Children.Add(Muted("Подтвердите новый пароль"));
        var confirmPassword = new PasswordBox
        {
            Margin = new Thickness(0, 8, 0, 8),
            MinWidth = 520,
            Padding = new Thickness(10),
            Background = (WpfBrush)FindResource("PanelBrush"),
            Foreground = (WpfBrush)FindResource("TextBrush")
        };
        account.Children.Add(confirmPassword);
        var disableLogin = new System.Windows.Controls.CheckBox
        {
            Content = "Отключить авторизацию",
            IsChecked = _settings.DisableLogin,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            Margin = new Thickness(0, 4, 0, 12)
        };
        account.Children.Add(disableLogin);
        account.Children.Add(ActionButton("Сохранить вход", () =>
        {
            _settings.UserName = string.IsNullOrWhiteSpace(userName.Text) ? "Олег" : userName.Text.Trim();
            _settings.DisableLogin = disableLogin.IsChecked == true;
            if (!string.IsNullOrEmpty(loginPassword.Password))
            {
                if (loginPassword.Password != confirmPassword.Password)
                {
                    WpfMessageBox.Show(this, "Пароли не совпадают.", "WideS");
                    return;
                }

                SecretService.SetLoginPassword(_settings, loginPassword.Password);
                loginPassword.Clear();
                confirmPassword.Clear();
            }
            _settingsStore.Save(_settings);
            AddLog("OK", "Настройки входа сохранены.");
            ShowProjects();
        }));
        accountCard.Child = account;
        panel.Children.Add(accountCard);

        var card = Card("AnyDesk");
        card.Width = 720;
        var stack = BaseCardStack("AnyDesk");
        stack.Children.Add(Muted("Путь к AnyDesk.exe"));
        var path = new WpfTextBox { Text = _settings.AnyDeskPath, Margin = new Thickness(0, 8, 0, 8), MinWidth = 520 };
        stack.Children.Add(path);
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Выбрать", () =>
        {
            using var dialog = new System.Windows.Forms.OpenFileDialog { Filter = "AnyDesk.exe|AnyDesk.exe|Все файлы|*.*" };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) path.Text = dialog.FileName;
        }, false));
        buttons.Children.Add(ActionButton("Сохранить", () =>
        {
            _settings.AnyDeskPath = path.Text.Trim();
            _settingsStore.Save(_settings);
            AddLog("OK", "Настройки сохранены.");
        }));
        stack.Children.Add(buttons);
        stack.Children.Add(Muted($"Данные хранятся здесь: {AppPaths.DataDirectory}"));
        card.Child = stack;
        panel.Children.Add(card);

        var hotkeys = Card("Горячие клавиши");
        hotkeys.Width = 720;
        var hotkeysStack = BaseCardStack("Горячие клавиши");
        hotkeysStack.Children.Add(Text(
            "Ctrl+K — поиск и быстрое подключение к серверу (ввести имя → Enter)\n" +
            "Ctrl+Alt+Space — Floating Dock: сразу можно печатать имя сервера\n" +
            "Alt+F1 — новая заметка · Alt+F2 — новая задача\n" +
            "Ctrl+1…9 — разделы боковой панели\n" +
            "В мессенджерах: Ctrl+Tab — переключить, Alt+1 — WhatsApp, Alt+2 — Telegram",
            13, (WpfBrush)FindResource("MutedBrush"), new Thickness()));
        hotkeysStack.Children.Add(Muted("Свою клавишу для сервера можно назначить в «Подключениях»: меню ⋮ → «Назначить горячую клавишу…». Она работает глобально, даже когда WideS свёрнут."));
        hotkeys.Child = hotkeysStack;
        panel.Children.Add(hotkeys);

        var appearance = Card("Внешний вид");
        appearance.Width = 720;
        var appearanceStack = BaseCardStack("Внешний вид");
        appearanceStack.Children.Add(Muted("Оформление Raycast: тёмный фон, стекло и красные акценты."));
        var compactSidebarCheck = new System.Windows.Controls.CheckBox { Content = "Компактная боковая панель (только иконки)", IsChecked = _settings.CompactSidebar, Margin = new Thickness(0, 8, 0, 12) };
        appearanceStack.Children.Add(compactSidebarCheck);
        appearanceStack.Children.Add(Muted("Режим интерфейса"));
        var modeBox = UiHelpers.CreateToolbarComboBox(320);
        foreach (var option in WorkModeService.ModeOptions())
        {
            modeBox.Items.Add(new SelectOption(option.Label, option.Value));
        }
        modeBox.SelectedItem = modeBox.Items.OfType<SelectOption>().FirstOrDefault(x => x.Value == _settings.WorkMode) ?? modeBox.Items[0];
        appearanceStack.Children.Add(modeBox);
        var modeHint = Muted(WorkModeService.DescribeEffects(_settings.WorkMode));
        modeHint.Margin = new Thickness(0, 4, 0, 12);
        modeBox.SelectionChanged += (_, _) =>
        {
            if (modeBox.SelectedItem is SelectOption option) modeHint.Text = WorkModeService.DescribeEffects(option.Value);
        };
        appearanceStack.Children.Add(modeHint);
        appearanceStack.Children.Add(Muted("Производительность (для слабых ноутбуков и RDP)"));
        var performanceBox = UiHelpers.CreateToolbarComboBox(320);
        foreach (var option in PerformanceProfile.ModeOptions())
        {
            performanceBox.Items.Add(new SelectOption(option.Label, option.Value));
        }
        var currentPerformance = PerformanceProfile.Normalize(_settings.PerformanceMode);
        performanceBox.SelectedItem = performanceBox.Items.OfType<SelectOption>().FirstOrDefault(x => x.Value == currentPerformance) ?? performanceBox.Items[0];
        appearanceStack.Children.Add(performanceBox);
        var performanceHint = Muted(PerformanceProfile.Describe(currentPerformance));
        performanceHint.Margin = new Thickness(0, 4, 0, 12);
        performanceBox.SelectionChanged += (_, _) =>
        {
            if (performanceBox.SelectedItem is SelectOption option) performanceHint.Text = PerformanceProfile.Describe(option.Value);
        };
        appearanceStack.Children.Add(performanceHint);
        appearanceStack.Children.Add(ActionButton("Применить оформление", () =>
        {
            _settings.AccentTheme = "Raycast";
            _settings.WorkMode = (modeBox.SelectedItem as SelectOption)?.Value ?? "Work";
            _settings.CompactSidebar = compactSidebarCheck.IsChecked == true;
            _settings.PerformanceMode = (performanceBox.SelectedItem as SelectOption)?.Value ?? PerformanceProfile.Auto;
            _settingsStore.Save(_settings);
            PerformanceProfile.Apply(_settings.PerformanceMode);
            _dockWindow?.ApplyPerformanceProfile();
            ApplyTheme(_settings.AccentTheme);
            UpdateResponsiveSidebar();
            _ = UpdateNowPlaying();
            AddLog("OK", "Настройки вида сохранены.");
            RefreshCurrentView();
        }));
        appearance.Child = appearanceStack;
        panel.Children.Add(appearance);

        var dockCard = Card("Floating Dock");
        dockCard.Width = 720;
        var dockStack = BaseCardStack("Floating Dock");
        var dockHint = Muted("Ctrl+Alt+Space открывает панель: введите имя сервера и нажмите Enter. Избранные серверы — кнопками прямо на панели.");
        dockHint.Margin = new Thickness(0, 0, 0, 12);
        dockStack.Children.Add(dockHint);
        dockStack.Children.Add(Muted("Позиция"));
        var dockPos = UiHelpers.CreateToolbarComboBox(260);
        dockPos.Margin = new Thickness(0, 8, 0, 8);
        dockPos.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        dockPos.Items.Add(new SelectOption("По центру внизу экрана", "Center"));
        dockPos.Items.Add(new SelectOption("Над треем, справа", "Tray"));
        dockPos.SelectedItem = dockPos.Items.OfType<SelectOption>().FirstOrDefault(x => x.Value == _settings.DockPosition) ?? dockPos.Items[0];
        dockStack.Children.Add(dockPos);
        var dockAutoHideCheck = new System.Windows.Controls.CheckBox { Content = "Автоскрытие при потере фокуса", IsChecked = _settings.DockAutoHide, Margin = new Thickness(0, 4, 0, 8) };
        dockStack.Children.Add(dockAutoHideCheck);
        dockStack.Children.Add(ActionButton("Сохранить Dock", () =>
        {
            _settings.DockPosition = (dockPos.SelectedItem as SelectOption)?.Value ?? "Center";
            _settings.DockAutoHide = dockAutoHideCheck.IsChecked == true;
            _settingsStore.Save(_settings);
            AddLog("OK", "Настройки Dock сохранены.");
        }, false));
        dockCard.Child = dockStack;
        panel.Children.Add(dockCard);

        var startupCard = Card("Автозапуск");
        startupCard.Width = 720;
        var startupStack = BaseCardStack("Автозапуск");
        var runAtStartup = new System.Windows.Controls.CheckBox { Content = "Запускать WideS с Windows", IsChecked = _settings.RunAtStartup || StartupService.IsRunAtStartup(), Margin = new Thickness(0, 0, 0, 8) };
        startupStack.Children.Add(runAtStartup);
        startupStack.Children.Add(ActionButton("Сохранить автозапуск", () =>
        {
            _settings.RunAtStartup = runAtStartup.IsChecked == true;
            StartupService.SetRunAtStartup(_settings.RunAtStartup, Environment.ProcessPath ?? "");
            _settingsStore.Save(_settings);
            AddLog("OK", "Автозапуск обновлён.");
        }, false));
        startupCard.Child = startupStack;
        panel.Children.Add(startupCard);

        var telegramCard = Card("Telegram");
        telegramCard.Width = 720;
        var telegramStack = BaseCardStack("Telegram");
        telegramStack.Children.Add(Muted("Импорт задач со статусом «В работе». Режим экспорта Telegram Desktop работает без bot token."));
        var telegramEnabled = new System.Windows.Controls.CheckBox
        {
            Content = "Следить за обновлением источника",
            IsChecked = _settings.TelegramEnabled,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            Margin = new Thickness(0, 4, 0, 8)
        };
        telegramStack.Children.Add(telegramEnabled);

        telegramStack.Children.Add(Muted("Источник задач"));
        var telegramSource = UiHelpers.CreateToolbarComboBox(360);
        telegramSource.Items.Add(new SelectOption("Экспорт Telegram Desktop — без токена", "DesktopExport"));
        telegramSource.Items.Add(new SelectOption("Telegram Bot API", "BotApi"));
        telegramSource.SelectedItem = telegramSource.Items.OfType<SelectOption>()
            .FirstOrDefault(x => x.Value.Equals(_settings.TelegramSource, StringComparison.OrdinalIgnoreCase))
            ?? telegramSource.Items[0];
        telegramStack.Children.Add(telegramSource);
        PasswordBox telegramToken = null!;

        var desktopSection = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        desktopSection.Children.Add(Muted("Файл result.json из Telegram Desktop → Настройки → Продвинутые → Экспорт данных."));
        var telegramPath = new WpfTextBox
        {
            Text = _settings.TelegramDesktopExportPath,
            Margin = new Thickness(0, 8, 0, 8),
            MinWidth = 520
        };
        desktopSection.Children.Add(telegramPath);
        var desktopButtons = new WrapPanel();
        desktopButtons.Children.Add(ActionButton("Выбрать result.json", () =>
        {
            using var dialog = new Forms.OpenFileDialog
            {
                Filter = "Экспорт Telegram (result.json)|result.json|JSON-файлы|*.json",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() == Forms.DialogResult.OK) telegramPath.Text = dialog.FileName;
        }, false));
        desktopButtons.Children.Add(ActionButton("Проверить и импортировать", async () =>
        {
            SaveTelegramSettings();
            await PollTelegramTasksAsync(force: true, showSummary: true);
        }, false));
        desktopSection.Children.Add(desktopButtons);
        desktopSection.Children.Add(Muted("WideS не читает закрытую папку tdata. После нового экспорта обновите result.json; дубли не создаются."));
        telegramStack.Children.Add(desktopSection);

        var botSection = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        botSection.Children.Add(Muted("Bot Token от BotFather"));
        telegramToken = new PasswordBox
        {
            Margin = new Thickness(0, 8, 0, 8),
            MinWidth = 520,
            Padding = new Thickness(10),
            Background = (WpfBrush)FindResource("PanelBrush"),
            Foreground = (WpfBrush)FindResource("TextBrush")
        };
        if (!string.IsNullOrWhiteSpace(SecretService.Unprotect(_settings.TelegramBotTokenEncrypted)))
        {
            telegramToken.Password = "********";
        }
        botSection.Children.Add(telegramToken);
        botSection.Children.Add(Muted($"Ожидаемый Bot ID: {_settings.TelegramBotId}"));
        botSection.Children.Add(ActionButton("Проверить Bot API", async () =>
        {
            SaveTelegramSettings();
            await PollTelegramTasksAsync(force: true, showSummary: true);
        }, false));
        telegramStack.Children.Add(botSection);

        void SaveTelegramSettings()
        {
            _settings.TelegramEnabled = telegramEnabled.IsChecked == true;
            _settings.TelegramSource = (telegramSource.SelectedItem as SelectOption)?.Value ?? "DesktopExport";
            _settings.TelegramDesktopExportPath = telegramPath.Text.Trim();
            if (!string.IsNullOrWhiteSpace(telegramToken.Password) && telegramToken.Password != "********")
            {
                _settings.TelegramBotTokenEncrypted = SecretService.Protect(telegramToken.Password.Trim());
            }
            _settingsStore.Save(_settings);
            RestartTelegramPolling();
        }

        void UpdateTelegramSourceVisibility()
        {
            var desktop = (telegramSource.SelectedItem as SelectOption)?.Value != "BotApi";
            desktopSection.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
            botSection.Visibility = desktop ? Visibility.Collapsed : Visibility.Visible;
        }
        telegramSource.SelectionChanged += (_, _) => UpdateTelegramSourceVisibility();
        UpdateTelegramSourceVisibility();

        var telegramButtons = new WrapPanel();
        telegramButtons.Children.Add(ActionButton("Сохранить настройки", () =>
        {
            SaveTelegramSettings();
            AddLog("OK", "Настройки Telegram сохранены.");
        }, false));
        telegramStack.Children.Add(telegramButtons);
        telegramCard.Child = telegramStack;
        panel.Children.Add(telegramCard);

        var notifyCard = Card("Мессенджеры и уведомления");
        notifyCard.Width = 720;
        var notifyStack = BaseCardStack("Мессенджеры и уведомления");
        var toastEnabled = new System.Windows.Controls.CheckBox
        {
            Content = "Уведомления Windows о напоминаниях задач",
            IsChecked = _settings.ToastNotificationsEnabled,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        notifyStack.Children.Add(toastEnabled);
        var messengerToasts = new System.Windows.Controls.CheckBox
        {
            Content = "Уведомлять о новых сообщениях WhatsApp и Telegram",
            IsChecked = _settings.MessengerNotifications,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        notifyStack.Children.Add(messengerToasts);
        var preloadMessengers = new System.Windows.Controls.CheckBox
        {
            Content = "Загружать мессенджеры в фоне при запуске (нужно для счётчиков непрочитанного)",
            IsChecked = _settings.PreloadMessengers,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        notifyStack.Children.Add(preloadMessengers);
        notifyStack.Children.Add(Muted("Уведомления появляются, только когда мессенджер не открыт на экране. Счётчик виден в боковой панели, на иконке в панели задач и в трее."));
        notifyStack.Children.Add(ActionButton("Сохранить", () =>
        {
            _settings.ToastNotificationsEnabled = toastEnabled.IsChecked == true;
            _settings.MessengerNotifications = messengerToasts.IsChecked == true;
            _settings.PreloadMessengers = preloadMessengers.IsChecked == true;
            _settingsStore.Save(_settings);
            if (_settings.PreloadMessengers) ScheduleMessengerPreload();
            AddLog("OK", "Настройки уведомлений сохранены.");
        }, false));
        notifyCard.Child = notifyStack;
        panel.Children.Add(notifyCard);

        var dataCard = Card("Данные");
        dataCard.Width = 720;
        var dataStack = BaseCardStack("Данные");
        dataStack.Children.Add(Muted($"Папка данных: {AppPaths.DataDirectory}"));
        var dataButtons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        dataButtons.Children.Add(ActionButton("Экспорт ZIP", ExportData, false));
        dataStack.Children.Add(dataButtons);
        dataCard.Child = dataStack;
        panel.Children.Add(dataCard);

        // Частое — сверху: вид, клавиши, Dock, уведомления; редкое (вход, пути, Telegram, данные) — ниже.
        panel.Children.Clear();
        foreach (var section in new FrameworkElement[] { appearance, hotkeys, dockCard, notifyCard, startupCard, accountCard, card, telegramCard, dataCard })
        {
            section.Margin = new Thickness(0, 0, 0, DesignTokens.Space3);
            panel.Children.Add(section);
        }

        ContentHost.Content = panel;
    }
}
