using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PiLite;

internal partial class Appearance : UserControl
{
    public Appearance() => InitializeComponent();

    void Preview(object sender, RoutedEventArgs e)
    {
        var theme = (RadioButton)sender;
        Sample.Background = theme == SystemTheme ? Brushes.White : theme.Background;
        TextElement.SetForeground(Sample, theme.Foreground);
        Resources["Accent"] = theme == SystemTheme ? new SolidColorBrush(Color.FromRgb(36, 91, 213)) : theme.Foreground;
        Resources["Caption"] = theme == SystemTheme ? FindResource("Muted") : theme.Foreground;
    }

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
        (sender == FaceWeight ? FaceLabel : MonoLabel).Text = level switch
        {
            100 => "极细", 200 => "特细", 300 => "细体", 500 => "中等", 600 => "半粗", _ => "常规"
        };
    }

    void Reset(object sender, RoutedEventArgs e)
    {
        var slider = (Slider)((Button)sender).Tag;
        if (slider == FaceWeight) Face.Clear();
        if (slider == MonoWeight) Mono.Clear();
        slider.Value = slider == SizeSlider ? 14 : slider == WidthSlider ? 820 : 400;
    }
}
