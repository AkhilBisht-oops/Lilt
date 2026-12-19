using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace DesktopUI;

public sealed class DesktopWindow : Window
{
    public DesktopWindow(Shell shell)
    {
        DataContext = shell; Title = shell.Name + (shell.Preview ? " · UI preview" : ""); Width = 1120; Height = 765; MinWidth = 740; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new MainView();
    }
}
// Host owns tray registration and lifetime. This menu issues presentation requests only.
public static class TrayMenu
{
    public static ContextMenu Create(Shell vm, Action open, Action exit)
    {
        var menu = new ContextMenu();
        void Add(string label, Action action) { var item = new MenuItem { Header = label }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        Add("Open " + vm.Name, open);
        void Cmd(string label, string key) => menu.Items.Add(new MenuItem { Header = label, Command = vm.Run, CommandParameter = key });
        Cmd(vm.RecordLabel, "Record"); Cmd("Cancel", "Abort");
        foreach (var kind in new[] { "Microphone", "Language" })
        {
            var group = new MenuItem { Header = kind }; menu.Items.Add(group);
            foreach (var value in kind == "Language" ? vm.Data.Languages : vm.Data.Inputs)
            {
                var item = new MenuItem { Header = value, IsChecked = value == (kind == "Language" ? vm.Data.Options.Language : vm.Data.Options.Microphone) };
                item.Click += async (_, _) => await vm.Dispatch(Request.Apply, kind == "Language" ? vm.Data.Options with { Language = value } : vm.Data.Options with { Microphone = value });
                group.Items.Add(item);
            }
        }
        Add("Settings", () => { vm.Navigate("Settings"); open(); }); Cmd(vm.PauseLabel, "Pause"); Add("Exit", exit);
        return menu;
    }
}
