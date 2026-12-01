using System.Diagnostics;
using System.Windows.Automation;
using WpfClipboard = System.Windows.Clipboard;

namespace DevCockpit;

public static class ConnectionService
{
    public static string Connect(ConnectionItem connection, AppSettingsData settings)
    {
        // 2.3.3: уже открыто — переключиться на окно, а не запускать второй сеанс.
        if (OpenSessionService.TryActivate(connection))
        {
            return $"Подключение уже открыто — переключено: {connection.Name}.";
        }

        if (connection.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase))
        {
            return ConnectRdp(connection);
        }

        if (connection.Type.Equals("AnyDesk", StringComparison.OrdinalIgnoreCase))
        {
            return ConnectAnyDesk(connection, settings);
        }

        WpfClipboard.SetText(connection.Address);
        return "Адрес подключения скопирован в буфер.";
    }

    /// <summary>
    /// 2.3.8: несколько карточек на один адрес с разными логинами. mstsc берёт сохранённый вход из записи
    /// TERMSRV/адрес (без порта — так он сам сохраняет при «Запомнить меня», причём типом «пароль домена»,
    /// который главнее общей записи). Раньше WideS писал только общую запись TERMSRV/адрес:порт, и mstsc
    /// подставлял ту учётную запись, под которой входили последний раз. Теперь перед каждым запуском
    /// в эти записи (оба вида, с портом и без) кладутся логин и пароль именно выбранной карточки.
    /// </summary>
    private static string ConnectRdp(ConnectionItem connection)
    {
        var address = connection.Address.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            return "RDP адрес пуст.";
        }

        var (host, port) = RdpHelper.ParseAddress(address);
        if (string.IsNullOrWhiteSpace(host))
        {
            return "RDP адрес пуст.";
        }

        var target = port == 3389 ? host : $"{host}:{port}";
        var login = connection.Login.Trim();
        var password = SecretService.Unprotect(connection.EncryptedPassword);

        if (string.IsNullOrWhiteSpace(login))
        {
            try
            {
                LaunchMstsc($"/v:{target}");
                return $"Запущен mstsc для {target}.";
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(password)) ClipboardSecretService.CopySecret(password);
                throw new InvalidOperationException($"RDP не удалось: {ex.Message}.", ex);
            }
        }

        var hasPassword = !string.IsNullOrWhiteSpace(password);
        var wait = RdpLaunchGate.Reserve(host, connection.Id);
        if (wait <= TimeSpan.Zero)
        {
            LaunchRdpWithCard(connection, host, port, target, login, password, hasPassword);
            return hasPassword ? $"RDP запущен: {target} под {login}." : $"RDP запущен для {target} ({login}, без пароля).";
        }

        // Только что запускали другую карточку на этот же адрес: mstsc ещё может читать её логин.
        // Ждём, чтобы не подменить ему учётную запись, и запускаем эту.
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        _ = Task.Run(async () =>
        {
            await Task.Delay(wait);
            await dispatcher.InvokeAsync(() =>
            {
                try
                {
                    LaunchRdpWithCard(connection, host, port, target, login, password, hasPassword);
                }
                catch
                {
                    // Сообщение об ошибке уже показано не будет; пароль на всякий случай в буфере.
                }
            });
        });
        return $"RDP {target} ({login}) откроется через {Math.Ceiling(wait.TotalSeconds)} с — на этот адрес только что входили под другим логином.";
    }

    private static void LaunchRdpWithCard(ConnectionItem connection, string host, int port, string target,
        string login, string password, bool hasPassword)
    {
        try
        {
            var prompt = false;
            if (hasPassword)
            {
                WindowsCredentials.WriteRdp(host, port, login, password);
            }
            else
            {
                // Пароля в карточке нет: если в Windows сохранён вход другого пользователя на этот адрес,
                // mstsc молча вошёл бы под ним — просим ввести пароль для логина карточки.
                var saved = WindowsCredentials.ReadRdpUser(host, port);
                prompt = saved is not null && !SameUser(saved, login);
            }

            var rdpPath = RdpHelper.GetRdpLaunchPath(connection.Id, connection.Name);
            RdpHelper.WriteRdpFileWithoutPassword(rdpPath, target, 3389, login, prompt);
            LaunchMstsc(rdpPath);
        }
        catch (Exception ex)
        {
            if (hasPassword) ClipboardSecretService.CopySecret(password);
            throw new InvalidOperationException($"RDP не удалось: {ex.Message}." + (hasPassword ? " Пароль скопирован в буфер." : ""), ex);
        }
    }

    private static bool SameUser(string a, string b)
    {
        if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var (ua, da) = RdpHelper.SplitLogin(a);
        var (ub, db) = RdpHelper.SplitLogin(b);
        return string.Equals(ua, ub, StringComparison.OrdinalIgnoreCase) &&
               (da.Length == 0 || db.Length == 0 || string.Equals(da, db, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Запуски на один адрес под разными карточками разводятся по времени, пока mstsc читает вход.</summary>
    private static class RdpLaunchGate
    {
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(12);
        private static readonly Dictionary<string, (Guid Id, DateTime At)> Last = new(StringComparer.OrdinalIgnoreCase);

        public static TimeSpan Reserve(string host, Guid id)
        {
            lock (Last)
            {
                var now = DateTime.UtcNow;
                var start = now;
                if (Last.TryGetValue(host, out var last) && last.Id != id && now - last.At < Window)
                {
                    start = last.At + Window;
                }

                Last[host] = (id, start);
                return start - now;
            }
        }
    }

    private static void LaunchMstsc(string argument)
    {
        var isFile = argument.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase);
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = "mstsc.exe",
                Arguments = isFile ? $"\"{argument}\"" : argument,
                UseShellExecute = true
            }) ?? throw new InvalidOperationException("mstsc.exe не запустился.");
        }
        catch
        {
            if (isFile) RdpHelper.DeleteLaunchFile(argument);
            throw;
        }

        WindowPlacementService.MoveProcessToPrimaryAsync(process, "mstsc");
        if (isFile)
        {
            // Окно mstsc закрыто — файл запуска и его папка больше не нужны.
            _ = Task.Run(async () =>
            {
                try { await process.WaitForExitAsync(); } catch { }
                await Task.Delay(TimeSpan.FromSeconds(30));
                RdpHelper.DeleteLaunchFile(argument);
            });
        }
    }

    public static string DeleteRdpCredentials(ConnectionItem connection)
    {
        var address = connection.Address.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            return "RDP адрес пуст.";
        }

        var (host, port) = RdpHelper.ParseAddress(address);
        var target = port == 3389 ? host : $"{host}:{port}";
        RdpHelper.DeleteRdpFile(connection.Id);

        var deleted = WindowsCredentials.DeleteRdp(host, port);
        return deleted
            ? $"Удалены сохранённые в Windows входы для {target}."
            : $"Сохранённых в Windows входов для {target} не было.";
    }

    private static string ConnectAnyDesk(ConnectionItem connection, AppSettingsData settings)
    {
        var anyDesk = ResolveAnyDesk(settings.AnyDeskPath);
        var password = SecretService.Unprotect(connection.EncryptedPassword);
        if (string.IsNullOrWhiteSpace(password))
        {
            WpfClipboard.SetText(connection.Address);
        }
        else
        {
            ClipboardSecretService.CopySecret(password);
        }

        if (string.IsNullOrWhiteSpace(anyDesk))
        {
            return string.IsNullOrWhiteSpace(password)
                ? "AnyDesk.exe не найден. ID скопирован в буфер."
                : "AnyDesk.exe не найден. Пароль скопирован в буфер.";
        }

        if (!string.IsNullOrWhiteSpace(password) &&
            TryConnectAnyDeskWithPassword(anyDesk, connection.Address, password))
        {
            return $"Запущен AnyDesk для {connection.Address}, пароль передан автоматически.";
        }

        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = anyDesk,
                Arguments = connection.Address,
                UseShellExecute = false
            });
            WindowPlacementService.MoveProcessToPrimaryAsync(process, "AnyDesk");
            TryEnableAnyDeskAutoLoginAsync();
            return string.IsNullOrWhiteSpace(password)
                ? $"Запущен AnyDesk для {connection.Address}. ID скопирован в буфер."
                : $"Запущен AnyDesk для {connection.Address}. Пароль скопирован в буфер для вставки.";
        }
        catch
        {
            var process = Process.Start(new ProcessStartInfo { FileName = anyDesk, UseShellExecute = true });
            WindowPlacementService.MoveProcessToPrimaryAsync(process, "AnyDesk");
            TryEnableAnyDeskAutoLoginAsync();
            return string.IsNullOrWhiteSpace(password)
                ? "AnyDesk открыт, ID скопирован в буфер."
                : "AnyDesk открыт, пароль скопирован в буфер для вставки.";
        }
    }

    private static bool TryConnectAnyDeskWithPassword(string anyDeskPath, string address, string password)
    {
        var target = address.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = anyDeskPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true
            };
            startInfo.ArgumentList.Add(target);
            startInfo.ArgumentList.Add("--with-password");

            var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            using (var input = process.StandardInput)
            {
                input.WriteLine(password);
            }

            WindowPlacementService.MoveProcessToPrimaryAsync(process, "AnyDesk");
            return true;
        }
        catch
        {
            return false;
        }
    }


    private static void TryEnableAnyDeskAutoLoginAsync()
    {
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(500);
                if (TryEnableAnyDeskAutoLogin())
                {
                    return;
                }
            }
        });
    }

    private static bool TryEnableAnyDeskAutoLogin()
    {
        try
        {
            var desktop = AutomationElement.RootElement;
            var anyDeskWindows = desktop.FindAll(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));

            foreach (AutomationElement window in anyDeskWindows)
            {
                var name = window.Current.Name ?? "";
                if (!name.Contains("AnyDesk", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var checkboxes = window.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));

                foreach (AutomationElement checkbox in checkboxes)
                {
                    var checkboxName = checkbox.Current.Name ?? "";
                    if (!IsAnyDeskAutoLoginText(checkboxName))
                    {
                        continue;
                    }

                    if (checkbox.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern) &&
                        pattern is TogglePattern toggle &&
                        toggle.Current.ToggleState != ToggleState.On)
                    {
                        toggle.Toggle();
                    }
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool IsAnyDeskAutoLoginText(string text)
    {
        return text.Contains("автомат", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("auto", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("remember", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("unattended", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveAnyDesk(string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            return configuredPath;
        }

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AnyDesk", "AnyDesk.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "AnyDesk", "AnyDesk.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AnyDesk", "AnyDesk.exe")
        };

        return candidates.FirstOrDefault(File.Exists) ?? "";
    }
}
