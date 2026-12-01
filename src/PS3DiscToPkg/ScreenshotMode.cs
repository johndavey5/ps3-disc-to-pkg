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
    public static void Attach(Window window, MainViewModel vm, string outDir, string source,
        string? encryptedIso = null, string? keyFile = null)
    {
        Directory.CreateDirectory(outDir);
        window.Opened += async (_, _) =>
        {
            await Task.Delay(800);
            Shot(window, outDir, "01-start.png");

            vm.OutputFolder = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(source)))!, "PS3 PKG");
            vm.LoadSource(source);
            for (int i = 0; i < 50 && vm.Cover == null; i++) await Task.Delay(100); // wait for cover art
            await Task.Delay(500);
            Shot(window, outDir, "02-game-loaded.png");

            // Use the real button, like a user would: it must be enabled once a game is loaded.
            var button = window.FindControl<Button>("CheckUpdatesButton")!;
            Console.WriteLine($"Check for updates button enabled: {button.IsEffectivelyEnabled}");
            if (!button.IsEffectivelyEnabled) throw new InvalidOperationException("'Check for updates' is disabled after loading a game");
            button.Command!.Execute(button.CommandParameter);
            for (int i = 0; i < 100 && vm.CheckingUpdates; i++) await Task.Delay(50);
            await Task.Delay(500);
            Shot(window, outDir, "08-update-available.png");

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

            if (encryptedIso != null && keyFile != null)
            {
                vm.Log.Clear();
                vm.LoadSource(encryptedIso);
                await Task.Delay(800);
                Shot(window, outDir, "06-encrypted-disc-needs-key.png");

                vm.AddLog($"Key file selected: {Path.GetFileName(keyFile)}");
                vm.LoadSource(encryptedIso, addToList: false, key: PS3DiscToPkg.Core.DiscKeys.FromFile(keyFile));
                for (int i = 0; i < 50 && vm.Cover == null; i++) await Task.Delay(100);
                await Task.Delay(500);
                Shot(window, outDir, "07-decrypted-with-key.png");
            }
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
