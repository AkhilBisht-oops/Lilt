using System.Windows.Controls;
namespace DesktopUI;

public partial class AssistantView : UserControl
{
    public AssistantView() => InitializeComponent();

    void HighlightChanged(object sender, System.Windows.RoutedEventArgs args)
    {
        UseHighlight.IsEnabled = SourceText.SelectionLength > 0;
    }
    void KeepHighlight(object sender, System.Windows.RoutedEventArgs args)
    {
        if (DataContext is Shell { Busy: false } shell && SourceText.SelectionLength > 0)
        {
            shell.ContextText = SourceText.SelectedText;
            SourceText.Focus();
        }
    }
    void ShowPreview(object sender, System.Windows.DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true && IsLoaded)
            Dispatcher.BeginInvoke(new Action(() => { if (PreviewCard.IsVisible) PreviewCard.BringIntoView(); }));
    }
}
