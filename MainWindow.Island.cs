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
            if (_currentViewKey == "inbox") ShowInbox();
            PushIslandState();
        };
        island.ScreenshotRequested += StartScreenshot;
        island.SaveClipboardToInboxRequested += SaveClipboardToInboxFromIsland;
        island.DropToInboxRequested += SaveDropToInboxFromIsland;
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

    private string SaveClipboardToInboxFromIsland()
    {
        try
        {
            if (WpfClipboard.ContainsFileDropList())
            {
                var files = WpfClipboard.GetFileDropList().Cast<string>().Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
                if (files.Count > 0) return SaveFilesToInbox(files);
            }

            if (TrySaveClipboardImage(AppPaths.InboxImagesDirectory, out var imagePath))
            {
                AddInboxNote("Скриншот", "", imagePath, "");
                return "В Инбокс: картинка сохранена";
            }

            var text = WpfClipboard.ContainsText() ? WpfClipboard.GetText().Trim() : "";
            if (string.IsNullOrWhiteSpace(text)) return "Буфер обмена пуст";
            return SaveTextToInbox(text);
        }
        catch
        {
            return "Буфер обмена сейчас занят";
        }
    }

    private string SaveDropToInboxFromIsland(System.Windows.IDataObject data)
    {
        if (data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            data.GetData(System.Windows.DataFormats.FileDrop) is string[] dropped && dropped.Length > 0)
        {
            return SaveFilesToInbox(dropped.ToList());
        }

        if (data.GetDataPresent(System.Windows.DataFormats.Bitmap) &&
            data.GetData(System.Windows.DataFormats.Bitmap) is System.Windows.Media.Imaging.BitmapSource bmp)
        {
            Directory.CreateDirectory(AppPaths.InboxImagesDirectory);
            var path = Path.Combine(AppPaths.InboxImagesDirectory,
                $"img-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png");
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) encoder.Save(fs);
            AddInboxNote("Скриншот", "", path, "");
            return "В Инбокс: картинка сохранена";
        }

        var text = (data.GetData(System.Windows.DataFormats.UnicodeText) ?? data.GetData(System.Windows.DataFormats.Text)) as string;
        if (string.IsNullOrWhiteSpace(text)) return "Нечего сохранять";
        return SaveTextToInbox(text.Trim());
    }

    private string SaveFilesToInbox(List<string> files)
    {
        var imageExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
        var saved = 0;
        foreach (var file in files.Take(20))
        {
            if (File.Exists(file) && imageExt.Contains(Path.GetExtension(file)))
            {
                Directory.CreateDirectory(AppPaths.InboxImagesDirectory);
                var copy = Path.Combine(AppPaths.InboxImagesDirectory,
                    $"img-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{Path.GetExtension(file)}");
                File.Copy(file, copy, overwrite: false);
                AddInboxNote(Path.GetFileNameWithoutExtension(file), "", copy, "");
            }
            else
            {
                AddInboxNote(Path.GetFileName(file.TrimEnd('\\', '/')), file, "", "");
            }
            saved++;
        }
        return saved == 1 ? "В Инбокс: файл сохранён" : $"В Инбокс: файлов сохранено {saved}";
    }

    private string SaveTextToInbox(string raw)
    {
        var createAsTask = false;
        if (raw.StartsWith("[] ", StringComparison.Ordinal) || raw.StartsWith("[ ] ", StringComparison.Ordinal))
        {
            createAsTask = true;
            raw = raw.StartsWith("[ ] ", StringComparison.Ordinal) ? raw[4..].Trim() : raw[3..].Trim();
        }

        var group = "";
        var tagMatch = Regex.Match(raw, @"(?:^|\s)#(?<g>[\p{L}\p{N}_-]{2,32})");
        if (tagMatch.Success)
        {
            group = tagMatch.Groups["g"].Value;
            raw = (raw[..tagMatch.Index] + raw[(tagMatch.Index + tagMatch.Length)..]).Trim();
        }
        if (string.IsNullOrWhiteSpace(raw)) return "Нечего сохранять";

        if (createAsTask)
        {
            _tasks.Tasks.Insert(0, new TaskItem
            {
                Title = raw.Length > 200 ? raw[..200] : raw,
                Status = "Новая",
                Importance = "Green",
                Group = group,
                StartAt = DateTime.MinValue,
                EndAt = DateTime.MinValue,
                CreatedAt = DateTime.Now
            });
            _tasksStore.Save(_tasks);
            AddLog("OK", $"Быстрая задача (Dynamic Island): {raw}");
            RefreshTasksView();
            RefreshInboxIfOpen();
            return "В Инбокс: задача сохранена";
        }

        AddInboxNote("", raw, "", group);
        return "В Инбокс: заметка сохранена";
    }

    private void AddInboxNote(string title, string text, string imagePath, string group)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            title = string.IsNullOrWhiteSpace(firstLine)
                ? $"Скриншот {DateTime.Now:dd.MM HH:mm}"
                : (firstLine.Length > 72 ? firstLine[..72] + "…" : firstLine);
        }

        _notes.Notes.Insert(0, new NoteItem
        {
            Title = title,
            Text = text,
            Group = group,
            Category = string.IsNullOrWhiteSpace(group) ? "Общее" : group,
            Tags = group,
            ImagePath = imagePath,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        });
        _notesStore.Save(_notes);
        AddLog("OK", $"Быстрая заметка (Dynamic Island): {title}");
        RefreshInboxIfOpen();
    }

    private void RefreshInboxIfOpen()
    {
        if (_currentViewKey == "inbox" && IsVisible) ShowInbox();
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
