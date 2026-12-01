using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SevoPack.Services;

public sealed class GameLocation
{
    public string Path { get; init; } = "";
    public bool HasExecutable { get; init; }
    public bool HasBepInEx { get; init; }
    public bool HasGoldberg { get; init; }
    public bool HasAppIdFile { get; init; }
    public string? Problem { get; init; }
    public bool IsValid => HasExecutable;
}

public static class GameLocator
{
    public const string ExecutableName = "Starship EVO.exe";

    public static GameLocation Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return new GameLocation { Path = path ?? "", Problem = "Папка не найдена" };

        var exe = Path.Combine(path, ExecutableName);
        var bep = Directory.Exists(Path.Combine(path, "BepInEx"));
        var goldberg = Directory.Exists(Path.Combine(path, "Starship EVO_Data", "Plugins", "x86_64", "steam_settings"))
                       || File.Exists(Path.Combine(path, "Starship EVO_Data", "Plugins", "x86_64", "libsteam_api.so"));

        return new GameLocation
        {
            Path = path,
            HasExecutable = File.Exists(exe),
            HasBepInEx = bep,
            HasGoldberg = goldberg,
            HasAppIdFile = File.Exists(Path.Combine(path, "steam_appid.txt")),
            Problem = File.Exists(exe) ? null : "В папке нет Starship EVO.exe",
        };
    }

    public static string? Find()
    {
        // Portable layout: the launcher sits inside the game folder (full transfer archive).
        var portable = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (File.Exists(Path.Combine(portable, ExecutableName)))
            return portable;

        foreach (var candidate in KnownCandidates())
            if (File.Exists(Path.Combine(candidate, ExecutableName)))
                return candidate;

        foreach (var root in SteamLibraries())
        {
            var path = Path.Combine(root, "steamapps", "common", "Starship EVO");
            if (File.Exists(Path.Combine(path, ExecutableName)))
                return path;
        }

        return null;
    }

    private static IEnumerable<string> KnownCandidates()
    {
        var drives = DriveInfo.GetDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
            .Select(d => d.RootDirectory.FullName);

        foreach (var drive in drives)
        {
            yield return Path.Combine(drive, "Games", "Starship EVO");
            yield return Path.Combine(drive, "Games", "Starship EVO 26w47a");
            yield return Path.Combine(drive, "SteamLibrary", "steamapps", "common", "Starship EVO");
            yield return Path.Combine(drive, "Program Files (x86)", "Steam", "steamapps", "common", "Starship EVO");
        }
    }

    private static IEnumerable<string> SteamLibraries()
    {
        if (!OperatingSystem.IsWindows()) yield break;

        var steamPath = ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                        ?? ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");

        if (string.IsNullOrWhiteSpace(steamPath)) yield break;
        steamPath = steamPath.Replace('/', '\\');
        yield return steamPath;

        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;

        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"(?<p>[^\"]+)\""))
        {
            var p = m.Groups["p"].Value.Replace(@"\\", @"\");
            if (Directory.Exists(p)) yield return p;
        }
    }

    private static string? ReadRegistry(RegistryKey root, string key, string value)
    {
        try
        {
            using var k = root.OpenSubKey(key);
            return k?.GetValue(value) as string;
        }
        catch { return null; }
    }
}
