using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace DevCockpit;

public static class UiHelpers
{
    public static WpfTextBox CreateSearchBox(string hint, Action render, int debounceMs = 250, double minWidth = 320)
    {
        var box = new WpfTextBox
        {
            MinWidth = minWidth,
            Margin = new Thickness(3, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = hint,
            Tag = hint
        };

        if (System.Windows.Application.Current.TryFindResource("SearchTextBox") is Style style)
        {
            box.Style = style;
        }

        ApplyWatermark(box, hint);

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(debounceMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            render();
        };
        box.TextChanged += (_, _) =>
        {
            timer.Stop();
            timer.Start();
        };
        return box;
    }

    public static string EffectiveText(WpfTextBox box)
    {
        if (box.Tag is string hint && string.Equals(box.Text, hint, StringComparison.Ordinal))
        {
            return "";
        }

        return box.Text.Trim();
    }

    /// <summary>
    /// Подсказка поверх пустого поля. Видна и при фокусе (поле можно сфокусировать сразу, как Spotlight),
    /// а Text остаётся пустым — значение не смешивается с подсказкой.
    /// </summary>
    private static void ApplyWatermark(WpfTextBox box, string hint)
    {
        WatermarkAdorner? adorner = null;
        void Update()
        {
            if (adorner is not null)
            {
                adorner.Visibility = string.IsNullOrEmpty(box.Text) && box.IsVisible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        box.Loaded += (_, _) =>
        {
            if (adorner is not null) return;
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(box);
            if (layer is null) return;
            adorner = new WatermarkAdorner(box, hint, GetBrush("SubtleBrush"));
            layer.Add(adorner);
            Update();
        };
        box.Unloaded += (_, _) =>
        {
            if (adorner is null) return;
            System.Windows.Documents.AdornerLayer.GetAdornerLayer(box)?.Remove(adorner);
            adorner = null;
        };
        box.TextChanged += (_, _) => Update();
        box.IsVisibleChanged += (_, _) => Update();
    }

    private sealed class WatermarkAdorner : System.Windows.Documents.Adorner
    {
        private readonly TextBlock _text;

        public WatermarkAdorner(WpfTextBox box, string hint, System.Windows.Media.Brush brush) : base(box)
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            _text = new TextBlock
            {
                Text = hint,
                Foreground = brush,
                FontSize = box.FontSize,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            AddVisualChild(_text);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _text;

        protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
        {
            _text.Measure(AdornedElement.RenderSize);
            return AdornedElement.RenderSize;
        }

        protected override System.Windows.Size ArrangeOverride(System.Windows.Size finalSize)
        {
            var box = (WpfTextBox)AdornedElement;
            // Шаблоны полей 2.1 применяют Padding один раз; +3 — внутренний отступ строки ввода WPF.
            var left = box.Padding.Left + box.BorderThickness.Left + 3;
            var width = Math.Max(0, finalSize.Width - left - box.Padding.Right);
            var height = _text.DesiredSize.Height;
            _text.Arrange(new Rect(left, Math.Max(0, (finalSize.Height - height) / 2), width, height));
            return finalSize;
        }
    }

    public static Border EmptyState(string title, string hint, string? actionText, Action? action, string icon = "inbox")
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        // 2.1: иконка в мягко светящейся красной плитке — пустой экран не выглядит «сломанным».
        var tile = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
            Child = UiIconFactory.Create(icon, 24, "AccentBrush"),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = System.Windows.Media.Color.FromRgb(0xE1, 0x1D, 0x2E),
                BlurRadius = 28,
                ShadowDepth = 0,
                Opacity = 0.35
            }
        };
        tile.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
        tile.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
        stack.Children.Add(tile);
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });
        stack.Children.Add(new TextBlock
        {
            Text = hint,
            FontSize = 13,
            Foreground = GetBrush("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });
        if (!string.IsNullOrEmpty(actionText) && action is not null)
        {
            var button = new WpfButton
            {
                Content = actionText,
                Style = System.Windows.Application.Current.TryFindResource("PrimaryButton") as Style,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            button.Click += (_, _) => action();
            stack.Children.Add(button);
        }

        // Пустое состояние — спокойное приглашение к действию по центру, без отдельной карточки.
        stack.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Background = WpfBrushes.Transparent,
            MaxWidth = 520,
            Padding = new Thickness(24),
            Child = stack,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(8, 48, 8, 8)
        };
    }

    public static Border TypeBadge(string text)
    {
        return new Border
        {
            Background = GetBrush("SurfaceRaisedBrush"),
            BorderBrush = GetBrush("HairlineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(DesignTokens.RadiusSmall),
            Padding = new Thickness(7, 1, 7, 1),
            Margin = new Thickness(0, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = text,
                FontSize = DesignTokens.FontCaption,
                Foreground = GetBrush("MutedBrush")
            }
        };
    }

    public static string ProjectStatusDisplay(string? status) => status switch
    {
        "Paused" => "На паузе",
        "Archive" => "Архив",
        _ => "Активен"
    };

    public static WrapPanel ToolbarRow() =>
        new() { Margin = new Thickness(-3, 0, 0, 0) };

    public static System.Windows.Controls.ComboBox CreateToolbarComboBox(double minWidth = 180)
    {
        var box = new System.Windows.Controls.ComboBox
        {
            MinWidth = minWidth,
            Height = DesignTokens.ControlHeight,
            MinHeight = DesignTokens.ControlHeight,
            MaxHeight = DesignTokens.ControlHeight,
            Margin = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Top,
            IsEditable = false
        };
        if (System.Windows.Application.Current.TryFindResource("ToolbarComboBox") is Style style)
        {
            box.Style = style;
        }
        else if (System.Windows.Application.Current.TryFindResource("DarkComboBox") is Style darkStyle)
        {
            box.Style = darkStyle;
        }
        return box;
    }

    public static async Task<bool?> CheckReachabilityAsync(string address, string type)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var host = address.Split(':')[0].Trim();
        var port = type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? 3389 : 22;
        if (address.Contains(':'))
        {
            var parts = address.Split(':');
            if (parts.Length > 1 && int.TryParse(parts[^1], out var customPort))
            {
                port = customPort;
            }
        }

        try
        {
            using var client = new TcpClient();
            var connectTask = client.ConnectAsync(host, port);
            var completed = await Task.WhenAny(connectTask, Task.Delay(2000));
            return completed == connectTask && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static string RelativeDays(DateTime? date)
    {
        if (date is null) return "никогда";
        var days = (DateTime.Now.Date - date.Value.Date).Days;
        return days switch
        {
            0 => "сегодня",
            1 => "вчера",
            _ => $"{days} дн. назад"
        };
    }

    public static void SetAlbumArt(System.Windows.Controls.Image? image, byte[]? bytes)
    {
        if (image is null) return;
        // Та же обложка (MediaService кэширует массив) — не декодируем картинку повторно.
        if (bytes is not null && ReferenceEquals(image.Tag, bytes) && image.Source is not null) return;
        image.Tag = bytes;
        if (bytes is null || bytes.Length == 0)
        {
            image.Source = null;
            image.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
            image.Visibility = Visibility.Visible;
        }
        catch
        {
            image.Source = null;
            image.Visibility = Visibility.Collapsed;
        }
    }

    public static void BuildNotePreview(System.Windows.Controls.Panel panel, string text)
    {
        panel.Children.Clear();
        if (string.IsNullOrEmpty(text))
        {
            panel.Children.Add(new TextBlock
            {
                Text = "(пусто)",
                Foreground = GetBrush("MutedBrush"),
                FontSize = 13
            });
            return;
        }

        var parts = text.Split("```", StringSplitOptions.None);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (string.IsNullOrWhiteSpace(part)) continue;
            var isCode = i % 2 == 1;
            if (isCode)
            {
                panel.Children.Add(new Border
                {
                    Background = GetBrush("SurfaceSunkenBrush"),
                    BorderBrush = GetBrush("HairlineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 4, 0, 8),
                    Child = new TextBlock
                    {
                        Text = part.Trim('\r', '\n'),
                        FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 13,
                        LineHeight = 17,
                        Foreground = GetBrush("TextBrush"),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else
            {
                panel.Children.Add(new TextBlock
                {
                    Text = part.Trim(),
                    FontSize = 13.5,
                    LineHeight = 21,
                    Foreground = GetBrush("TextBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 2)
                });
            }
        }
    }

    private static WpfBrush GetBrush(string key)
        => System.Windows.Application.Current.TryFindResource(key) as WpfBrush ?? WpfBrushes.White;
}
