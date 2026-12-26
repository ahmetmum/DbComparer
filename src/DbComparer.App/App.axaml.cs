using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DbComparer.App.ViewModels;
using DbComparer.App.Views;

namespace DbComparer.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var vm = new MainViewModel(new WindowDialogs(window));
            window.DataContext = vm;
            desktop.MainWindow = window;
            vm.OpenInitial(desktop.Args?.FirstOrDefault(a => a.EndsWith(Core.Workspaces.Workspace.Extension, StringComparison.OrdinalIgnoreCase)));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
