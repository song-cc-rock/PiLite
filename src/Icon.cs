using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;

namespace PiLite;

public sealed class Icon : Viewbox
{
    internal static string FileKind(string path)
    {
        var name = Path.GetFileName(path).ToLowerInvariant();
        if (name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal)) return "env";
        if (name == "dockerfile" || name.StartsWith("dockerfile.", StringComparison.Ordinal)) return "docker";
        if (name is ".gitignore" or ".gitattributes" or ".gitmodules") return "git";
        if (name is ".eslintrc" or ".eslintrc.js" or ".eslintrc.json" or ".eslintrc.yml" or "eslint.config.js" or "eslint.config.mjs") return "eslint";
        if (name is "license" or "license.txt" or "license.md") return "license";
        if (name == "package-lock.json") return "npmLock";
        if (name == "bun.lock") return "bunLock";
        if (name == "pnpm-lock.yaml") return "lock";
        var ext = Path.GetExtension(name);
        if (ext is ".ts" or ".js" or ".mjs" or ".cjs")
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            if (stem == "next.config") return "next";
            if (stem.EndsWith(".config", StringComparison.Ordinal)) return "config";
        }
        return ext switch
        {
            ".ts" => "typescript", ".tsx" => "tsx", ".js" or ".mjs" or ".cjs" => "javascript", ".jsx" => "jsx",
            ".json" or ".jsonl" => "json", ".css" or ".less" => "css", ".scss" => "sass",
            ".html" or ".htm" => "html", ".md" or ".mdx" or ".markdown" => "markdown",
            ".yaml" or ".yml" => "yaml", ".toml" => "toml", ".lock" => "lock",
            ".ps1" or ".psm1" or ".psd1" => "powershell", ".nsi" or ".nsh" => "package",
            ".cs" or ".csx" => "csharp", ".xaml" or ".axaml" => "markup", ".csproj" or ".sln" => "project",
            ".sh" or ".bash" or ".zsh" or ".fish" => "bash", ".py" => "python", ".rs" => "rust", ".go" => "go",
            ".sql" => "database", ".graphql" or ".gql" => "graphql", ".tf" or ".hcl" => "terraform",
            ".docx" => "word", ".pdf" => "pdf", _ => "file"
        };
    }

    const string Box = "M6 2H18Q22 2 22 6V18Q22 22 18 22H6Q2 22 2 18V6Q2 2 6 2Z ";
    const string Shield = "M2 2H22L20 19L12 22L4 19Z ";
    const string Hex = "M7 4H17L22 12L17 20H7L2 12Z ";
    const string LetterS = "M19 12Q18 10 16 11C12 14 21 14 19 17Q17 20 15 17";
    static readonly Dictionary<string, string> FileSymbols = new()
    {
        { "file", "M7 2H13L20 9V19Q20 22 17 22H7Q4 22 4 19V5Q4 2 7 2Z M13 2V7Q13 9 15 9H20 M8 13H16 M8 17H13" },
        { "folder", "M5 4H9Q10 4 11 5L13 7H19Q22 7 22 10V17Q22 20 19 20H5Q2 20 2 17V7Q2 4 5 4Z M2 10H22" },
        { "folderOpen", "M2 17V7Q2 4 5 4H9Q10 4 11 5L13 7H19Q21 7 21 9 M2 17L4 12Q4.5 11 6 11H21Q23 11 22.5 13L20.5 18Q20 20 18 20H5Q2 20 2 17Z" },
        { "powershell", "M6 4H21Q23 4 22 7L19 18Q18.5 20 17 20H3Q1 20 2 17L5 6Q5.5 4 6 4Z M9 8L13 12L7 16 M13 16H16" },
        { "package", "M12 2L21 7V17L12 22L3 17V7Z M3 7L12 12L21 7 M12 12V22 M7.5 4.5L16.5 9.5" },
        { "license", "M8 15L6 22L12 19L18 22L16 15 M12 2A7 7 0 1 0 12 16A7 7 0 1 0 12 2 M9 9L11 11L15 7" },
        { "csharp", "M10 6C-1 1 -1 23 10 18 M15 6L13 18 M20 6L18 18 M12 10H22 M11 14H21" },
        { "markup", "M7 6L2 12L7 18 M17 6L22 12L17 18 M14 4L10 20" },
        { "project", "M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z" },
        { "env", Box + "M8 6V8 M8 12V18 M16 6V12 M16 16V18 M6 10A2 2 0 1 0 10 10A2 2 0 1 0 6 10 M14 14A2 2 0 1 0 18 14A2 2 0 1 0 14 14" },
        { "typescript", Box + "M7 11H13 M10 11V18 " + LetterS },
        { "javascript", Box + "M12 11V16Q12 20 8 17 " + LetterS },
        { "config", Hex + "M9 12A3 3 0 1 0 15 12A3 3 0 1 0 9 12Z" },
        { "eslint", Hex + "M9 10L12 8L15 10V14L12 16L9 14Z" },
        { "json", "M7 4Q4 4 4 7V9Q4 12 1 12Q4 12 4 15V17Q4 20 7 20 M17 4Q20 4 20 7V9Q20 12 23 12Q20 12 20 15V17Q20 20 17 20 M8 14H8.5 M12 14H12.5 M16 14H16.5" },
        { "git", "M12 1L23 12L12 23L1 12Z M8 5L10 7 M12 9L15 12 M11 10V15 M9 8A2 2 0 1 0 13 8A2 2 0 1 0 9 8 M9 17A2 2 0 1 0 13 17A2 2 0 1 0 9 17 M15 13A1.5 1.5 0 1 0 18 13A1.5 1.5 0 1 0 15 13" },
        { "html", Shield + "M17 7H7L8 11H16L15.5 15L12 16.5L8 15" },
        { "css", Shield + "M7 7H17L16 11H9 M16 11L15 15L12 16.5L8 15" },
        { "toml", "M6 2H3V22H6 M18 2H21V22H18 M7 9V6H17V9 M12 6V18" },
        { "markdown", "M2 18V6L7 13L12 6V18 M18 6V18 M14 14L18 18L22 14" },
        { "yaml", "M3 5H14 M6 12H17 M9 19H21 M18 5H21 M3 12H3.2 M6 19H6.2" },
        { "bash", Box + "M6 8L10 12L6 16 M12 16H18" },
        { "database", "M3 6C3 0 21 0 21 6S3 12 3 6V18C3 24 21 24 21 18V6 M3 12C3 18 21 18 21 12" },
        { "lock", "M4 10H20V21H4Z M7 10V7A5 5 0 0 1 17 7V10 M12 14V17" },
        { "npmLock", "M1 7H23V16H13V19H8V16H1Z M5 11V13 M9 11H12V14 M16 11H19V13" },
        { "bunLock", "M2 13Q2 8 9 6L12 3L16 6Q22 8 22 13Q22 20 12 20T2 13Z M7 12V13 M17 12V13 M10 15Q12 17 14 15" },
        { "next", "M2 12A10 10 0 1 0 22 12A10 10 0 1 0 2 12 M8 17V7L19 20 M16 7V12" },
        { "docker", "M1 12H17Q19 12 20 7L23 10L20 12Q17 20 9 20Q3 20 1 12 M4 12V8H16V12 M8 12V4H12V12" },
        { "tsx", "M6 12C6 -2 18 -2 18 12S6 26 6 12Z M2 12C2 6 22 6 22 12S2 18 2 12Z M11 12H13" },
        { "jsx", "M5 5C10 0 24 14 19 19S0 10 5 5Z M5 19C0 14 14 0 19 5S10 24 5 19Z M11 12H13" },
        { "python", "M7 8V5Q7 2 12 2T17 5V10Q17 12 14 12H10Q7 12 7 15V17 M17 16V19Q17 22 12 22T7 19 M12 8H5Q2 8 2 12V16H7 M12 16H19Q22 16 22 12V8H17 M10 5H10.3 M14 19H14.3" },
        { "rust", "M2 12A10 10 0 1 0 22 12A10 10 0 1 0 2 12 M8 17V7H13A3 3 0 0 1 13 13H8 M12 13L16 17" },
        { "go", "M1 9H5 M2 12H4 M13 9C8 4 3 16 9 17Q12 17 13 12H10 M15 12C17 3 24 7 22 12S14 20 15 12Z" },
        { "graphql", "M12 2L21 7V17L12 22L3 17V7Z M12 2L3 17H21Z" },
        { "terraform", "M2 3L8 6V12L2 9Z M10 6L16 9V15L10 12Z M10 14L16 17V23L10 20Z M18 9L23 6V12L18 15Z" },
        { "word", Box + "M5 7L8 17L12 9L16 17L19 7" },
        { "pdf", "M4 2H14L20 8V22H4Z M7 17C18 8 9 2 11 10S23 13 15 13S4 21 7 17Z" },
        { "sass", "M4 9C7 0 25 1 19 9S8 4 13 7Q17 15 7 20C1 21 5 14 12 14Q19 14 21 18" }
    };

    static readonly Dictionary<string, string> Symbols = new()
    {
        { "plus", "M5 12H19 M12 5V19" },
        { "pin", "M6 3H18V5L16 7V12L20 15V17H4V15L8 12V7L6 5Z M12 17V22" },
        { "unpin", "M3 3L21 21 M9 3H18V5L16 7V12 M8 9V12L4 15V17H14 M12 17V22" },
        { "archive", "M4 4H20Q22 4 22 6V7Q22 9 20 9H4Q2 9 2 7V6Q2 4 4 4Z M4 9V18Q4 21 7 21H17Q20 21 20 18V9 M9.5 13.5H14.5" },
        { "restore", "M3 4H21V9H3Z M5 9V20H19V9 M9 15L12 12L15 15 M12 12V18" },
        { "chat", "M3 20V5Q3 3 5 3H19Q21 3 21 5V15Q21 17 19 17H7Z" },
        { "fork", "M5 9A3 3 0 1 1 5 3A3 3 0 1 1 5 9 M19 9A3 3 0 1 1 19 3A3 3 0 1 1 19 9 M5 9Q5 13 12 13T19 9 M12 13V16 M12 22A3 3 0 1 1 12 16A3 3 0 1 1 12 22" },
        { "chevUp", "M6 15L12 9L18 15" },
        { "read", "M7 12A5 5 0 1 0 17 12A5 5 0 1 0 7 12Z" },
        { "unread", "M8 12A4 4 0 1 0 16 12A4 4 0 1 0 8 12Z M10 12H14 M10 10H14 M10 14H14" },
        { "terminal", "M3 5L10 12L3 19 M12 19H21" },
        { "monitor", "M4 3H20Q22 3 22 5V15Q22 17 20 17H4Q2 17 2 15V5Q2 3 4 3Z M12 17V21 M8 21H16" },
        { "sun", "M16 12A4 4 0 1 1 8 12A4 4 0 1 1 16 12Z M12 2V4 M12 20V22 M2 12H4 M20 12H22 M5 5L6.5 6.5 M17.5 17.5L19 19 M5 19L6.5 17.5 M17.5 6.5L19 5" },
        { "moon", "M21 13A9 9 0 1 1 11 3A7 7 0 0 0 21 13Z" },
        { "upload", "M12 15V3 M7 8L12 3L17 8 M3 15V19Q3 21 5 21H19Q21 21 21 19V15" },
        { "eye", "M1 12Q12 -4 23 12Q12 28 1 12Z M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z" },
        { "changes", "M2 12H9 M15 12H22 M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z" },
        { "tree", "M5 3V17Q5 19 7 19H14 M5 8H14 M20 8A3 3 0 1 1 14 8A3 3 0 1 1 20 8Z M20 19A3 3 0 1 1 14 19A3 3 0 1 1 20 19Z" },
        { "list", "M3 5H4 M9 5H21 M3 12H4 M9 12H21 M3 19H4 M9 19H21" },
        { "more", "M3.5 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0Z M11 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0Z M18.5 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0Z" },
        { "mentionPath", "M10 12A3 3 0 1 1 4 12A3 3 0 1 1 10 12Z M10 9V13Q10 15 12 15Q14 15 14 12A6.5 6.5 0 1 0 10 18 M17 10H23 M17 14H21" },
        { "trash", "M3 6H21 M9 6V3H15V6 M5 6L6 21H18L19 6 M10 10V17 M14 10V17" },
        { "reveal", "M11 19H4Q2 19 2 17V6Q2 4 4 4H9L12 7H20Q22 7 22 9V14 M12 11L21 20 M15 20H21V14" },
        { "activity", "M3 3V21H21 M8 16V11 M13 16V5 M18 16V8" },
        { "search", "M18.5 10.5A8 8 0 1 1 2.5 10.5A8 8 0 1 1 18.5 10.5Z M16.2 16.2L21.5 21.5" },
        { "panel", "M5 3H19Q21 3 21 5V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 5 3Z M9 3V21" },
        { "panelRight", "M5 3H19Q21 3 21 5V19Q21 21 19 21H5Q3 21 3 19V5Q3 3 5 3Z M15 3V21" },
        { "bot", "M5 7H19Q21 7 21 9V18Q21 20 19 20H5Q3 20 3 18V9Q3 7 5 7Z M12 7V3H9 M1 12V15 M23 12V15 M8 12V13 M16 12V13 M9 16H15" },
        { "document", "M6 2H14L20 8V20Q20 22 18 22H6Q4 22 4 20V4Q4 2 6 2Z M14 2V8H20 M8 12H16 M8 16H14" },
        { "refresh", "M21 4V10H15 M21 10A9 9 0 1 0 20.6 15" },
        { "collapseAll", "M3 16V5Q3 3 5 3H16 M9 7H19Q21 7 21 9V19Q21 21 19 21H9Q7 21 7 19V9Q7 7 9 7Z M11 14H17" },
        { "folderPlus", "M2 7V6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z M9 13H15 M12 10V16" },
        { "chevDown", "M6 9L12 15L18 9" },
        { "chevRight", "M9 6L15 12L9 18" },
        { "copy", "M9 8H19Q21 8 21 10V19Q21 21 19 21H10Q8 21 8 19V10Q8 8 9 8Z M5 16Q3 16 3 14V5Q3 3 5 3H14Q16 3 16 5" },
        { "branchTag", "M3 12L12 3H21V12L12 21Z M17 7A1 1 0 1 0 19 7A1 1 0 1 0 17 7" },
        { "branch", "M6 3V16 M9 19A3 3 0 1 1 3 19A3 3 0 1 1 9 19Z M21 5A3 3 0 1 1 15 5A3 3 0 1 1 21 5Z M18 8C18 15 10 11 7 16" },
        { "chip", "M7 5H17Q19 5 19 7V17Q19 19 17 19H7Q5 19 5 17V7Q5 5 7 5Z M9 9H15V15H9Z M9 2V5 M15 2V5 M9 19V22 M15 19V22 M2 9H5 M2 15H5 M19 9H22 M19 15H22" },
        { "layers", "M2 7L12 2L22 7L12 12Z M2 12L12 17L22 12 M2 17L12 22L22 17" },
        { "settings", "M10 2H14L15 4.5L17 5.7L19.7 5.3L21.7 8.7L20 11V13L21.7 15.3L19.7 18.7L17 18.3L15 19.5L14 22H10L9 19.5L7 18.3L4.3 18.7L2.3 15.3L4 13V11L2.3 8.7L4.3 5.3L7 5.7L9 4.5Z M12 8.5A3.5 3.5 0 1 1 12 15.5A3.5 3.5 0 1 1 12 8.5Z" },
        { "paperclip", "M21.5 10L11 20.5A5.5 5.5 0 0 1 3.2 12.7L13.2 2.7A3.8 3.8 0 0 1 18.6 8.1L9 17.7A2 2 0 0 1 6.2 14.9L15 6.1" },
        { "arrowRight", "M4 12H20 M13 5L20 12L13 19" },
        { "info", "M12 2A10 10 0 1 1 12 22A10 10 0 1 1 12 2Z M12 7V7.3 M11 11H12V17 M10.5 17H13.5" },
        { "external", "M13 3H21V11 M21 3L11 13 M9 4H5Q3 4 3 6V19Q3 21 5 21H18Q20 21 20 19V15" },
        { "globe", "M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12 M2 12H22 M12 2C6 7 6 17 12 22C18 17 18 7 12 2" },
        { "arrowUp", "M12 21V3 M5 10L12 3L19 10" },
        { "arrowDown", "M12 3V21 M5 14L12 21L19 14" },
        { "context", "M3 21V12A9 9 0 0 1 21 12V21Z" },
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
        set
        {
            field = value;
            shape.StrokeThickness = FileSymbols.TryGetValue(value, out var path) ? 1.75
                : value is "arrowUp" or "arrowDown" or "context" ? 2.8 : 2;
            shape.Data = Geometry.Parse(path ?? Symbols[value]);
        }
    } = "";
}
