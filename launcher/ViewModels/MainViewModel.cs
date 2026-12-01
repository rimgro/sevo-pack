using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using SevoPack.Models;
using SevoPack.Services;

namespace SevoPack.ViewModels;

public sealed class ComponentItem : INotifyPropertyChanged
{
    private bool _enabled;

    public PackComponent Model { get; }
    public string Id => Model.Id;
    public string Name => string.IsNullOrWhiteSpace(Model.Name) ? Model.Id : Model.Name;
    public string Description => Model.Description;
    public string Version => Model.Version;

    public string KindLabel => Model.Kind switch
    {
        "runtime" => "RUNTIME",
        "patch" => "PATCH",
        "tool" => "TOOL",
        _ => "MOD",
    };

    public string KindColor => Model.Kind switch
    {
        "runtime" => "#B07BFF",
        "patch" => "#F2A33A",
        "tool" => "#5FD1C2",
        _ => "#5C9CFF",
    };

    public Avalonia.Media.IBrush KindBrush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(KindColor));
    public Avalonia.Media.IBrush StatusBrush => new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(StatusColor));

    public string SizeText => Model.Size > 0 ? FormatSize(Model.Size) : "";

    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled == value) return; _enabled = value; OnPropertyChanged(); }
    }

    private string _status = "";
    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
        }
    }

    private string _statusColor = "#8A93A6";
    public string StatusColor
    {
        get => _statusColor;
        set
        {
            if (_statusColor == value) return;
            _statusColor = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusBrush));
        }
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set { if (_busy == value) return; _busy = value; OnPropertyChanged(); }
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set { if (Math.Abs(_progress - value) < 0.0001) return; _progress = value; OnPropertyChanged(); }
    }

    public InstalledComponent? Installed { get; set; }

    public bool HasUpdate => Installed != null &&
        (Installed.Version != Model.Version ||
         (!string.IsNullOrWhiteSpace(Model.Sha256) &&
          !string.Equals(Installed.Sha256, Model.Sha256, StringComparison.OrdinalIgnoreCase)));

    public ComponentItem(PackComponent model) => Model = model;

    public void Refresh()
    {
        if (Busy) return;
        if (Installed == null)
        {
            Status = Enabled ? "не установлено" : "выключено";
            StatusColor = Enabled ? "#8A93A6" : "#5C6679";
        }
        else if (HasUpdate)
        {
            Status = Installed.Version != Model.Version
                ? $"обновление · {Installed.Version} → {Model.Version}"
                : "обновление · содержимое изменилось";
            StatusColor = "#F2A33A";
        }
        else
        {
            Status = "установлено";
            StatusColor = "#4FC08D";
        }
        OnPropertyChanged(nameof(Installed));
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        string[] units = { "Б", "КБ", "МБ", "ГБ" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly AppConfig _config;
    private readonly ManifestService _net = new();
    private Installer _installer;
    private readonly List<PackComponent> _manifestComponents = new();

    public ObservableCollection<ComponentItem> Components { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();
    public ObservableCollection<PackComponent> MissingComponents { get; } = new();

    public string LauncherVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    private string _gamePath = "";
    public string GamePath
    {
        get => _gamePath;
        set { _gamePath = value; OnPropertyChanged(); }
    }

    private string _gameStatus = "Ищу установку…";
    public string GameStatus
    {
        get => _gameStatus;
        set { _gameStatus = value; OnPropertyChanged(); }
    }

    private string _gameStatusColor = "#8A93A6";
    public string GameStatusColor
    {
        get => _gameStatusColor;
        set { _gameStatusColor = value; OnPropertyChanged(); OnPropertyChanged(nameof(GameStatusBrush)); }
    }

    public Avalonia.Media.IBrush GameStatusBrush =>
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(GameStatusColor));

    private bool _gameValid;
    public bool GameValid
    {
        get => _gameValid;
        set { _gameValid = value; OnPropertyChanged(); }
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set { _busy = value; OnPropertyChanged(); OnPropertyChanged(nameof(NotBusy)); }
    }

    public bool NotBusy => !_busy;

    private double _progress;
    public double Progress
    {
        get => _progress;
        set { _progress = value; OnPropertyChanged(); }
    }

    private string _statusLine = "Готово";
    public string StatusLine
    {
        get => _statusLine;
        set { _statusLine = value; OnPropertyChanged(); }
    }

    private string _tokenInput = "";
    public string TokenInput
    {
        get => _tokenInput;
        set { _tokenInput = value; OnPropertyChanged(); }
    }

    public bool HasPrivateAccess => !string.IsNullOrWhiteSpace(_config.Token);
    public string AccessText => HasPrivateAccess ? "приватные компоненты: доступ есть" : "приватные компоненты: нет токена";

    private string? _launcherUpdateUrl;
    private string? _launcherUpdateSha;
    public bool LauncherUpdateAvailable => !string.IsNullOrEmpty(_launcherUpdateUrl);
    public string LauncherUpdateText => "Доступна новая версия лаунчера";

    public bool LogVisible { get; set; } = true;

    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand ApplyCommand { get; }
    public AsyncCommand UpdateAllCommand { get; }
    public AsyncCommand BrowseCommand { get; }
    public AsyncCommand PlayCommand { get; }
    public AsyncCommand SaveTokenCommand { get; }
    public AsyncCommand UpdateLauncherCommand { get; }
    public AsyncCommand OpenGameFolderCommand { get; }
    public AsyncCommand OpenLogCommand { get; }
    public AsyncCommand RedetectCommand { get; }

    public MainViewModel()
    {
        AppPaths.Ensure();
        _config = Json.Read<AppConfig>(AppPaths.ConfigFile) ?? new AppConfig();
        _installer = new Installer(_net, _config.Token);
        Log.Write($"SevoPack {LauncherVersion} starting");

        RefreshCommand = new AsyncCommand(() => LoadAsync(redetect: false));
        RedetectCommand = new AsyncCommand(() => LoadAsync(redetect: true));
        ApplyCommand = new AsyncCommand(ApplyAsync);
        UpdateAllCommand = new AsyncCommand(ApplyAsync);
        BrowseCommand = new AsyncCommand(BrowseAsync);
        PlayCommand = new AsyncCommand(PlayAsync);
        SaveTokenCommand = new AsyncCommand(SaveTokenAsync);
        UpdateLauncherCommand = new AsyncCommand(UpdateLauncherAsync);
        OpenGameFolderCommand = new AsyncCommand(() => OpenPathAsync(GamePath));
        OpenLogCommand = new AsyncCommand(() => OpenPathAsync(AppPaths.LogFile));
        Log.Line += line => Dispatcher.UIThread.Post(() =>
        {
            LogLines.Add(line);
            while (LogLines.Count > 400) LogLines.RemoveAt(0);
        });

        _ = LoadAsync(redetect: false);
    }

    private async Task LoadAsync(bool redetect)
    {
        Busy = true;
        try
        {
            StatusLine = "Поиск игры…";
            var path = redetect ? GameLocator.Find() : (_config.GamePath ?? GameLocator.Find());
            ApplyGameLocation(path);

            StatusLine = "Загрузка манифеста…";
            _manifestComponents.Clear();
            Components.Clear();
            MissingComponents.Clear();

            var publicManifest = await TryLoad(_config.PublicManifestUrl, null);
            if (publicManifest == null)
                publicManifest = TryLoadBundle();
            var privateManifest = HasPrivateAccess
                ? await TryLoad(_config.PrivateManifestUrl, _config.Token)
                : null;

            foreach (var manifest in new[] { publicManifest, privateManifest }.Where(m => m != null))
            {
                foreach (var component in manifest!.Components)
                {
                    if (_manifestComponents.Any(x => x.Id == component.Id)) continue;
                    if (component.Private && !HasPrivateAccess) continue;
                    component.Private |= manifest == privateManifest;
                    _manifestComponents.Add(component);
                }

                if (manifest.Launcher != null) CheckLauncherUpdate(manifest.Launcher);
            }

            BuildItems();
            StatusLine = _manifestComponents.Count == 0
                ? "Манифест пуст или недоступен"
                : $"Компонентов: {_manifestComponents.Count}";

            if (_config.AutoUpdate && GameValid && Components.Any(c => c.Enabled && c.HasUpdate))
                StatusLine = "Есть обновления — нажмите «Обновить»";
        }
        catch (Exception ex)
        {
            StatusLine = "Ошибка: " + ex.Message;
            Log.Write("load: " + ex);
        }
        finally { Busy = false; }
    }

    private async Task<PackManifest?> TryLoad(string url, string? token)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var manifest = await _net.LoadManifestAsync(url, token, CancellationToken.None);
            Log.Write($"manifest ok: {url} ({manifest?.Components.Count ?? 0} components)");
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Write($"manifest failed: {url}: {ex}");
            if (token == null)
                StatusLine = "Публичный манифест недоступен — проверьте интернет";
            return null;
        }
    }

    private PackManifest? TryLoadBundle()
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "pack");
            var path = Path.Combine(dir, "pack.json");
            if (!File.Exists(path)) return null;

            var manifest = System.Text.Json.JsonSerializer.Deserialize<PackManifest>(
                File.ReadAllText(path), Json.Options);
            if (manifest == null) return null;

            foreach (var component in manifest.Components)
            {
                if (!ManifestService.IsLocalPath(component.Url))
                {
                    var bundled = !string.IsNullOrWhiteSpace(component.AssetName)
                        ? Path.Combine(dir, "assets", component.AssetName)
                        : null;
                    if (bundled != null && File.Exists(bundled)) component.Url = bundled;
                    continue;
                }

                var local = Path.IsPathRooted(component.Url)
                    ? component.Url
                    : Path.Combine(dir, component.Url);
                if (File.Exists(local)) component.Url = local;
            }

            Log.Write($"bundle manifest: {path}");
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Write($"bundle manifest failed: {ex.Message}");
            return null;
        }
    }

    private void BuildItems()
    {
        foreach (var component in _manifestComponents)
        {
            var item = new ComponentItem(component)
            {
                Installed = _installer.Installed(component.Id),
                Enabled = _config.Disabled.Contains(component.Id) ? false
                    : component.Default || _config.Chosen.Contains(component.Id) || _installer.Installed(component.Id) != null,
            };
            item.Refresh();
            Components.Add(item);
        }
    }

    private void ApplyGameLocation(string? path)
    {
        var location = GameLocator.Inspect(path);
        GamePath = location.Path;
        GameValid = location.IsValid;
        if (location.IsValid)
        {
            GameStatus = "Игра найдена";
            GameStatusColor = "#4FC08D";
            if (_config.GamePath != location.Path)
            {
                _config.GamePath = location.Path;
                SaveConfig();
            }
        }
        else
        {
            GameStatus = location.Problem ?? "Укажите папку с игрой";
            GameStatusColor = "#F2A33A";
        }
    }

    private void SaveConfig() => Json.Write(AppPaths.ConfigFile, _config);

    private async Task BrowseAsync()
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window?.StorageProvider == null) return;

        var folders = await window.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "Выберите папку Starship EVO",
            AllowMultiple = false,
        });

        var folder = folders.FirstOrDefault();
        if (folder == null) return;

        var path = folder.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        _config.GamePath = path;
        SaveConfig();
        ApplyGameLocation(path);
    }

    private async Task ApplyAsync()
    {
        if (!GameValid) { StatusLine = "Сначала укажите папку с игрой"; return; }
        if (Busy) return;

        Busy = true;
        try
        {
            var ordered = OrderComponents(ExpandDependencies(Components.Where(c => c.Enabled).ToList()));
            var toRemove = Components.Where(c => !c.Enabled && c.Installed != null).ToList();

            var total = ordered.Count + toRemove.Count;
            var index = 0;

            foreach (var item in toRemove)
            {
                StatusLine = $"Удаление {item.Name}…";
                Progress = (double)index++ / Math.Max(1, total);
                await _installer.RemoveAsync(item.Id, GamePath, null);
                item.Installed = null;
                item.Refresh();
            }

            foreach (var item in ordered)
            {
                index++;
                item.Busy = true;
                var baseIndex = index;
                var progress = new Progress<InstallProgress>(p =>
                {
                    item.Progress = p.Fraction;
                    Progress = ((baseIndex - 1) + p.Fraction) / Math.Max(1, total);
                    StatusLine = p.Text;
                });

                try
                {
                    await _installer.InstallAsync(item.Model, GamePath, progress, CancellationToken.None);
                    item.Installed = _installer.Installed(item.Id);
                    item.Progress = 1;
                    Log.Write($"installed {item.Id} {item.Model.Version}");
                }
                catch (Exception ex)
                {
                    item.Status = "ошибка";
                    item.StatusColor = "#F26D6D";
                    Log.Write($"install {item.Id}: {ex}");
                }
                finally
                {
                    item.Busy = false;
                    item.Refresh();
                }
            }

            Progress = 1;
            StatusLine = "Все выбранные компоненты установлены";
            SaveSelection();
        }
        finally { Busy = false; }
    }

    private List<ComponentItem> ExpandDependencies(List<ComponentItem> items)
    {
        var result = new List<ComponentItem>(items);
        var queue = new Queue<ComponentItem>(items);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            foreach (var depId in item.Model.Requires)
            {
                var dep = Components.FirstOrDefault(c => c.Id.Equals(depId, StringComparison.OrdinalIgnoreCase));
                if (dep == null || result.Contains(dep)) continue;
                dep.Enabled = true;
                result.Add(dep);
                queue.Enqueue(dep);
            }
        }
        return result;
    }

    private List<ComponentItem> OrderComponents(List<ComponentItem> items)
    {
        var result = new List<ComponentItem>();
        var byId = items.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(ComponentItem item)
        {
            if (!visiting.Add(item.Id)) return;
            foreach (var depId in item.Model.Requires)
            {
                if (byId.TryGetValue(depId, out var dep)) Visit(dep);
                else if (_manifestComponents.FirstOrDefault(x => x.Id == depId) is { } manifestDep)
                {
                    var depItem = Components.FirstOrDefault(x => x.Id == depId);
                    if (depItem != null) Visit(depItem);
                    else MissingComponents.Add(manifestDep);
                }
            }
            if (!result.Contains(item)) result.Add(item);
        }

        foreach (var item in items.OrderBy(x => x.Model.Kind switch { "runtime" => 0, "mod" => 1, "tool" => 2, _ => 3 }))
            Visit(item);

        return result;
    }

    private void SaveSelection()
    {
        _config.Disabled = Components.Where(c => !c.Enabled).Select(c => c.Id).ToHashSet();
        _config.Chosen = Components.Where(c => c.Enabled).Select(c => c.Id).ToHashSet();
        SaveConfig();
    }

    private async Task PlayAsync()
    {
        if (!GameValid) { StatusLine = "Сначала укажите папку с игрой"; return; }

        var exe = Path.Combine(GamePath, GameLocator.ExecutableName);
        if (!File.Exists(exe)) { StatusLine = "Starship EVO.exe не найден"; return; }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = GamePath,
                UseShellExecute = true,
            });
            Log.Write("launch " + exe);
        }
        catch (Exception ex)
        {
            StatusLine = "Не удалось запустить игру: " + ex.Message;
        }
        await Task.CompletedTask;
    }

    private async Task SaveTokenAsync()
    {
        var token = TokenInput.Trim();
        if (token.Length == 0) return;

        _config.Token = token;
        SaveConfig();
        TokenInput = "";
        OnPropertyChanged(nameof(HasPrivateAccess));
        OnPropertyChanged(nameof(AccessText));

        // Recreate the installer so subsequent downloads use the new token.
        _installer = new Installer(_net, _config.Token);
        await LoadAsync(redetect: false);
    }

    private async Task OpenPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{path}\"") { UseShellExecute = false });
        }
        catch { }
        await Task.CompletedTask;
    }

    private void CheckLauncherUpdate(LauncherInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.Url)) return;
        if (!Version.TryParse(info.Version, out var remote)) return;
        var current = typeof(MainViewModel).Assembly.GetName().Version ?? new Version(1, 0, 0);
        if (remote <= current) return;
        _launcherUpdateUrl = info.Url;
        _launcherUpdateSha = info.Sha256;
        OnPropertyChanged(nameof(LauncherUpdateAvailable));
    }

    private async Task UpdateLauncherAsync()
    {
        if (_launcherUpdateUrl == null) return;
        Busy = true;
        try
        {
            StatusLine = "Обновление лаунчера…";
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SevoPack.exe");
            var newExe = Path.Combine(AppPaths.BaseDir, "SevoPack.update.exe");

            var progress = new Progress<double>(p => Progress = p);
            await _net.DownloadToFileAsync(_launcherUpdateUrl, _config.Token, newExe, progress, CancellationToken.None);

            if (!string.IsNullOrWhiteSpace(_launcherUpdateSha) && !Installer.HashMatches(newExe, _launcherUpdateSha))
                throw new InvalidOperationException("SHA-256 обновления не совпал");

            var oldExe = exe + ".old";
            try { if (File.Exists(oldExe)) File.Delete(oldExe); } catch { }
            File.Move(exe, oldExe);
            File.Copy(newExe, exe, overwrite: true);
            File.Delete(newExe);

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            StatusLine = "Ошибка обновления лаунчера: " + ex.Message;
            Log.Write("launcher update: " + ex);
        }
        finally { Busy = false; }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
