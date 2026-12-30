using System.Windows;
using System.Windows.Controls;

namespace PiLite;

internal partial class LinkCard : UserControl
{
    internal LinkCard(LinkTarget target, string label, string? path)
    {
        InitializeComponent();
        if (target.Web is { } web)
            Host.Text = web.IdnHost + (web.IsDefaultPort ? "" : ":" + web.Port);
        else
        {
            Host.Text = Path.GetFileName(target.Address.TrimEnd('\\'));
            Glyph.Kind = Icon.FileKind(target.Address);
            Arrow.Kind = "panelRight";
        }
        Title.Text = label.Trim().ReplaceLineEndings(" ");
        Address.Text = (path ?? target.Address) + target.Suffix;
        Address.ToolTip = Address.Text;
        if (Title.Text == Address.Text || Title.Text == Host.Text || Title.Text.Length == 0) Title.Visibility = Visibility.Collapsed;
        Open.ToolTip = UiLanguage.T(target.Web != null ? "在默认浏览器中打开" : "在 PiLite 中打开");
    }
}
