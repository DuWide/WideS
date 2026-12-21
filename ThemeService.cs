using System.Windows;
using System.Windows.Media;
using WpfApplication = System.Windows.Application;
using WpfColor = System.Windows.Media.Color;

namespace DevCockpit;

public static class ThemeService
{
    private static readonly IReadOnlyDictionary<string, string> BrushAliases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AppBg"] = "AppBgBrush",
            ["SidebarBg"] = "SidebarBrush",
            ["PanelBg"] = "PanelBrush",
            ["CardBg"] = "CardBrush",
            ["CardHover"] = "CardHoverBrush",
            ["InputBg"] = "InputBgBrush",
            ["ElevatedBg"] = "ElevatedBgBrush",
            ["Accent"] = "AccentBrush",
            ["AccentDark"] = "AccentDarkBrush",
            ["AccentHover"] = "AccentHoverBrush",
            ["AccentPressed"] = "AccentPressedBrush",
            ["AccentForeground"] = "AccentForegroundBrush",
            ["Icon"] = "IconBrush",
            ["TextMain"] = "TextBrush",
            ["TextMuted"] = "MutedBrush",
            ["TextSubtle"] = "SubtleBrush",
            ["BorderMain"] = "BorderMainBrush",
            ["BorderSubtle"] = "BorderSubtleBrush"
        };

    public sealed record ThemePreset(
        string Id,
        string DisplayName,
        IReadOnlyDictionary<string, WpfColor> Colors)
    {
        public override string ToString() => DisplayName;
    }

    public static IReadOnlyList<ThemePreset> Presets { get; } =
    [
        new("Raycast", "Живое стекло — рубин", Palette(
            appBg: "#111114", sidebar: "#E0141417", panel: "#CC1A1A1E", card: "#B81F1F24", cardHover: "#CC27272D",
            input: "#1FFFFFFF", elevated: "#28FFFFFF", accent: "#E11D2E", accentHover: "#F23444", accentPressed: "#B81624",
            accentSoft: "#38E11D2E", accentBorder: "#55E11D2E", text: "#F5F5F7", muted: "#B4B4BC", subtle: "#8A8A94", icon: "#ECECF0",
            border: "#00000000", borderSubtle: "#00000000", success: "#3D9B5F", warning: "#C48A3A", danger: "#E11D2E",
            info: "#8A8A94", purple: "#9B7AB8", log: "#FF101012", scroll: "#55404048", scrollHover: "#70606068")),
        new("Graphite", "Рабочий графит", Palette(
            appBg: "#131518", sidebar: "#171A1E", panel: "#1B1F24", card: "#20252B", cardHover: "#262C33",
            input: "#1A1E23", elevated: "#2B323B", accent: "#5A8DEE", accentHover: "#6E9DF5", accentPressed: "#4473CF",
            accentSoft: "#285A8DEE", accentBorder: "#555A8DEE", text: "#F2F4F8", muted: "#A6B0BD", subtle: "#7B8694", icon: "#E4E8EE",
            border: "#2E3640", borderSubtle: "#252B33", success: "#42A56B", warning: "#D49B45", danger: "#E05D68",
            info: "#7C98B6", purple: "#9C84C9", log: "#FF101215", scroll: "#50404A56", scrollHover: "#70556270")),
        new("WarmNeon", "Тёплый неон / ночной", Palette(
            appBg: "#100D18", sidebar: "#E0151120", panel: "#CC1B1628", card: "#B8221B32", cardHover: "#CC2B223E",
            input: "#20FFFFFF", elevated: "#2AFFFFFF", accent: "#FF6B4A", accentHover: "#FF8266", accentPressed: "#D94F30",
            accentSoft: "#38FF6B4A", accentBorder: "#66FF6B4A", text: "#FAF6FF", muted: "#C2B6D4", subtle: "#9183A6", icon: "#F2ECFA",
            border: "#00000000", borderSubtle: "#00000000", success: "#3EC982", warning: "#F5A623", danger: "#FF5C77",
            info: "#9C8CE0", purple: "#C07BFF", log: "#FF0E0B14", scroll: "#554B3E60", scrollHover: "#70685685"))
    ];

    /// <summary>3.0: три темы настроения — Живое стекло (рубин), Рабочий графит и Тёплый неон.</summary>
    public static string NormalizePresetId(string? value)
    {
        if (string.Equals(value, "Graphite", StringComparison.OrdinalIgnoreCase)) return "Graphite";
        if (string.Equals(value, "WarmNeon", StringComparison.OrdinalIgnoreCase)) return "WarmNeon";
        return "Raycast";
    }

    public static bool UsesAmbientGlow(string? value)
    {
        var id = NormalizePresetId(value);
        return string.Equals(id, "Raycast", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(id, "WarmNeon", StringComparison.OrdinalIgnoreCase);
    }

    public static WpfColor GlowPrimaryColor(string? value) => NormalizePresetId(value) switch
    {
        "WarmNeon" => WpfColor.FromRgb(0xFF, 0x6B, 0x4A),
        "Graphite" => WpfColor.FromRgb(0x5A, 0x8D, 0xEE),
        _ => WpfColor.FromRgb(0xE1, 0x1D, 0x2E)
    };

    public static WpfColor GlowSecondaryColor(string? value) => NormalizePresetId(value) switch
    {
        "WarmNeon" => WpfColor.FromRgb(0xB8, 0x45, 0xFF),
        "Graphite" => WpfColor.FromRgb(0x3B, 0x52, 0x70),
        _ => WpfColor.FromRgb(0xB8, 0x16, 0x24)
    };

    public static ThemePreset GetPreset(string? value) =>
        Presets.First(p => p.Id == NormalizePresetId(value));

    public static void Apply(string? presetId)
    {
        var preset = GetPreset(presetId);
        var resources = WpfApplication.Current.Resources;

        foreach (var (key, color) in preset.Colors)
        {
            resources[key] = color;
            var brushKey = BrushAliases.TryGetValue(key, out var alias) ? alias : $"{key}Brush";
            SetBrush(resources, brushKey, color);
        }

        // Общие кисти дизайн-системы: фокус клавиатуры, подсказки, непрозрачная поверхность для всплывающих окон.
        if (resources["AccentHover"] is WpfColor focusBase)
        {
            SetBrush(resources, "FocusRingBrush", WithAlpha(focusBase, 0xE0));
        }
        SetBrush(resources, "TooltipBgBrush", WpfColor.FromArgb(0xF2, 0x1E, 0x1E, 0x1E));
        SetBrush(resources, "SurfaceSolidBrush", WpfColor.FromArgb(0xFA, 0x1A, 0x1A, 0x1B));

        // 2.1: слои поверхности поверх стекла. Всё строится из белого/чёрного с альфой,
        // поэтому красное свечение фона просвечивает одинаково во всех панелях.
        SetBrush(resources, "SurfaceSunkenBrush", WpfColor.FromArgb(0x38, 0x00, 0x00, 0x00));
        SetBrush(resources, "SurfaceRaisedBrush", WithAlpha(Colors.White, 0x0F));
        SetBrush(resources, "SurfaceHoverBrush", WithAlpha(Colors.White, 0x12));
        SetBrush(resources, "SurfacePressedBrush", WithAlpha(Colors.White, 0x1F));
        SetBrush(resources, "SurfaceSelectedBrush", WithAlpha(Colors.White, 0x1A));
        SetBrush(resources, "HairlineBrush", WithAlpha(Colors.White, 0x0F));
        SetBrush(resources, "HairlineStrongBrush", WithAlpha(Colors.White, 0x1C));
        SetBrush(resources, "AccentHighlightBrush", WithAlpha(Colors.White, 0x45));
        SetBrush(resources, "DangerTextBrush", WpfColor.FromRgb(0xFF, 0x6B, 0x76));
        SetBrush(resources, "SuccessDotBrush", WpfColor.FromRgb(0x34, 0xC7, 0x59));

        // Raycast: стекло — полупрозрачные кнопки и без белых контуров.
        if (UsesAmbientGlow(preset.Id) && resources["Accent"] is WpfColor accent)
        {
            var glass = WithAlpha(accent, 0x58);
            var glassHover = WithAlpha(accent, 0x7A);
            var glassPressed = WithAlpha(accent, 0x96);
            var ghost = WithAlpha(Colors.White, 0x14);
            var ghostHover = WithAlpha(Colors.White, 0x22);
            var ghostPressed = WithAlpha(Colors.White, 0x30);
            var clear = WithAlpha(Colors.Black, 0x00);

            SetBrush(resources, "PrimaryButtonBgBrush", glass);
            SetBrush(resources, "PrimaryButtonHoverBrush", glassHover);
            SetBrush(resources, "PrimaryButtonPressedBrush", glassPressed);
            resources["PrimaryButtonBg"] = glass;
            resources["PrimaryButtonHover"] = glassHover;
            resources["PrimaryButtonPressed"] = glassPressed;

            SetBrush(resources, "GhostButtonBgBrush", ghost);
            SetBrush(resources, "GhostButtonHoverBrush", ghostHover);
            SetBrush(resources, "GhostButtonPressedBrush", ghostPressed);
            SetBrush(resources, "GhostButtonBorderBrush", clear);
            resources["GhostButtonBg"] = ghost;
            resources["GhostButtonHover"] = ghostHover;
            resources["GhostButtonPressed"] = ghostPressed;
            resources["GhostButtonBorder"] = clear;
        }
    }

    private static WpfColor WithAlpha(WpfColor color, byte alpha) =>
        WpfColor.FromArgb(alpha, color.R, color.G, color.B);

    private static IReadOnlyDictionary<string, WpfColor> Palette(
        string appBg, string sidebar, string panel, string card, string cardHover,
        string input, string elevated, string accent, string accentHover, string accentPressed,
        string accentSoft, string accentBorder, string text, string muted, string subtle, string icon,
        string border, string borderSubtle, string success, string warning, string danger,
        string info, string purple, string log, string scroll, string scrollHover)
    {
        var accentColor = Parse(accent);
        var successColor = Parse(success);
        var warningColor = Parse(warning);
        var dangerColor = Parse(danger);
        var infoColor = Parse(info);
        var purpleColor = Parse(purple);

        return new Dictionary<string, WpfColor>(StringComparer.Ordinal)
        {
            ["AppBg"] = Parse(appBg),
            ["SidebarBg"] = Parse(sidebar),
            ["PanelBg"] = Parse(panel),
            ["CardBg"] = Parse(card),
            ["CardHover"] = Parse(cardHover),
            ["InputBg"] = Parse(input),
            ["ElevatedBg"] = Parse(elevated),
            ["Accent"] = accentColor,
            ["AccentDark"] = Parse(accentPressed),
            ["AccentHover"] = Parse(accentHover),
            ["AccentPressed"] = Parse(accentPressed),
            ["AccentForeground"] = Colors.White,
            ["Icon"] = Parse(icon),
            ["TextMain"] = Parse(text),
            ["TextMuted"] = Parse(muted),
            ["TextSubtle"] = Parse(subtle),
            ["BorderMain"] = Parse(border),
            ["BorderSubtle"] = Parse(borderSubtle),
            ["AccentSoftBg"] = Parse(accentSoft),
            ["AccentBorder"] = Parse(accentBorder),
            ["FilterBg"] = Parse(accentSoft),
            ["FilterBorder"] = accentColor,
            ["Success"] = successColor,
            ["Warn"] = warningColor,
            ["Danger"] = dangerColor,
            ["Info"] = infoColor,
            ["Purple"] = purpleColor,
            ["SuccessSoftBg"] = Mix(successColor, Parse(appBg), 0.20),
            ["FocusWarnBg"] = Mix(warningColor, Parse(appBg), 0.18),
            ["DangerSoftBg"] = Mix(dangerColor, Parse(appBg), 0.16),
            ["InfoSoftBg"] = Mix(infoColor, Parse(appBg), 0.16),
            ["PurpleSoftBg"] = Mix(purpleColor, Parse(appBg), 0.16),
            ["TealSoftBg"] = Mix(successColor, Parse(appBg), 0.16),
            ["TealBorder"] = successColor,
            ["PrimaryButtonBg"] = accentColor,
            ["PrimaryButtonHover"] = Parse(accentHover),
            ["PrimaryButtonPressed"] = Parse(accentPressed),
            ["ActionBg"] = Parse(accentSoft),
            ["ActionSoftBg"] = Parse(accentSoft),
            ["ActionBorder"] = Parse(accentBorder),
            ["GhostButtonBg"] = Parse(panel),
            ["GhostButtonHover"] = Parse(elevated),
            ["GhostButtonPressed"] = Parse(accentSoft),
            ["GhostButtonBorder"] = Parse(border),
            ["WindowButtonBg"] = Colors.Transparent,
            ["WindowButtonBorder"] = Colors.Transparent,
            ["NavHoverBg"] = Parse(elevated),
            ["NavActiveHoverBg"] = Parse(accentSoft),
            ["ScrollThumb"] = Parse(scroll),
            ["ScrollThumbHover"] = Parse(scrollHover),
            ["SidebarFooterBg"] = Parse(panel),
            ["LogPanelBg"] = Parse(log)
        };
    }

    private static WpfColor Parse(string value) =>
        (WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(value)!;

    private static WpfColor Mix(WpfColor foreground, WpfColor background, double amount)
    {
        byte Blend(byte fg, byte bg) => (byte)Math.Round(fg * amount + bg * (1 - amount));
        return WpfColor.FromRgb(
            Blend(foreground.R, background.R),
            Blend(foreground.G, background.G),
            Blend(foreground.B, background.B));
    }

    private static void SetBrush(ResourceDictionary resources, string key, WpfColor color)
    {
        if (resources[key] is SolidColorBrush brush && !brush.IsFrozen)
        {
            brush.Color = color;
            return;
        }

        resources[key] = new SolidColorBrush(color);
    }
}
