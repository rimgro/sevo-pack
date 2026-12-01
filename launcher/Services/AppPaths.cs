using System.Text.Json;
using System.Text.Json.Serialization;

namespace SevoPack.Services;

public static class AppPaths
{
    public static string BaseDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SevoPack");

    public static string ConfigFile => Path.Combine(BaseDir, "config.json");
    public static string StateFile => Path.Combine(BaseDir, "state.json");
    public static string CacheDir => Path.Combine(BaseDir, "cache");
    public static string ToolsDir => Path.Combine(BaseDir, "tools");
    public static string BackupDir => Path.Combine(BaseDir, "backup");
    public static string LogFile => Path.Combine(BaseDir, "launcher.log");

    public static void Ensure()
    {
        Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(ToolsDir);
        Directory.CreateDirectory(BackupDir);
    }
}

public sealed class AppConfig
{
    [JsonPropertyName("gamePath")] public string? GamePath { get; set; }

    /// <summary>DPAPI-protected base64 token for the private manifest.</summary>
    [JsonPropertyName("token")] public string? TokenProtected { get; set; }

    [JsonPropertyName("publicManifestUrl")] public string PublicManifestUrl { get; set; } =
        "https://github.com/rimgro/sevo-pack/releases/download/pack/pack.json";

    [JsonPropertyName("privateManifestUrl")] public string PrivateManifestUrl { get; set; } =
        "https://github.com/rimgro/sevo-pack-private/releases/download/pack/pack.private.json";

    [JsonPropertyName("disabled")] public HashSet<string> Disabled { get; set; } = new();

    [JsonPropertyName("autoUpdate")] public bool AutoUpdate { get; set; } = true;

    [JsonPropertyName("chosen")] public HashSet<string> Chosen { get; set; } = new();

    [JsonIgnore] public string? Token
    {
        get => TokenStore.Unprotect(TokenProtected)?.Trim();
        set => TokenProtected = TokenStore.Protect(value);
    }
}

public static class TokenStore
{
    public static string? Protect(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value.Trim());
            if (OperatingSystem.IsWindows())
            {
                var enc = System.Security.Cryptography.ProtectedData.Protect(
                    bytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(enc);
            }
            return "plain:" + Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    public static string? Unprotect(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            if (value.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var enc = Convert.FromBase64String(value[6..]);
                var bytes = System.Security.Cryptography.ProtectedData.Unprotect(
                    enc, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                return Sanitize(System.Text.Encoding.UTF8.GetString(bytes));
            }
            if (value.StartsWith("plain:", StringComparison.Ordinal))
                return Sanitize(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value[6..])));
            return Sanitize(value);
        }
        catch { return null; }
    }

    private static string Sanitize(string value) =>
        new(value.Where(c => !char.IsControl(c)).ToArray());
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static T? Read<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
        }
        catch { return null; }
    }

    public static void Write<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}

public static class Log
{
    public static event Action<string>? Line;

    public static void Write(string message)
    {
        var text = $"[{DateTime.Now:HH:mm:ss}] {message}";
        try
        {
            Directory.CreateDirectory(AppPaths.BaseDir);
            File.AppendAllText(AppPaths.LogFile, text + Environment.NewLine);
        }
        catch { }
        Line?.Invoke(text);
    }
}
