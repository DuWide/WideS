using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using WpfClipboard = System.Windows.Clipboard;

namespace DevCockpit;

/// <summary>
/// 3.0.2: связь Dynamic Island с мессенджерами, задачами, скриншотером и Инбоксом.
/// </summary>
public partial class MainWindow
{
    private void WireDynamicIsland(DynamicIslandWindow island)
    {
        island.OpenMessengerRequested += app => OpenMessengerFromDock(app);
        island.OpenTasksRequested += () =>
        {
            ShowFromTray();
            ActivateView("tasks");
        };
        island.ToggleTaskPauseRequested += id =>
        {
            var task = _tasks.Tasks.FirstOrDefault(t => t.Id == id);
            if (task is null) return;
            if (IsTaskRunning(task)) PauseTask(task);
            else if (IsTaskPaused(task)) StartTask(task);
            PushIslandState();
        };
        island.CompleteTaskRequested += id =>
        {
            var task = _tasks.Tasks.FirstOrDefault(t => t.Id == id && !t.IsDone);
            if (task is null) return;
            CompleteTaskWithRecurrence(task); // помечает выполненной и убирает в архив, как кнопка «Готово»
            AddLog("OK", $"Задача выполнена (Dynamic Island): {task.Title}");
            PushIslandState();
        };
        island.ScreenshotRequested += StartScreenshot;
        PushIslandState();
    }

    /// <summary>Передаёт острову текущие непрочитанные и активную задачу.</summary>
    private void PushIslandState()
    {
        if (_dynamicIsland is null) return;
        try
        {
            _dynamicIsland.UpdateUnread(_messengerWebApps?.WhatsAppUnread ?? 0, _messengerWebApps?.TelegramUnread ?? 0);

            var task = _tasks.Tasks.FirstOrDefault(t => !t.IsDone && IsTaskRunning(t))
                       ?? (_trackedTaskId is { } trackedId
                           ? _tasks.Tasks.FirstOrDefault(t => t.Id == trackedId && !t.IsDone && IsTaskPaused(t))
                           : null);
            if (task is null)
            {
                _dynamicIsland.UpdateActiveTask(null);
                return;
            }

            var paused = IsTaskPaused(task);
            var elapsed = task.WorkStartedAt is { } started ? DateTime.Now - started : TimeSpan.Zero;
            _dynamicIsland.UpdateActiveTask(new IslandTaskInfo(task.Id, task.Title, elapsed, paused));
        }
        catch
        {
            // Остров — вспомогательный элемент; ошибка здесь не должна мешать основной работе.
        }
    }

}

// ---------- 3.0.3: трек из встроенного YouTube Music ----------
public partial class MainWindow
{
    private bool _islandUsesMusicWeb;

    private const string MusicStateScript = """
        (() => {
          const bar = document.querySelector('ytmusic-player-bar');
          if (!bar) return null;
          const t = bar.querySelector('.title');
          const title = (t ? (t.getAttribute('title') || t.textContent) : '').trim();
          if (!title) return null;
          const b = bar.querySelector('.byline');
          const artist = (b ? b.textContent : '').split('•')[0].trim();
          const v = document.querySelector('video');
          const playing = !!v && !v.paused && !v.ended;
          return JSON.stringify({ title, artist, playing });
        })()
        """;

    /// <summary>Читает текущий трек прямо со страницы YouTube Music внутри WideS.</summary>
    private async Task<MediaService.Snapshot?> ReadMusicWebSnapshotAsync()
    {
        if (_musicWebApp is null) return null;
        try
        {
            var raw = await _musicWebApp.RunScriptAsync(MusicStateScript);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null") return null;
            var inner = System.Text.Json.JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(inner)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(inner);
            var root = doc.RootElement;
            var title = root.GetProperty("title").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(title)) return null;
            var artist = root.TryGetProperty("artist", out var a) ? a.GetString() ?? "" : "";
            var playing = root.TryGetProperty("playing", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.True;
            return new MediaService.Snapshot(true, title, artist, playing, "YouTube Music", null);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Если системный плеер не показывает играющий трек, берём его из YouTube Music в WideS.</summary>
    private async Task<MediaService.Snapshot> MergeMusicWebSnapshotAsync(MediaService.Snapshot snap)
    {
        _islandUsesMusicWeb = false;
        if (snap is { HasSession: true, IsPlaying: true }) return snap;
        var web = await ReadMusicWebSnapshotAsync();
        if (web is null) return snap;
        if (web.IsPlaying || !snap.HasSession)
        {
            _islandUsesMusicWeb = true;
            // Обложку системной сессии оставляем, если это тот же трек.
            if (snap.HasSession && string.Equals(snap.Title, web.Title, StringComparison.OrdinalIgnoreCase))
            {
                web = web with { AlbumArt = snap.AlbumArt };
            }
            return web;
        }
        return snap;
    }

    private async Task<bool> ControlMusicWebAsync(string buttonSelector)
    {
        if (!_islandUsesMusicWeb || _musicWebApp is null) return false;
        try
        {
            await _musicWebApp.RunScriptAsync($"document.querySelector('{buttonSelector}')?.click()");
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public partial class MainWindow
{
    private async Task IslandMediaCommandAsync(string command)
    {
        var selector = command switch
        {
            "prev" => "ytmusic-player-bar .previous-button",
            "next" => "ytmusic-player-bar .next-button",
            _ => "ytmusic-player-bar #play-pause-button, ytmusic-player-bar .play-pause-button"
        };
        if (!await ControlMusicWebAsync(selector))
        {
            if (command == "prev") await _mediaService.PreviousAsync();
            else if (command == "next") await _mediaService.NextAsync();
            else await _mediaService.TogglePlayPauseAsync();
        }
        await Task.Delay(300);
        await UpdateNowPlaying();
    }
}
