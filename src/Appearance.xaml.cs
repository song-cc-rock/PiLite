using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal partial class Appearance : UserControl
{
    static readonly FontFamily DefaultFace = (FontFamily)Application.Current.FindResource("UIFont");
    static readonly FontFamily DefaultMono = (FontFamily)Application.Current.FindResource("MonoFont");

    internal void LoadFonts(FontSettings fonts)
    {
        Face.Text = fonts.Face;
        FaceWeight.Value = fonts.FaceWeight;
        Mono.Text = fonts.Mono;
        MonoWeight.Value = fonts.MonoWeight;
        SizeSlider.Value = fonts.Size;
        WidthSlider.Value = fonts.Width;
    }

    internal FontSettings SelectedFonts => new(Face.Text.Trim(), (int)FaceWeight.Value,
        Mono.Text.Trim(), (int)MonoWeight.Value, (int)SizeSlider.Value, (int)WidthSlider.Value);

    // 只接受本机字体名，避免把用户输入当作外部字体文件地址。
    static FontFamily Family(string names, FontFamily fallback) =>
        string.IsNullOrWhiteSpace(names) || names.IndexOfAny([':', '/', '\\', '#']) >= 0
            ? fallback : new FontFamily(names.Trim() + ", " + fallback.Source);

    internal static T Monospace<T>(T element) where T : FrameworkElement
    {
        element.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        element.SetResourceReference(Control.FontWeightProperty, "MonoWeight");
        return element;
    }

    internal static void ApplyFonts(FontSettings fonts)
    {
        var resources = Application.Current.Resources;
        resources["UIFont"] = Family(fonts.Face, DefaultFace);
        resources["MonoFont"] = Family(fonts.Mono, DefaultMono);
        resources["UIWeight"] = FontWeight.FromOpenTypeWeight(Math.Clamp(fonts.FaceWeight, 100, 600));
        resources["MonoWeight"] = FontWeight.FromOpenTypeWeight(Math.Clamp(fonts.MonoWeight, 100, 600));
        resources["ChatSize"] = (double)Math.Clamp(fonts.Size, 12, 24);
        double width = Math.Clamp(fonts.Width, 820, 1400);
        resources["ChatWidth"] = width;
        resources["BubbleWidth"] = width * 690 / 820;
    }

    public Appearance()
    {
        InitializeComponent();
        SystemTheme.IsChecked = Theme.Current == Theme.System;
        foreach (var palette in Theme.Palettes)
        {
            var button = new RadioButton
            {
                Tag = palette.Name, IsChecked = Theme.Current == palette.Name,
                Background = new SolidColorBrush(Theme.Parse(palette.Surface)),
                Foreground = new SolidColorBrush(Theme.Parse(palette.Accent))
            };
            button.SetResourceReference(ContentControl.ContentProperty, palette.Name);
            (Colors.Children.Count < 10 ? Colors : OtherColors).Children.Add(button);
        }
    }

    void Preview(object sender, RoutedEventArgs e) =>
        Theme.Apply(sender == SystemTheme ? Theme.System : (string)((RadioButton)sender).Tag);

    void ChangeFace(object sender, TextChangedEventArgs e)
    {
        var input = (TextBox)sender;
        input.FontFamily = Family(input.Text, input == Mono ? DefaultMono : DefaultFace);
    }

    void Weight(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized) return;
        var level = (int)e.NewValue;
        (sender == FaceWeight ? Face : Mono).FontWeight = FontWeight.FromOpenTypeWeight(level);
        (sender == FaceWeight ? FaceLabel : MonoLabel).SetResourceReference(TextBlock.TextProperty, level switch
        {
            100 => "极细", 200 => "特细", 300 => "细体", 500 => "中等", 600 => "半粗", _ => "字重常规"
        });
    }

    void Reset(object sender, RoutedEventArgs e)
    {
        var slider = (Slider)((Button)sender).Tag;
        if (slider == FaceWeight) Face.Clear();
        if (slider == MonoWeight) Mono.Clear();
        slider.Value = slider == SizeSlider ? 14 : slider == WidthSlider ? 820 : 400;
    }
}
