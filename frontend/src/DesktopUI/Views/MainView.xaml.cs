using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
namespace DesktopUI;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is Shell old) old.PropertyChanged -= OnProperty;
            if (e.NewValue is Shell vm) { vm.PropertyChanged += OnProperty; Palette.Apply(this, vm.Data.Options.Style); }
        };
        Loaded += (_, _) => { if (DataContext is Shell vm) { vm.PropertyChanged -= OnProperty; vm.PropertyChanged += OnProperty; Palette.Apply(this, vm.Data.Options.Style); } };
        Unloaded += (_, _) => { if (DataContext is Shell vm) vm.PropertyChanged -= OnProperty; };
    }
    void OnProperty(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not Shell vm) return;
        if (e.PropertyName == nameof(Shell.Selected)) Scroll.ScrollToTop();
        if (e.PropertyName == "") Palette.Apply(this, vm.Data.Options.Style);
    }
}
