using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;

namespace PiLite;

internal sealed class CodeHighlighting(IHighlightingDefinition syntax) : HighlightingColorizer(syntax)
{
    static readonly IHighlightingDefinition Yaml = LoadYaml();

    public static void Apply(TextEditor editor, string extension)
    {
        editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
        extension = extension switch
        {
            ".ts" or ".tsx" or ".jsx" or ".mjs" or ".cjs" or ".mts" or ".cts" => ".js",
            ".vue" => ".html",
            ".jsonc" => ".json",
            ".svg" => ".xml",
            ".markdown" => ".md",
            _ => extension
        };
        var syntax = extension is ".yaml" or ".yml" ? Yaml : HighlightingManager.Instance.GetDefinitionByExtension(extension);
        if (syntax != null) editor.TextArea.TextView.LineTransformers.Add(new CodeHighlighting(syntax));
    }

    // 复用主题画刷，切换配色时保留光标、选区和撤销记录。
    protected override void ApplyColorToElement(VisualLineElement element, HighlightingColor color)
    {
        element.TextRunProperties.SetForegroundBrush(color.Name switch
        {
            "Comment" or "DocComment" => Theme.Muted,
            "String" or "Char" or "Character" or "Regex" or "AttributeValue" => Theme.Danger,
            "Digits" or "Number" or "NumberLiteral" or "Bool" or "TrueFalse" or "JavaScriptLiterals" or "Null" => Theme.Warning,
            "Punctuation" or "Colon" or "CurlyBraces" or "StringInterpolation" => Theme.Ink,
            "MethodCall" or "MethodName" or "FunctionCall" => Theme.Success,
            _ => Theme.Accent
        });
    }

    static IHighlightingDefinition LoadYaml()
    {
        using var reader = XmlReader.Create(new StringReader("""
            <SyntaxDefinition name="YAML" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
              <Color name="Key" foreground="Blue"/><Color name="String" foreground="Red"/>
              <Color name="Number" foreground="Orange"/><Color name="Comment" foreground="Gray"/>
              <RuleSet>
                <Rule color="Key">^\s*(?:-\s+)?[\w.-]+(?=:(?:\s|$))</Rule>
                <Rule color="String">"(?:\\.|[^"\\])*"|'(?:''|[^'])*'</Rule>
                <Rule color="Comment">(?&lt;!\S)\#.*</Rule>
                <Rule color="Number">(?&lt;!\S)(?i:true|false|null|[-+]?\d+(?:\.\d+)?)(?=$|[\s,\]}])</Rule>
              </RuleSet>
            </SyntaxDefinition>
            """));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
