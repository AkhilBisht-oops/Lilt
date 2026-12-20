using System.Windows.Controls;
namespace DesktopUI;

public partial class HistoryView : UserControl
{
    public HistoryView() => InitializeComponent();

    void TeachCorrection(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is Button { Tag: TextBox source, DataContext: Transcript row } && DataContext is Shell vm)
            vm.Teach(row, source.SelectedText);
    }
}
