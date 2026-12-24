using System.Windows.Controls;
namespace DesktopUI;

public partial class AssistantView : UserControl
{
    public AssistantView() => InitializeComponent();

    void ClearKey(object sender, System.Windows.RoutedEventArgs args) => PrivateKey?.Clear();

    async void ConnectOnline(object sender, System.Windows.RoutedEventArgs args)
    {
        if (DataContext is not Shell { Busy: false } shell || shell.Live.Active || shell.Live.NeedsReview) return;
        using var secret = PrivateKey.SecurePassword;
        PrivateKey.Clear();
        if (await shell.Dispatch(Request.ConnectOnline, secret) && shell.Data.OnlineConnected)
            OnlinePanel.IsExpanded = false;
    }

    void RenderFindings(object sender, System.Windows.Data.DataTransferEventArgs args)
    {
        EvidenceText.Inlines.Clear();
        Sources.Visibility = System.Windows.Visibility.Collapsed;
        if (EvidenceText.Tag is not IReadOnlyList<ResearchSpan> { Count: > 0 } spans) return;
        foreach (var span in spans)
        {
            var run = new System.Windows.Documents.Run(span.Text);
            if (span.Url is not string url) { EvidenceText.Inlines.Add(run); continue; }
            var link = new System.Windows.Documents.Hyperlink(run)
                { ToolTip = url, FontWeight = System.Windows.FontWeights.SemiBold, Foreground = EvidenceText.Foreground };
            link.Click += async (_, _) =>
            {
                if (DataContext is Shell shell) await shell.Dispatch(Request.VisitCitation, url);
            };
            EvidenceText.Inlines.Add(link);
        }
        Sources.Visibility = System.Windows.Visibility.Visible;
    }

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
