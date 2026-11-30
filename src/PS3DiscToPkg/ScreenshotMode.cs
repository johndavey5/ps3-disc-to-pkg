using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PS3DiscToPkg.ViewModels;

namespace PS3DiscToPkg;

/// <summary>
/// Hidden "--screenshot &lt;outDir&gt; &lt;source&gt;" mode used to produce the README images:
/// drives the real UI through a real conversion and renders the window at each stage.
/// </summary>
internal static class ScreenshotMode
{
    public static void Attach(Window window, MainViewModel vm, string outDir, string source)
    {
        Directory.CreateDirectory(outDir);
        window.Opened += async (_, _) =>
        {
            await Task.Delay(800);
            Shot(window, outDir, "01-start.png");

            vm.OutputFolder = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(source)))!, "PS3 PKG");
            vm.LoadSource(source);
            await Task.Delay(800);
            Shot(window, outDir, "02-game-loaded.png");

            vm.ShowAdvanced = true;
            await Task.Delay(500);
            Shot(window, outDir, "03-advanced-options.png");
            vm.ShowAdvanced = false;

            var convert = vm.ConvertCommand.ExecuteAsync(null);
            while (vm.Progress < 45 && !convert.IsCompleted) await Task.Delay(20);
            await Task.Delay(700);
            Shot(window, outDir, "04-converting.png");
            await convert;
            await Task.Delay(800);
            Shot(window, outDir, "05-done.png");

            vm.LoadSource(Path.Combine(outDir, "does-not-exist"));
            await Task.Delay(500);
            (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        };
    }

    private static void Shot(Window window, string dir, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var size = new PixelSize((int)(window.Bounds.Width * 2), (int)(window.Bounds.Height * 2));
        using var bmp = new RenderTargetBitmap(size, new Vector(192, 192));
        bmp.Render(window);
        bmp.Save(Path.Combine(dir, name));
        Console.WriteLine("saved " + name);
    }
}
