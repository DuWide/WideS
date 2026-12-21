using Microsoft.Toolkit.Uwp.Notifications;

namespace DevCockpit;

public partial class App : System.Windows.Application
{
    /// <summary>Команда из командной строки (Jump List), которую главное окно выполнит после запуска.</summary>
    public static string? PendingCommand { get; set; }

    /// <summary>--connect &lt;id&gt; → «connect:id», --search → «search», --view &lt;раздел&gt; → «view:раздел».</summary>
    private static string? ParseCommand(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i].Trim().ToLowerInvariant();
            var next = i + 1 < args.Length ? args[i + 1].Trim() : "";
            switch (arg)
            {
                case "--connect" when next.Length > 0: return "connect:" + next;
                case "--view" when next.Length > 0: return "view:" + next;
                case "--search": return "search";
                case "--diag-geometry": return "diag:geometry:" + (int.TryParse(next, out var w) ? w : 0);
            }
        }

        return null;
    }

    private void Application_Startup(object sender, System.Windows.StartupEventArgs e)
    {
        TaskNotificationService.Initialize();
        TaskNotificationService.RegisterApp();
        EditorWindowHelper.HookFitToWorkAreaForAllWindows();

        var command = ParseCommand(e.Args);
        var smokeMode = Environment.GetEnvironmentVariable("WIDES_SMOKE") == "1";
        if (!smokeMode && !SingleInstanceService.TryAcquire())
        {
            // WideS уже запущен: передаём ему команду (подключиться к серверу из Jump List и т.п.).
            SingleInstanceService.NotifyExistingInstance(command ?? "activate");
            Shutdown();
            return;
        }

        PendingCommand = command;

        // 3.0.3: все необработанные исключения и завершение процесса пишем в %APPDATA%\WideS\crash.log.
        CrashLog.Install(this);

        DispatcherUnhandledException += (_, args) =>
        {
            CrashLog.Write("DispatcherUnhandledException", args.Exception);
            System.Windows.MessageBox.Show(
                $"Ошибка приложения:\n{args.Exception.Message}",
                "WideS",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            args.Handled = true;
        };

        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        AppPaths.EnsureDataDirectory();

        var settingsAlreadyExisted = System.IO.File.Exists(AppPaths.SettingsJson);
        var settingsStore = new JsonFileStore<AppSettingsData>(AppPaths.SettingsJson);
        var settings = settingsStore.Load();
        var smokeTheme = Environment.GetEnvironmentVariable("WIDES_THEME");
        ThemeService.Apply(string.IsNullOrWhiteSpace(smokeTheme) ? settings.AccentTheme : smokeTheme);
        PerformanceProfile.Apply(settings.PerformanceMode);

        // Все окна без системной рамки разворачиваются строго в рабочую область своего монитора.
        System.Windows.EventManager.RegisterClassHandler(
            typeof(System.Windows.Window),
            System.Windows.FrameworkElement.LoadedEvent,
            new System.Windows.RoutedEventHandler(AnyWindow_Loaded));
        if (settingsAlreadyExisted && !settings.IsFirstRunConfigured)
        {
            settings.IsFirstRunConfigured = true;
            settingsStore.Save(settings);
        }
        var justConfigured = false;
        if (!settings.IsFirstRunConfigured)
        {
            var firstRun = new FirstRunWindow();
            if (firstRun.ShowDialog() != true)
            {
                Shutdown();
                return;
            }

            settings.UserName = firstRun.UserNameValue;
            SecretService.SetLoginPassword(settings, firstRun.PasswordValue);
            settings.IsFirstRunConfigured = true;
            settingsStore.Save(settings);
            justConfigured = true;
        }

        if (string.IsNullOrWhiteSpace(settings.UserName))
        {
            settings.UserName = "Олег";
            settingsStore.Save(settings);
        }

        if (!justConfigured && !settings.DisableLogin &&
            !smokeMode)
        {
            var login = new LoginWindow(settings);
            if (login.ShowDialog() != true)
            {
                Shutdown();
                return;
            }

            if (login.PasswordUpgraded)
            {
                settingsStore.Save(settings);
            }
        }

        var userName = string.IsNullOrWhiteSpace(settings.UserName) ? "Олег" : settings.UserName.Trim();
        if (!settings.DisableLogin && !smokeMode &&
            new WelcomeWindow(userName).ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        StartMainWindow();
    }

    private static void AnyWindow_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.Window
            {
                WindowStyle: System.Windows.WindowStyle.None,
                ResizeMode: System.Windows.ResizeMode.CanResize or System.Windows.ResizeMode.CanResizeWithGrip
            } window)
        {
            WindowBoundsService.Attach(window);
        }
    }

    private void StartMainWindow()
    {
        try
        {
            var main = new MainWindow();
            MainWindow = main;
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
            main.Show();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Не удалось открыть главное окно:\n{ex.Message}",
                "WideS",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            Shutdown();
        }
    }
}
