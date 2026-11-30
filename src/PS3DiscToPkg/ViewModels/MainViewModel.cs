using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PS3DiscToPkg.Core;
using PS3DiscToPkg.Core.Sources;

namespace PS3DiscToPkg.ViewModels;

public sealed record SourceChoice(string Path, string Label)
{
    public override string ToString() => Label;
}

public partial class MainViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private IGameSource? _source;
    private bool _suppressSourceLoad;

    public ObservableCollection<SourceChoice> Sources { get; } = new();
    public ObservableCollection<string> Log { get; } = new();

    /// <summary>Set by the view: open a folder / file picker and return the chosen path.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }
    public Func<Task<string?>>? PickIso { get; set; }
    public Func<Task<string?>>? PickOutputFolder { get; set; }

    [ObservableProperty] private SourceChoice? _selectedSource;
    [ObservableProperty] private GameInfo? _game;
    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private Bitmap? _background;
    [ObservableProperty] private string _statusText = "Insert a PS3 disc, or choose a game folder / ISO.";
    [ObservableProperty] private string _statusKind = "idle"; // idle | ready | error | working | done
    [ObservableProperty] private string _outputFolder = DefaultOutputFolder();
    [ObservableProperty] private string _contentId = "";
    [ObservableProperty] private bool _convertToHddGame = true;
    [ObservableProperty] private string _resignCommand = "";
    [ObservableProperty] private bool _showAdvanced;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private string _currentFile = "";
    [ObservableProperty] private string? _lastPackage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;
    public bool HasGame => Game != null;
    public string AppVersion => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    public string GameSize => Game == null ? "" : Format.Bytes(Game.TotalSize);
    public string GameFiles => Game == null ? "" : $"{Game.FileCount:N0} files";
    public string InstallPath => Game == null ? "" : $"/dev_hdd0/game/{(DiscConverter.IsValidContentId(ContentId) ? ContentId.Substring(7, 9) : Game.TitleId)}/";

    public MainViewModel()
    {
        RefreshDrives();
    }

    private static string DefaultOutputFolder()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(docs)) docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(docs, "PS3 PKG");
    }

    partial void OnGameChanged(GameInfo? value)
    {
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(GameSize));
        OnPropertyChanged(nameof(GameFiles));
        OnPropertyChanged(nameof(InstallPath));
        ConvertCommand.NotifyCanExecuteChanged();
    }

    partial void OnContentIdChanged(string value) => OnPropertyChanged(nameof(InstallPath));

    partial void OnSelectedSourceChanged(SourceChoice? value)
    {
        if (value != null && !IsBusy && !_suppressSourceLoad) LoadSource(value.Path, addToList: false);
    }

    [RelayCommand]
    public void RefreshDrives()
    {
        var discs = DiscScanner.Scan();
        foreach (var d in discs)
            if (Sources.All(s => s.Path != d.Root))
                Sources.Add(new SourceChoice(d.Root, $"Disc drive  ·  {d.Label}"));
        if (discs.Count > 0 && Game == null) SelectedSource = Sources.First(s => s.Path == discs[0].Root);
        else if (discs.Count == 0 && Game == null)
        {
            StatusKind = "idle";
            StatusText = "No PS3 disc detected. Insert a disc, or choose a game folder / ISO.";
        }
    }

    [RelayCommand]
    private async Task BrowseFolder()
    {
        if (PickFolder == null) return;
        var p = await PickFolder();
        if (p != null) LoadSource(p);
    }

    [RelayCommand]
    private async Task BrowseIso()
    {
        if (PickIso == null) return;
        var p = await PickIso();
        if (p != null) LoadSource(p);
    }

    [RelayCommand]
    private async Task BrowseOutput()
    {
        if (PickOutputFolder == null) return;
        var p = await PickOutputFolder();
        if (p != null) OutputFolder = p;
    }

    public void LoadSource(string path, bool addToList = true)
    {
        _source?.Dispose();
        _source = null;
        Game = null; Icon = null; Background = null; LastPackage = null;
        Progress = 0; ProgressText = ""; SpeedText = ""; CurrentFile = "";
        try
        {
            _source = GameSource.Open(path);
            var info = DiscConverter.Inspect(_source);
            Game = info;
            Icon = info.Icon != null ? new Bitmap(new MemoryStream(info.Icon)) : null;
            Background = info.Background != null ? new Bitmap(new MemoryStream(info.Background)) : null;
            ContentId = DiscConverter.MakeContentId(info);
            StatusKind = "ready";
            StatusText = "Ready to convert";
            AddLog($"Loaded {info.Title} [{info.TitleId}] from {path}");
            if (addToList)
            {
                var label = path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? $"ISO image  ·  {Path.GetFileName(path)}" : $"Folder  ·  {path}";
                var existing = Sources.FirstOrDefault(s => s.Path == path);
                if (existing == null) { existing = new SourceChoice(path, label); Sources.Add(existing); }
                _suppressSourceLoad = true;
                SelectedSource = existing;
                _suppressSourceLoad = false;
            }
        }
        catch (Exception ex)
        {
            StatusKind = "error";
            StatusText = ex.Message;
            AddLog("Error: " + ex.Message);
        }
    }

    private bool CanConvert() => Game != null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private async Task Convert()
    {
        if (_source == null || Game == null) return;
        var options = new ConvertOptions
        {
            ContentId = ContentId,
            ConvertToHddGame = ConvertToHddGame,
            EbootResignCommand = string.IsNullOrWhiteSpace(ResignCommand) ? null : ResignCommand,
        };
        var output = Path.Combine(OutputFolder, DiscConverter.SuggestFileName(Game));
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusKind = "working";
        StatusText = "Converting…";
        LastPackage = null;
        var sw = Stopwatch.StartNew();
        long lastBytes = 0; double lastT = 0, speed = 0;

        var progress = new Progress<PkgProgress>(p =>
        {
            Progress = p.BytesTotal == 0 ? 100 : p.BytesDone * 100.0 / p.BytesTotal;
            CurrentFile = p.CurrentFile;
            double t = sw.Elapsed.TotalSeconds;
            if (t - lastT >= 0.5)
            {
                double inst = (p.BytesDone - lastBytes) / (t - lastT);
                speed = speed == 0 ? inst : speed * 0.7 + inst * 0.3;
                lastBytes = p.BytesDone; lastT = t;
                var eta = speed > 0 ? TimeSpan.FromSeconds((p.BytesTotal - p.BytesDone) / speed) : TimeSpan.Zero;
                SpeedText = $"{Format.Bytes((long)speed)}/s  •  {eta:hh\\:mm\\:ss} remaining";
            }
            ProgressText = $"{Format.Bytes(p.BytesDone)} of {Format.Bytes(p.BytesTotal)}  ({Progress:0}%)";
        });
        void LogLine(string s) => Dispatcher.UIThread.Post(() => AddLog(s));

        try
        {
            var src = _source;
            await Task.Run(() => DiscConverter.Convert(src, output, options, progress, LogLine, _cts.Token));
            Progress = 100;
            LastPackage = output;
            StatusKind = "done";
            StatusText = $"Done! Saved {Path.GetFileName(output)}";
            SpeedText = $"Completed in {sw.Elapsed:hh\\:mm\\:ss}";
            CurrentFile = "";
        }
        catch (OperationCanceledException)
        {
            StatusKind = "ready"; StatusText = "Conversion cancelled."; AddLog("Cancelled by user.");
            Progress = 0; ProgressText = ""; SpeedText = ""; CurrentFile = "";
        }
        catch (Exception ex)
        {
            StatusKind = "error"; StatusText = ex.Message; AddLog("Error: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose(); _cts = null;
        }
    }

    private bool CanCancel() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenOutputFolder()
    {
        try
        {
            Directory.CreateDirectory(OutputFolder);
            if (OperatingSystem.IsWindows())
            {
                var args = LastPackage != null ? $"/select,\"{LastPackage}\"" : $"\"{OutputFolder}\"";
                Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            }
            else Process.Start(new ProcessStartInfo(OutputFolder) { UseShellExecute = true });
        }
        catch (Exception ex) { AddLog("Could not open folder: " + ex.Message); }
    }

    [RelayCommand]
    private void ToggleAdvanced() => ShowAdvanced = !ShowAdvanced;

    public void AddLog(string line)
    {
        Log.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
        while (Log.Count > 500) Log.RemoveAt(0);
    }
}
