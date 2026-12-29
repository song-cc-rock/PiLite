using System.Windows;
using System.Windows.Media;
using System.Windows.Data;
using Microsoft.Win32;

namespace PiLite;

internal static class Theme
{
    public const string System = "跟随系统";
    public static string Current { get; private set; } = System;

    internal record Palette(string Name, string Surface, string Ink, string Muted, string Line, string Accent, string Paper);
    public static readonly Palette[] Palettes =
    [
        new("浅色", "#FFFFFF", "#1A1A1A", "#5E6673", "#E0E0E0", "#245BCE", "#F5F5F5"),
        new("雾青", "#F4F8F7", "#202E2B", "#52685F", "#AFC4BA", "#1E6559", "#E9F0EE"),
        new("丁香", "#F8F6FC", "#2B2635", "#625873", "#C4B8D8", "#6A43A8", "#EFEBF6"),
        new("暖沙", "#FAF6EE", "#2E2A22", "#665B4B", "#CDBFA6", "#7A4F10", "#F1EBDF"),
        new("蔷薇", "#FCF7F8", "#34282E", "#705B65", "#CDB5BF", "#914360", "#F3EDEF"),
        new("深色", "#1A1A1A", "#E8E8E8", "#A4A4A4", "#454545", "#A4C2F4", "#242424"),
        new("松夜", "#19201F", "#E6EDE8", "#AFC2B5", "#4A5F52", "#ACCCB7", "#212B28"),
        new("暮紫", "#1E1A24", "#EBE6F0", "#B5ABC3", "#54496A", "#CDB4F0", "#26212E"),
        new("余烬", "#1F1A16", "#EDE4DA", "#BBA996", "#5A4A3D", "#E8B27A", "#28211C"),
        new("岩蓝", "#161B26", "#E3E8F2", "#A7B1C5", "#435069", "#8CCFE0", "#1D2331"),
        new("高对比浅色", "#FFFFFF", "#000000", "#2E2E2E", "#5C5C5C", "#0034A0", "#F3F3F3"),
        new("高对比深色", "#000000", "#FFFFFF", "#D6D6D6", "#A3A3A3", "#FFD60A", "#0F0F0F"),
        new("Zenburn", "#3F3F3F", "#DCDCCC", "#C6C6B6", "#6F6F6F", "#F0DFAF", "#383838")
    ];

    // XAML 和已生成的对话、文件预览共用画刷，换色时保留选区和滚动位置。
    static SolidColorBrush Register(string key)
    {
        var brush = new SolidColorBrush();
        // 应用级资源会冻结普通画刷，XAML 通过绑定读取同一个颜色源。
        var resource = new SolidColorBrush();
        BindingOperations.SetBinding(resource, SolidColorBrush.ColorProperty, new Binding("Color") { Source = brush });
        Application.Current.Resources[key] = resource;
        return brush;
    }

    public static readonly SolidColorBrush Surface = Register(nameof(Surface)), Ink = Register(nameof(Ink)),
        Muted = Register(nameof(Muted)), Line = Register(nameof(Line)), Paper = Register(nameof(Paper)),
        Accent = Register(nameof(Accent)), OnAccent = Register(nameof(OnAccent)), Hover = Register(nameof(Hover)),
        Selected = Register(nameof(Selected)), Success = Register(nameof(Success)), SuccessBg = Register(nameof(SuccessBg)),
        Danger = Register(nameof(Danger)), DangerBg = Register(nameof(DangerBg)), Warning = Register(nameof(Warning));

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static Color Tint(Color background, Color foreground, double amount)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Mix(background.R, foreground.R), Mix(background.G, foreground.G), Mix(background.B, foreground.B));
    }

    public static void Apply(string name)
    {
        var palette = Palettes.FirstOrDefault(p => p.Name == name);
        Current = palette?.Name ?? System;
        if (palette == null)
        {
            const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            bool dark = Registry.GetValue(key, "AppsUseLightTheme", 1) is 0;
            palette = Palettes.Single(p => p.Name == (dark ? "深色" : "浅色"));
        }
        Surface.Color = Parse(palette.Surface);
        Ink.Color = Parse(palette.Ink);
        Muted.Color = Parse(palette.Muted);
        Line.Color = Parse(palette.Line);
        Accent.Color = Parse(palette.Accent);
        Paper.Color = Parse(palette.Paper);
        bool isDark = Surface.Color.G < Ink.Color.G;
        OnAccent.Color = isDark ? Colors.Black : Colors.White;
        Hover.Color = Tint(Paper.Color, Ink.Color, .05);
        Selected.Color = Tint(Paper.Color, Ink.Color, .10);
        Success.Color = Parse(isDark ? "#90D9AB" : "#126331");
        Danger.Color = Parse(isDark ? "#FFA19B" : "#B32323");
        Warning.Color = Parse(isDark ? "#FFB670" : "#A84B08");
        SuccessBg.Color = Tint(Surface.Color, Success.Color, .06);
        DangerBg.Color = Tint(Surface.Color, Danger.Color, .08);
    }
}
