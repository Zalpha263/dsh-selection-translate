using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DshSelectionHelper.UI;

internal sealed record ThemePalette(
    bool IsDark,
    Color CardBackground,
    Color CardBorder,
    Color PrimaryText,
    Color SecondaryText,
    Color Accent,
    Color AccentForeground,
    Color AccentHover,
    Color AccentPressed,
    Color HoverSurface,
    Color PressedSurface,
    Color SurfaceBackground,
    Color SurfaceBorder,
    Color ErrorText,
    Color ErrorSurface,
    Color WarningText,
    Color WarningSurface,
    Color WarningBorder,
    Color OriginalBackground,
    Color OriginalBorder,
    Color LinkText,
    Color ShadowColor,
    double ShadowOpacity)
{
    public static ThemePalette Light { get; } = new(
        IsDark: false,
        CardBackground: Color.FromRgb(0xFF, 0xFF, 0xFF),
        CardBorder: Color.FromRgb(0xE4, 0xE7, 0xEC),
        PrimaryText: Color.FromRgb(0x10, 0x18, 0x28),
        SecondaryText: Color.FromRgb(0x66, 0x70, 0x85),
        Accent: Color.FromRgb(0x25, 0x63, 0xEB),
        AccentForeground: Color.FromRgb(0xFF, 0xFF, 0xFF),
        AccentHover: Color.FromRgb(0x1D, 0x4E, 0xD8),
        AccentPressed: Color.FromRgb(0x1E, 0x40, 0xAF),
        HoverSurface: Color.FromRgb(0xF2, 0xF4, 0xF7),
        PressedSurface: Color.FromRgb(0xE4, 0xE7, 0xEC),
        SurfaceBackground: Color.FromRgb(0xF8, 0xFA, 0xFC),
        SurfaceBorder: Color.FromRgb(0xEE, 0xF2, 0xF6),
        ErrorText: Color.FromRgb(0xB4, 0x23, 0x18),
        ErrorSurface: Color.FromRgb(0xFE, 0xF3, 0xF2),
        WarningText: Color.FromRgb(0x93, 0x37, 0x0D),
        WarningSurface: Color.FromRgb(0xFF, 0xFA, 0xEB),
        WarningBorder: Color.FromRgb(0xFE, 0xDF, 0x89),
        OriginalBackground: Color.FromRgb(0xF9, 0xFA, 0xFB),
        OriginalBorder: Color.FromRgb(0xEA, 0xEC, 0xF0),
        LinkText: Color.FromRgb(0x34, 0x5B, 0xA8),
        ShadowColor: Colors.Black,
        ShadowOpacity: 0.22);

    public static ThemePalette Dark { get; } = new(
        IsDark: true,
        CardBackground: Color.FromRgb(0x1B, 0x21, 0x30),
        CardBorder: Color.FromRgb(0x30, 0x3A, 0x4D),
        PrimaryText: Color.FromRgb(0xF2, 0xF4, 0xF7),
        SecondaryText: Color.FromRgb(0x9A, 0xA4, 0xB2),
        Accent: Color.FromRgb(0x4F, 0x8D, 0xF7),
        AccentForeground: Color.FromRgb(0xFF, 0xFF, 0xFF),
        AccentHover: Color.FromRgb(0x3B, 0x82, 0xF6),
        AccentPressed: Color.FromRgb(0x25, 0x63, 0xEB),
        HoverSurface: Color.FromRgb(0x26, 0x30, 0x44),
        PressedSurface: Color.FromRgb(0x30, 0x3C, 0x54),
        SurfaceBackground: Color.FromRgb(0x13, 0x1A, 0x27),
        SurfaceBorder: Color.FromRgb(0x2A, 0x34, 0x47),
        ErrorText: Color.FromRgb(0xFD, 0xA2, 0x9B),
        ErrorSurface: Color.FromRgb(0x3B, 0x1D, 0x24),
        WarningText: Color.FromRgb(0xFE, 0xC8, 0x4B),
        WarningSurface: Color.FromRgb(0x3A, 0x2C, 0x14),
        WarningBorder: Color.FromRgb(0x61, 0x4B, 0x1B),
        OriginalBackground: Color.FromRgb(0x16, 0x1E, 0x2C),
        OriginalBorder: Color.FromRgb(0x2A, 0x34, 0x47),
        LinkText: Color.FromRgb(0x9D, 0xBC, 0xF8),
        ShadowColor: Colors.Black,
        ShadowOpacity: 0.48);

    public static ThemePalette Current()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            if (value is int light)
            {
                return light == 0 ? Dark : Light;
            }
        }
        catch
        {
            // Registry access can be unavailable in constrained environments.
        }

        return Light;
    }

    public void ApplyTo(Window window)
    {
        Set(window, "CardBackground", CardBackground);
        Set(window, "CardBorder", CardBorder);
        Set(window, "PrimaryText", PrimaryText);
        Set(window, "SecondaryText", SecondaryText);
        Set(window, "Accent", Accent);
        Set(window, "AccentForeground", AccentForeground);
        Set(window, "AccentHover", AccentHover);
        Set(window, "AccentPressed", AccentPressed);
        Set(window, "HoverSurface", HoverSurface);
        Set(window, "PressedSurface", PressedSurface);
        Set(window, "SurfaceBackground", SurfaceBackground);
        Set(window, "SurfaceBorder", SurfaceBorder);
        Set(window, "ErrorText", ErrorText);
        Set(window, "ErrorSurface", ErrorSurface);
        Set(window, "WarningText", WarningText);
        Set(window, "WarningSurface", WarningSurface);
        Set(window, "WarningBorder", WarningBorder);
        Set(window, "OriginalBackground", OriginalBackground);
        Set(window, "OriginalBorder", OriginalBorder);
        Set(window, "LinkText", LinkText);
    }

    private static void Set(Window window, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        window.Resources[key] = brush;
    }
}
