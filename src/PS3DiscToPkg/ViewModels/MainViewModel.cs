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
    public Func<Task<string?>>? PickKeyFile { get; set; }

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
    [ObservableProperty] private bool _downloadCover = true;
    [ObservableProperty] private bool _saveCoverWithPkg = true;
    [ObservableProperty] private bool _splitForFat32 = true;
    /// <summary>Install into HDxxxxxxx instead of the disc's title ID (avoids "game data is corrupted").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnFolderText))]
    private bool _useOwnInstallFolder = true;
    public string OwnFolderText => Game == null
        ? "Install to its own folder (recommended)"
        : $"Install to its own folder {DiscConverter.HddTitleId(Game.TitleId)} (recommended)";

    partial void OnUseOwnInstallFolderChanged(bool value)
    {
        if (Game != null) ContentId = DiscConverter.MakeContentId(Game, value);
    }

    // ---- game updates ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(UpdateCheckboxText))]
    private UpdateInfo? _updates;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    private bool _checkingUpdates;
    [ObservableProperty] private string? _updateStatus;
    [ObservableProperty] private bool _includeUpdate;
    public bool HasUpdate => Updates?.Latest != null;
    public string UpdateCheckboxText => Updates?.Latest is { } l ? $"Update to v{l.Version} before converting" : "";
    [ObservableProperty] private Bitmap? _cover;
    [ObservableProperty] private bool _needsKey;
    [ObservableProperty] private string _keyHex = "";
    [ObservableProperty] private string? _keyInfo;   // e.g. "Decrypted with BLUS30443.ird"
    private string? _pendingPath;
    private byte[]? _coverBytes;
    private int _loadGeneration;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private string _currentFile = "";
    [ObservableProperty] private string? _lastPackage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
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
        OnPropertyChanged(nameof(OwnFolderText));
        ConvertCommand.NotifyCanExecuteChanged();
        CheckUpdatesCommand.NotifyCanExecuteChanged(); // enable "Check for updates" once a game is loaded
    }

    partial void OnContentIdChanged(string value) => OnPropertyChanged(nameof(InstallPath));

    partial void OnSelectedSourceChanged(SourceChoice? value)
    {
        if (value != null && !IsBusy && !_suppressSourceLoad) LoadSource(value.Path, addToList: false);
    }

    [RelayCommand]
    public void RefreshDrives()
    {
        if (NeedsKey && _pendingPath != null) { LoadSource(_pendingPath, addToList: false); return; }
        var discs = DiscScanner.Scan();
        foreach (var d in discs)
            if (Sources.All(s => s.Path != d.Root))
                Sources.Add(new SourceChoice(d.Root, $"Blu-ray drive  ·  {d.Label}"));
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

    public void LoadSource(string path, bool addToList = true, DiscKey? key = null)
    {
        _source?.Dispose();
        _source = null;
        Game = null; Icon = null; Background = null; LastPackage = null; Cover = null; _coverBytes = null;
        NeedsKey = false; KeyInfo = null;
        Updates = null; UpdateStatus = null; IncludeUpdate = false;
        Progress = 0; ProgressText = ""; SpeedText = ""; CurrentFile = "";
        int generation = ++_loadGeneration;
        if (addToList) AddToSourceList(path);
        try
        {
            var opened = DiscOpener.Open(path, key, AddLog);
            _source = opened.Source;
            var info = opened.Info;
            Game = info;
            Icon = info.Icon != null ? new Bitmap(new MemoryStream(info.Icon)) : null;
            Background = info.Background != null ? new Bitmap(new MemoryStream(info.Background)) : null;
            ContentId = DiscConverter.MakeContentId(info, UseOwnInstallFolder);
            KeyInfo = opened.Key != null ? $"Decrypting with {opened.Key.Source}" : null;
            StatusKind = "ready";
            StatusText = "Ready to convert";
            AddLog($"Loaded {info.Title} [{info.TitleId}] from {path}");
            _pendingPath = null;
            if (DownloadCover) _ = FetchCoverAsync(info.TitleId, generation);
        }
        catch (DiscKeyRequiredException ex)
        {
            _pendingPath = path;
            NeedsKey = true;
            StatusKind = "key";
            StatusText = ex.Message;
            AddLog(ex.Message);
        }
        catch (Exception ex)
        {
            StatusKind = "error";
            StatusText = ex.Message;
            AddLog("Error: " + ex.Message);
        }
    }

    private void AddToSourceList(string path)
    {
        var label = path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? $"ISO image  ·  {Path.GetFileName(path)}" : $"Folder  ·  {path}";
        var existing = Sources.FirstOrDefault(s => s.Path == path);
        if (existing == null) { existing = new SourceChoice(path, label); Sources.Add(existing); }
        _suppressSourceLoad = true;
        SelectedSource = existing;
        _suppressSourceLoad = false;
    }

    private async Task FetchCoverAsync(string titleId, int generation)
    {
        var bytes = await CoverArt.GetAsync(titleId, s => Dispatcher.UIThread.Post(() => AddLog(s)));
        if (bytes == null || generation != _loadGeneration) return;
        try
        {
            _coverBytes = bytes;
            Cover = new Bitmap(new MemoryStream(bytes));
        }
        catch (Exception ex) { AddLog("Cover art could not be shown: " + ex.Message); }
    }

    partial void OnDownloadCoverChanged(bool value)
    {
        if (value && Game != null && Cover == null) _ = FetchCoverAsync(Game.TitleId, _loadGeneration);
    }

    [RelayCommand]
    private async Task LoadKeyFile()
    {
        if (PickKeyFile == null || _pendingPath == null) return;
        var file = await PickKeyFile();
        if (file == null) return;
        try
        {
            var key = DiscKeys.FromFile(file);
            CopyKeyToStore(file);
            LoadSource(_pendingPath, addToList: false, key: key);
        }
        catch (Exception ex) { StatusKind = "key"; StatusText = ex.Message; AddLog("Error: " + ex.Message); }
    }

    [RelayCommand]
    private void UseKeyHex()
    {
        if (_pendingPath == null) return;
        try { LoadSource(_pendingPath, addToList: false, key: DiscKeys.FromHex(KeyHex)); }
        catch (Exception ex) { StatusKind = "key"; StatusText = ex.Message; AddLog("Error: " + ex.Message); }
    }

    [RelayCommand]
    private void OpenKeysFolder()
    {
        var dir = DiscKeys.KeyFolders().Last();
        Directory.CreateDirectory(dir);
        OpenInExplorer(dir, select: null);
    }

    /// <summary>Remember a key the user picked so the same disc converts in one click next time.</summary>
    private void CopyKeyToStore(string file)
    {
        try
        {
            var dir = DiscKeys.KeyFolders().Last();
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(file));
            if (!File.Exists(dest)) File.Copy(file, dest);
        }
        catch { /* not important */ }
    }

    private bool CanCheckUpdates() => Game != null && !CheckingUpdates && !IsBusy;

    /// <summary>Ask Sony's update server for the game's official updates.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    private async Task CheckUpdates()
    {
        if (Game == null) return;
        var titleId = Game.TitleId;
        int generation = _loadGeneration;
        CheckingUpdates = true;
        UpdateStatus = "Checking for updates…";
        try
        {
            var info = await GameUpdates.CheckAsync(titleId);
            if (generation != _loadGeneration) return;
            Updates = info;
            AddLog($"Update server for {titleId}: {info.ServerAnswer}");
            if (info.Latest == null)
            {
                UpdateStatus = $"Up to date (v{Game.AppVersion})";
                AddLog($"No updates for {titleId}: the disc is the latest version.");
            }
            else
            {
                IncludeUpdate = true;
                UpdateStatus = $"v{info.Latest.Version} available · {info.Packages.Count} update(s) · {Format.Bytes(info.TotalSize)}";
                AddLog($"Update available for {titleId}: v{info.Latest.Version} ({info.Packages.Count} package(s), {Format.Bytes(info.TotalSize)})" +
                       (info.RequiredFirmware != null ? $", needs firmware {Firmware.Pretty(info.RequiredFirmware)} or newer." : "."));
            }
        }
        catch (Exception ex)
        {
            UpdateStatus = "Update check failed – see Activity";
            AddLog("Update check failed: " + ex.Message);
        }
        finally { CheckingUpdates = false; }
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
            UseOwnInstallFolder = UseOwnInstallFolder,
            EbootResignCommand = string.IsNullOrWhiteSpace(ResignCommand) ? null : ResignCommand,
            SplitForFat32 = SplitForFat32,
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
            if (IncludeUpdate && Updates?.Latest != null)
            {
                StatusText = $"Downloading update v{Updates.Latest.Version}…";
                var dl = new Progress<DownloadProgress>(d =>
                {
                    Progress = d.BytesTotal > 0 ? d.BytesDone * 100.0 / d.BytesTotal : 0;
                    ProgressText = $"Update {d.Index + 1} of {d.Count}: {Format.Bytes(d.BytesDone)} of {Format.Bytes(d.BytesTotal)}";
                    CurrentFile = d.FileName;
                });
                options.UpdatePackages = await GameUpdates.DownloadAsync(Updates, dl, LogLine, _cts.Token);
                StatusText = "Converting…";
                sw.Restart();
            }
            var src = _source;
            var result = await Task.Run(() => DiscConverter.Convert(src, output, options, progress, LogLine, _cts.Token));
            Progress = 100;
            LastPackage = result.PackageFiles[0];
            if (SaveCoverWithPkg && _coverBytes != null)
            {
                var jpg = Path.ChangeExtension(output, ".jpg");
                try { await File.WriteAllBytesAsync(jpg, _coverBytes); AddLog($"Cover art saved: {Path.GetFileName(jpg)}"); }
                catch (Exception ex) { AddLog("Could not save cover art: " + ex.Message); }
            }
            StatusKind = "done";
            var updated = options.UpdatePackages is { Count: > 0 } ? $" (updated to v{Updates!.Latest!.Version})" : "";
            StatusText = result.IsSplit
                ? $"Done{updated}! Saved {result.PackageFiles.Count} FAT32 parts"
                : $"Done{updated}! Saved {Path.GetFileName(output)}";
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
        Directory.CreateDirectory(OutputFolder);
        OpenInExplorer(OutputFolder, LastPackage);
    }

    private void OpenInExplorer(string folder, string? select)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var args = select != null ? $"/select,\"{select}\"" : $"\"{folder}\"";
                Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            }
            else Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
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
