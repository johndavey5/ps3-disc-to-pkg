using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PS3DiscToPkg.ViewModels;
using PS3DiscToPkg.Views;

namespace PS3DiscToPkg;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            var args = desktop.Args ?? Array.Empty<string>();
            int i = Array.IndexOf(args, "--screenshot");
            if (i >= 0 && i + 2 < args.Length)
                ScreenshotMode.Attach(window, vm, args[i + 1], args[i + 2],
                    i + 4 < args.Length ? args[i + 3] : null, i + 4 < args.Length ? args[i + 4] : null);
            else if (args.Length > 0 && !args[0].StartsWith("--"))
                vm.LoadSource(args[0]);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
