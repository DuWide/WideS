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
