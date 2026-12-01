using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SevoPack.Models;

namespace SevoPack.Services;

public sealed record InstallProgress(double Fraction, string Text);

public sealed class Installer
{
    private readonly ManifestService _net;
    private readonly string? _token;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public InstallState State { get; private set; }

    public Installer(ManifestService net, string? token)
    {
        _net = net;
        _token = token;
        State = Json.Read<InstallState>(AppPaths.StateFile) ?? new InstallState();
    }

    public InstalledComponent? Installed(string id) =>
        State.Components.TryGetValue(id, out var c) ? c : null;

    public bool IsCurrent(PackComponent c)
    {
        var installed = Installed(c.Id);
        if (installed == null || installed.Version != c.Version) return false;
        return string.IsNullOrWhiteSpace(c.Sha256)
               || string.Equals(installed.Sha256, c.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void Save() => Json.Write(AppPaths.StateFile, State);

    public async Task InstallAsync(PackComponent c, string gameDir,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await InstallCoreAsync(c, gameDir, progress, ct);
            Save();
        }
        finally { _gate.Release(); }
    }

    private async Task InstallCoreAsync(PackComponent c, string gameDir,
        IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(c.Url))
            throw new InvalidOperationException($"{c.Id}: в манифесте нет URL");

        var cacheName = $"{c.Id}-{c.Version}.zip".Replace('/', '_');
        var zipPath = Path.Combine(AppPaths.CacheDir, cacheName);

        if (!File.Exists(zipPath) || !HashMatches(zipPath, c.Sha256))
        {
            progress?.Report(new InstallProgress(0, $"Скачивание {c.Name} {c.Version}…"));
            Log.Write($"download {c.Id} {c.Version} -> {c.Url}");
            var lastReport = DateTime.MinValue;
            var downloadProgress = new Progress<double>(p =>
            {
                if ((DateTime.UtcNow - lastReport).TotalMilliseconds < 120) return;
                lastReport = DateTime.UtcNow;
                progress?.Report(new InstallProgress(p * 0.7, $"Скачивание {c.Name}… {p:P0}"));
            });
            await _net.DownloadToFileAsync(c.Url, _token, zipPath, downloadProgress, ct);
        }

        if (!string.IsNullOrWhiteSpace(c.Sha256) && !HashMatches(zipPath, c.Sha256))
            throw new InvalidOperationException($"{c.Id}: SHA-256 не совпал — файл повреждён или подменён");

        progress?.Report(new InstallProgress(0.72, $"Распаковка {c.Name}…"));

        var staging = Path.Combine(AppPaths.CacheDir, "stage", c.Id);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        var previous = Installed(c.Id)?.Files ?? new List<string>();
        var backups = Installed(c.Id)?.Backups ?? new Dictionary<string, string>();
        List<string> files;

        try
        {
            if (string.Equals(c.Package, "sevo", StringComparison.OrdinalIgnoreCase))
                files = ExtractSevoPackage(zipPath, staging, c, gameDir, previous, backups);
            else
                files = ExtractPlainZip(zipPath, staging, c, gameDir, previous, backups);

            if (string.Equals(c.Kind, "runtime", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(c.ConfigFile))
                ApplyRuntimeConfig(Path.Combine(gameDir, c.ConfigFile));
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }

        progress?.Report(new InstallProgress(0.97, $"Готово: {c.Name}"));

        State.Components[c.Id] = new InstalledComponent
        {
            Id = c.Id,
            Version = c.Version,
            Sha256 = c.Sha256,
            Root = gameDir,
            Files = files,
            Backups = backups,
            InstalledAt = DateTime.UtcNow,
        };
    }

    private List<string> ExtractSevoPackage(string zipPath, string staging, PackComponent c, string gameDir,
        List<string> previous, Dictionary<string, string> backups)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var metaEntry = zip.GetEntry("sevo.mod.json")
                        ?? throw new InvalidOperationException($"{c.Id}: в пакете нет sevo.mod.json");

        string payloadRoot;
        using (var reader = new StreamReader(metaEntry.Open(), Encoding.UTF8))
        {
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            payloadRoot = doc.RootElement.TryGetProperty("payloadRoot", out var p)
                ? p.GetString() ?? "payload"
                : "payload";
        }

        var prefix = payloadRoot.TrimEnd('/') + "/";
        var target = string.IsNullOrWhiteSpace(c.Target)
            ? Path.Combine("BepInEx", "plugins", "SevoManaged", c.Id)
            : c.Target;

        var found = false;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                ExtractEntry(entry, staging, entry.FullName[prefix.Length..]);
                found = true;
            }
            else if (!string.Equals(entry.FullName, "sevo.mod.json", StringComparison.OrdinalIgnoreCase))
            {
                // Documentation stays in the archive; only the payload is deployed.
            }
        }

        if (!found)
            throw new InvalidOperationException($"{c.Id}: пустой payload «{payloadRoot}»");

        return SyncInto(staging, Path.Combine(gameDir, target), gameDir, previous, backups, isPatch: false);
    }

    private List<string> ExtractPlainZip(string zipPath, string staging, PackComponent c, string gameDir,
        List<string> previous, Dictionary<string, string> backups)
    {
        using var zip = ZipFile.OpenRead(zipPath);

        // Optional: strip a single shared root directory ("Starship-Uplink-0.2.3-win-x64/...").
        var commonRoot = c.StripRoot
            ? CommonRoot(zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).Select(e => e.FullName))
            : "";

        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (!string.IsNullOrEmpty(commonRoot))
            {
                if (!name.StartsWith(commonRoot, StringComparison.OrdinalIgnoreCase))
                    continue;
                name = name[commonRoot.Length..];
            }
            ExtractEntry(entry, staging, name);
        }

        var target = string.IsNullOrWhiteSpace(c.Target) ? "." : c.Target;
        var isPatch = string.Equals(c.Kind, "patch", StringComparison.OrdinalIgnoreCase);
        return SyncInto(staging, Path.Combine(gameDir, target), gameDir, previous, backups, isPatch);
    }

    private static string CommonRoot(IEnumerable<string> names)
    {
        var firstSegments = names
            .Select(n => n.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 1)
            .Select(parts => parts[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (firstSegments.Count != 1) return "";
        var root = firstSegments[0] + "/";

        // Only treat it as a wrapper if every file lives under it.
        foreach (var full in names)
        {
            var n = full.Replace('\\', '/');
            if (!n.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "";
        }
        return root;
    }

    private static void ExtractEntry(ZipArchiveEntry entry, string root, string relativeName)
    {
        relativeName = relativeName.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(relativeName)) return;

        var destination = Path.GetFullPath(Path.Combine(root, relativeName));
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ZIP содержит небезопасный путь: " + relativeName);

        if (relativeName.EndsWith('/'))
        {
            Directory.CreateDirectory(destination);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        entry.ExtractToFile(destination, overwrite: true);
    }

    private static List<string> SyncInto(string staging, string targetDir, string gameDir,
        List<string> previous, Dictionary<string, string> backups, bool isPatch)
    {
        Directory.CreateDirectory(targetDir);
        var gameFull = Path.GetFullPath(gameDir);
        var staged = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).ToList();
        var newFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var source in staged)
        {
            var relative = Path.GetRelativePath(staging, source);
            var destination = Path.Combine(targetDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            if (isPatch && File.Exists(destination) && !previous.Contains(ToRel(gameFull, destination)))
                BackupFile(destination, gameDir, backups);

            File.Copy(source, destination, overwrite: true);
            newFiles.Add(ToRel(gameFull, destination));
        }

        foreach (var old in previous)
        {
            if (newFiles.Contains(old)) continue;
            var path = Path.Combine(gameFull, old);
            if (!path.StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase)) continue;
            TryDelete(path);
        }

        return newFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void BackupFile(string file, string gameDir, Dictionary<string, string> backups)
    {
        var relative = ToRel(Path.GetFullPath(gameDir), file);
        if (backups.ContainsKey(relative)) return;

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupPath = Path.Combine(AppPaths.BackupDir, stamp, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
        File.Copy(file, backupPath, overwrite: true);
        backups[relative] = backupPath;
    }

    private static string ToRel(string root, string path) =>
        Path.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');

    private static void ApplyRuntimeConfig(string configPath)
    {
        if (!File.Exists(configPath))
        {
            Log.Write($"config not found yet: {configPath}");
            return;
        }

        var lines = File.ReadAllLines(configPath).ToList();
        var section = "";
        var chainloader = -1;
        var keyLine = -1;

        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                section = trimmed[1..^1].Trim();
                if (section.Equals("Chainloader", StringComparison.OrdinalIgnoreCase)) chainloader = i;
                continue;
            }

            if (section.Equals("Chainloader", StringComparison.OrdinalIgnoreCase) &&
                trimmed.StartsWith("HideManagerGameObject", StringComparison.OrdinalIgnoreCase))
                keyLine = i;
        }

        if (keyLine >= 0)
        {
            lines[keyLine] = "HideManagerGameObject = true";
        }
        else if (chainloader >= 0)
        {
            lines.Insert(chainloader + 1, "HideManagerGameObject = true");
        }
        else
        {
            lines.Add("");
            lines.Add("[Chainloader]");
            lines.Add("HideManagerGameObject = true");
        }

        File.WriteAllLines(configPath, lines);
    }

    public async Task RemoveAsync(string id, string gameDir, IProgress<InstallProgress>? progress)
    {
        await _gate.WaitAsync();
        try
        {
            if (!State.Components.TryGetValue(id, out var installed)) return;

            progress?.Report(new InstallProgress(0, $"Удаление {id}…"));
            foreach (var relative in installed.Files)
            {
                var path = Path.Combine(gameDir, relative.Replace('/', Path.DirectorySeparatorChar));
                TryDelete(path);
            }

            foreach (var (relative, backup) in installed.Backups)
            {
                if (!File.Exists(backup)) continue;
                var path = Path.Combine(gameDir, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(backup, path, overwrite: true);
            }

            State.Components.Remove(id);
            Save();
        }
        finally { _gate.Release(); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) { Log.Write($"delete {path}: {ex.Message}"); }
    }

    public static bool HashMatches(string path, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return true;
        try
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return hash.Equals(expected.Trim().ToLowerInvariant(), StringComparison.Ordinal);
        }
        catch { return false; }
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
