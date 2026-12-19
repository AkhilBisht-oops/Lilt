using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using Microsoft.Win32;
namespace DesktopUI;

public class Match : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) => v?.ToString() == p?.ToString() ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing;
}
public sealed class Dialogs : IDialogs
{
    public bool Confirm(string q) => MessageBox.Show(q, Product.Current.Name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    public string? PickFile(Request kind)
    {
        FileDialog dlg = kind is Request.ImportEntries or Request.ImportModel ? new OpenFileDialog() : new SaveFileDialog { OverwritePrompt = true };
        dlg.Filter = kind == Request.ImportModel ? "Speech model (*.bin)|*.bin" : "JSON data (*.json)|*.json";
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }
}
public static class Palette
{
    public static void Apply(FrameworkElement view, string mode)
    {
        bool dark = mode == "Dark" || mode == "System" && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        var keys = "Paper Rail Ink Muted Line Sheet Tint Strong Inverse Accent Emphasis".Split();
        var colors = (dark ? "#14211F #0F1B1A #EBF5F1 #AFC4BD #354A45 #1C2C29 #27453B #A6E6CB #132F28 #FF946F #BEF6DE" : "#FAFAF6 #F1F3ED #163934 #516761 #DCE4DC #FFFFFF #D7EAE1 #124D41 #FFFFFF #D8552E #114D3D").Split();
        for (int i = 0; i < keys.Length; i++) view.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        if (SystemParameters.HighContrast)
        {
            foreach (var key in new[] { "Paper", "Rail", "Sheet" }) view.Resources[key] = SystemColors.WindowBrush;
            foreach (var key in new[] { "Ink", "Muted", "Line", "Accent" }) view.Resources[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "Strong", "Tint" }) view.Resources[key] = SystemColors.HighlightBrush;
            foreach (var key in new[] { "Inverse", "Emphasis" }) view.Resources[key] = SystemColors.HighlightTextBrush;
        }
    }
}
public sealed class Wave : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(double), typeof(Wave), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public static readonly DependencyProperty MovingProperty = DependencyProperty.Register(nameof(Moving), typeof(bool), typeof(Wave), new PropertyMetadata(false, (d, e) => ((Wave)d).Schedule()));
    public bool Moving { get => (bool)GetValue(MovingProperty); set => SetValue(MovingProperty, value); }
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    double time;
    public Wave() { timer.Tick += (_, _) => { time += .42; InvalidateVisual(); }; IsVisibleChanged += (_, _) => Schedule(); Unloaded += (_, _) => timer.Stop(); }
    void Schedule() => timer.IsEnabled = IsVisible && Moving && SystemParameters.ClientAreaAnimation;
    protected override void OnRender(DrawingContext dc)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(251, 153, 110)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        int n = Math.Max(1, (int)(ActualWidth / 6));
        for (int i = 0; i < n; i++)
        {
            double x = i * 6 + 3, h = 2 + (ActualHeight / 2 - 4) * Math.Clamp(Level / 100, 0, 1) * (.63 + .34 * Math.Sin(i * 1.42 + time));
            dc.DrawLine(pen, new(x, ActualHeight / 2 - h), new(x, ActualHeight / 2 + h));
        }
    }
}
// Decorative, fixed-cost illustration, independent of the recording indicator.
public sealed class SoundLines : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(230, 101, 61)), 1.4);
        double w = ActualWidth, h = ActualHeight;
        for (int i = 0; i < 24; i++)
        {
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(new Point(-2, h * .58 + i * 1.7), false, false);
                g.BezierTo(new(w * .30, -h * .25 + i * 3.4), new(w * .63, h * 1.2 - i * .44), new(w + 8, h * .05 + i * 3.1), true, false);
            }
            dc.DrawGeometry(null, pen, path);
        }
    }
}
