using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfClipboard = System.Windows.Clipboard;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfImage = System.Windows.Controls.Image;

namespace DevCockpit;

/// <summary>
/// Быстрая строка ввода для Заметок и Задач (бывший файл Инбокса). — одна воздушная строка вместо сложных форм заметок и задач.
/// Написал мысль, вставил Ctrl+V скриншот или ссылку, нажал Enter — запись сразу в ленте.
/// Чекбокс или префикс «[] » мгновенно создаёт задачу.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Переиспользуемая воздушная строка мгновенного ввода для Инбокса, Заметок, Задач и Хаба.
    /// </summary>
    private Border BuildInstantCaptureBar(bool defaultTask, Action onAdded)
    {
        var bar = MakeGlassCard(new Thickness(12, 8, 10, 8), cornerRadius: 14);
        var outer = new StackPanel();

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var isTaskBox = new WpfCheckBox
        {
            IsChecked = defaultTask,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            ToolTip = "Создать как задачу"
        };
        row.Children.Add(isTaskBox);

        var input = new WpfTextBox
        {
            BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            FontSize = 13.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
            ToolTip = "Enter — сохранить · Ctrl+V — прикрепить скриншот · галочка слева — задача · #группа — тег"
        };
        UiHelpers.ApplyWatermark(input, defaultTask
            ? "Быстрая задача — Enter чтобы добавить (#группа опционально)…"
            : "Напишите мысль, вставьте ссылку или скриншот — Enter (галочка слева сделает задачей)");
        Grid.SetColumn(input, 1);
        row.Children.Add(input);

        string? attachedImagePath = null;
        var attachChip = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed
        };
        attachChip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
        var attachRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var attachLabel = new TextBlock { Text = "Скриншот прикреплён", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        attachLabel.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var removeAttach = new WpfButton
        {
            Content = "×",
            Style = RequireStyle("GhostButton"),
            Width = 20,
            Height = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0)
        };
        removeAttach.Click += (_, _) =>
        {
            attachedImagePath = null;
            attachChip.Visibility = Visibility.Collapsed;
        };
        attachRow.Children.Add(attachLabel);
        attachRow.Children.Add(removeAttach);
        attachChip.Child = attachRow;

        var modeHint = new TextBlock
        {
            Text = defaultTask ? "Задача" : "Заметка",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0)
        };
        modeHint.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        isTaskBox.Checked += (_, _) => modeHint.Text = "Задача";
        isTaskBox.Unchecked += (_, _) => modeHint.Text = "Заметка";
        Grid.SetColumn(modeHint, 2);
        row.Children.Add(modeHint);

        void Submit()
        {
            var raw = UiHelpers.EffectiveText(input).Trim();
            if (string.IsNullOrWhiteSpace(raw) && string.IsNullOrWhiteSpace(attachedImagePath))
            {
                return;
            }

            var createAsTask = isTaskBox.IsChecked == true;
            if (raw.StartsWith("[] ", StringComparison.Ordinal) || raw.StartsWith("[ ] ", StringComparison.Ordinal))
            {
                createAsTask = true;
                raw = raw.StartsWith("[ ] ", StringComparison.Ordinal) ? raw[4..].Trim() : raw[3..].Trim();
            }
            else if (raw.Equals("[]", StringComparison.Ordinal))
            {
                return;
            }

            // Необязательный #тег в строке автоматически становится группой
            string extractedGroup = "";
            var tagMatch = Regex.Match(raw, @"(?:^|\s)#(?<g>[\p{L}\p{N}_-]{2,32})");
            if (tagMatch.Success)
            {
                extractedGroup = tagMatch.Groups["g"].Value;
                raw = (raw[..tagMatch.Index] + raw[(tagMatch.Index + tagMatch.Length)..]).Trim();
            }

            if (createAsTask)
            {
                var task = new TaskItem
                {
                    Title = string.IsNullOrWhiteSpace(raw) ? "Быстрая задача" : raw,
                    Description = string.IsNullOrWhiteSpace(attachedImagePath) ? "" : $"Скриншот: {attachedImagePath}",
                    Status = "Новая",
                    Importance = "Green",
                    Group = extractedGroup,
                    StartAt = DateTime.MinValue,
                    EndAt = DateTime.MinValue,
                    ReminderAt = null,
                    CreatedAt = DateTime.Now
                };
                _tasks.Tasks.Insert(0, task);
                _tasksStore.Save(_tasks);
                AddLog("OK", $"Быстрая задача: {task.Title}");
            }
            else
            {
                var firstLine = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                var title = string.IsNullOrWhiteSpace(firstLine)
                    ? $"Скриншот {DateTime.Now:dd.MM HH:mm}"
                    : (firstLine.Length > 72 ? firstLine[..72] + "…" : firstLine);
                var note = new NoteItem
                {
                    Title = title,
                    Text = raw,
                    Group = extractedGroup,
                    Category = string.IsNullOrWhiteSpace(extractedGroup) ? "Общее" : extractedGroup,
                    Tags = extractedGroup,
                    ImagePath = attachedImagePath ?? "",
                    CreatedAt = DateTime.Now,
                    UpdatedAt = DateTime.Now
                };
                _notes.Notes.Insert(0, note);
                _notesStore.Save(_notes);
                AddLog("OK", $"Быстрая заметка: {note.Title}");
            }

            input.Text = "";
            attachedImagePath = null;
            attachChip.Visibility = Visibility.Collapsed;
            onAdded();
        }

        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (TrySaveClipboardImage(AppPaths.InboxImagesDirectory, out var savedPath))
                {
                    attachedImagePath = savedPath;
                    attachLabel.Text = $"Скриншот: {Path.GetFileName(savedPath)}";
                    attachChip.Visibility = Visibility.Visible;
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                Submit();
            }
        };

        var addBtn = new WpfButton
        {
            Content = "Добавить",
            Style = RequireStyle("PrimaryButton"),
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12
        };
        addBtn.Click += (_, _) => Submit();
        Grid.SetColumn(addBtn, 3);
        row.Children.Add(addBtn);

        outer.Children.Add(row);
        outer.Children.Add(attachChip);
        bar.Child = outer;
        return bar;
    }

    private void ConvertNoteToTask(NoteItem note)
    {
        var task = new TaskItem
        {
            Title = note.ToString(),
            Description = note.Text,
            Group = EffectiveNoteGroup(note),
            Status = "Новая",
            Importance = note.IsImportant ? "Red" : "Green",
            StartAt = DateTime.MinValue,
            EndAt = DateTime.MinValue,
            ReminderAt = null,
            CreatedAt = DateTime.Now
        };
        _tasks.Tasks.Insert(0, task);
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Заметка превращена в задачу: {task.Title}");
    }

    private static bool TrySaveClipboardImage(string targetDir, out string savedPath)
    {
        savedPath = "";
        try
        {
            if (!WpfClipboard.ContainsImage()) return false;
            var img = WpfClipboard.GetImage();
            if (img is null) return false;
            Directory.CreateDirectory(targetDir);
            var path = Path.Combine(targetDir, $"img-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            using var fs = File.Create(path);
            encoder.Save(fs);
            savedPath = path;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static BitmapImage? LoadLocalBitmap(string path, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
