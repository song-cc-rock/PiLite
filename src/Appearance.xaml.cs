using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal partial class Appearance : UserControl
{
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
        input.FontFamily = string.IsNullOrWhiteSpace(input.Text)
            ? (FontFamily)FindResource(input == Mono ? "MonoFont" : "UIFont")
            : new FontFamily(input.Text);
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
