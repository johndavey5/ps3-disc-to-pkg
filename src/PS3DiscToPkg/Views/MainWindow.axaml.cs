using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PS3DiscToPkg.ViewModels;

namespace PS3DiscToPkg.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm) return;
            vm.PickFolder = PickFolderAsync;
            vm.PickOutputFolder = PickFolderAsync;
            vm.PickIso = PickIsoAsync;
            vm.PickKeyFile = PickKeyAsync;
            vm.Log.CollectionChanged += OnLogChanged;
        };
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems?.Count is not > 0) return;
        var item = e.NewItems[0];
        Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(item!), DispatcherPriority.Background);
    }

    private async Task<string?> PickFolderAsync()
    {
        var res = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a PS3 game folder (containing PS3_GAME) or output folder",
            AllowMultiple = false,
        });
        return res.Count > 0 ? res[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickKeyAsync()
    {
        var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the disc key for this game",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Disc key (.ird, .dkey, .key)") { Patterns = new[] { "*.ird", "*.dkey", "*.key", "*.txt" } },
                FilePickerFileTypes.All,
            },
        });
        return res.Count > 0 ? res[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickIsoAsync()
    {
        var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a PS3 ISO (decrypted, or encrypted + disc key)",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("PS3 disc image") { Patterns = new[] { "*.iso" } } },
        });
        return res.Count > 0 ? res[0].TryGetLocalPath() : null;
    }
}
