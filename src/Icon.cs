using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace PiLite;

public sealed class Icon : Viewbox
{
    static readonly Dictionary<string, string> Symbols = new()
    {
        { "plus", "M5 12H19 M12 5V19" },
        { "terminal", "M3 5L10 12L3 19 M12 19H21" },
        { "monitor", "M4 3H20Q22 3 22 5V15Q22 17 20 17H4Q2 17 2 15V5Q2 3 4 3Z M12 17V21 M8 21H16" },
        { "sun", "M16 12A4 4 0 1 1 8 12A4 4 0 1 1 16 12Z M12 2V4 M12 20V22 M2 12H4 M20 12H22 M5 5L6.5 6.5 M17.5 17.5L19 19 M5 19L6.5 17.5 M17.5 6.5L19 5" },
        { "moon", "M21 13A9 9 0 1 1 11 3A7 7 0 0 0 21 13Z" },
        { "upload", "M12 15V3 M7 8L12 3L17 8 M3 15V19Q3 21 5 21H19Q21 21 21 19V15" },
        { "eye", "M1 12Q12 -4 23 12Q12 28 1 12Z M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z" },
        { "changes", "M2 12H9 M15 12H22 M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z" },
        { "folderOpen", "M2 18V6Q2 4 4 4H9L12 7H19Q21 7 21 9 M4 20Q2 20 2 18L5 11H23L20 19Q19.5 20 18 20Z" },
        { "more", "M4 12H5 M11.5 12H12.5 M19 12H20" },
        { "mentionPath", "M10 12A3 3 0 1 1 4 12A3 3 0 1 1 10 12Z M10 9V13Q10 15 12 15Q14 15 14 12A6.5 6.5 0 1 0 10 18 M17 10H23 M17 14H21" },
        { "trash", "M3 6H21 M9 6V3H15V6 M5 6L6 21H18L19 6 M10 10V17 M14 10V17" },
        { "reveal", "M11 19H4Q2 19 2 17V6Q2 4 4 4H9L12 7H20Q22 7 22 9V14 M12 11L21 20 M15 20H21V14" },
        { "activity", "M3 3V21H21 M8 16V11 M13 16V5 M18 16V8" },
        { "search", "M18.5 10.5A8 8 0 1 1 2.5 10.5A8 8 0 1 1 18.5 10.5Z M16.2 16.2L21.5 21.5" },
        { "panel", "M5 3H19Q21 3 21 5V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 5 3Z M9 3V21" },
        { "panelRight", "M5 3H19Q21 3 21 5V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 5 3Z M15 3V21" },
        { "bot", "M5 7H19Q21 7 21 9V18Q21 20 19 20H5Q3 20 3 18V9Q3 7 5 7Z M12 7V3H9 M1 12V15 M23 12V15 M8 12V13 M16 12V13 M9 16H15" },
        { "document", "M6 2H14L20 8V20Q20 22 18 22H6Q4 22 4 20V4Q4 2 6 2Z M14 2V8H20 M8 12H16 M8 16H14" },
        { "toml", "M6 2H3V22H6 M18 2H21V22H18 M7 9V6H17V9 M12 6V18" },
        { "markdown", "M3 4H21Q23 4 23 6V18Q23 20 21 20H3Q1 20 1 18V6Q1 4 3 4Z M5 16V8L8 12L11 8V16 M17 8V16 M14 13L17 16L20 13" },
        { "refresh", "M21 4V10H15 M21 10A9 9 0 1 0 20.6 15" },
        { "folderPlus", "M2 7V6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z M9 13H15 M12 10V16" },
        { "chevDown", "M6 9L12 15L18 9" },
        { "chevRight", "M9 6L15 12L9 18" },
        { "copy", "M9 8H19Q21 8 21 10V19Q21 21 19 21H10Q8 21 8 19V10Q8 8 9 8Z M5 16Q3 16 3 14V5Q3 3 5 3H14Q16 3 16 5" },
        { "branch", "M6 3V16 M9 19A3 3 0 1 1 3 19A3 3 0 1 1 9 19Z M21 5A3 3 0 1 1 15 5A3 3 0 1 1 21 5Z M18 8C18 15 10 11 7 16" },
        { "folder", "M2 6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z" },
        { "chip", "M7 5H17Q19 5 19 7V17Q19 19 17 19H7Q5 19 5 17V7Q5 5 7 5Z M9 9H15V15H9Z M9 2V5 M15 2V5 M9 19V22 M15 19V22 M2 9H5 M2 15H5 M19 9H22 M19 15H22" },
        { "layers", "M2 7L12 2L22 7L12 12Z M2 12L12 17L22 12 M2 17L12 22L22 17" },
        { "settings", "M2 6H5 M11 6H22 M11 6A3 3 0 1 1 5 6A3 3 0 1 1 11 6Z M2 18H13 M19 18H22 M19 18A3 3 0 1 1 13 18A3 3 0 1 1 19 18Z" },
        { "paperclip", "M21.5 10L11 20.5A5.5 5.5 0 0 1 3.2 12.7L13.2 2.7A3.8 3.8 0 0 1 18.6 8.1L9 17.7A2 2 0 0 1 6.2 14.9L15 6.1" },
        { "arrowRight", "M4 12H20 M13 5L20 12L13 19" },
        { "lightbulb", "M9 17C9 13 5 13 5 9A7 7 0 1 1 19 9C19 13 15 13 15 17Z M9.5 20H14.5 M11 22H13" },
        { "compress", "M3 9H9V3 M15 3V9H21 M3 15H9V21 M15 21V15H21 M3 3L9 9 M15 9L21 3 M3 21L9 15 M15 15L21 21" },
        { "square", "M6 4H18Q20 4 20 6V18Q20 20 18 20H6Q4 20 4 18V6Q4 4 6 4Z" },
        { "edit", "M3 17L17 3L21 7L7 21H3Z M14 6L18 10 M12 21H21" },
        { "mention", "M16 12A4 4 0 1 1 8 12A4 4 0 1 1 16 12Z M16 8V12Q16 16 19 16Q22 16 22 12A10 10 0 1 0 18 20" },
        { "wrap", "M3 6H21 M3 12H18A3 3 0 0 1 18 18H14 M16 16L14 18L16 20 M3 18H7" },
        { "download", "M12 3V15 M7 10L12 15L17 10 M3 15V19Q3 21 5 21H19Q21 21 21 19V15" },
        { "save", "M3 3H17L21 7V21H3Z M8 3V9H16V3 M8 21V14H16V21" },
        { "expand", "M3 9V3H9 M15 3H21V9 M21 15V21H15 M9 21H3V15 M3 3L9 9 M15 9L21 3 M3 21L9 15 M15 15L21 21" },
        { "close", "M6 6L18 18 M6 18L18 6" },
        { "plug", "M8 3V8 M16 3V8 M5 8H19V12A7 7 0 0 1 5 12Z M12 19V22" },
        { "server", "M4 3H20Q22 3 22 5V8Q22 10 20 10H4Q2 10 2 8V5Q2 3 4 3Z M4 14H20Q22 14 22 16V19Q22 21 20 21H4Q2 21 2 19V16Q2 14 4 14Z M6 6.5H6.1 M10 6.5H17 M6 17.5H6.1 M10 17.5H17" }
    };

    readonly ShapePath shape = new()
    {
        Width = 24, Height = 24, Stroke = Theme.Muted,
        StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
    };

    public Icon()
    {
        Width = Height = 14;
        Child = shape;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public Brush Stroke { get => shape.Stroke; set => shape.Stroke = value; }

    public string Kind
    {
        get;
        set { field = value; shape.Data = Geometry.Parse(Symbols[value]); }
    } = "";
}
