using System.Text.Json.Serialization;

namespace SevoPack.Models;

public sealed class PackManifest
{
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;
    [JsonPropertyName("name")] public string Name { get; set; } = "SEVO Pack";
    [JsonPropertyName("launcher")] public LauncherInfo? Launcher { get; set; }
    [JsonPropertyName("components")] public List<PackComponent> Components { get; set; } = new();
}

public sealed class LauncherInfo
{
    [JsonPropertyName("version")] public string Version { get; set; } = "0.0.0";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
}

public sealed class PackComponent
{
    /// <summary>Stable package id, e.g. <c>justneutral.evofixes</c>.</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = "";

    [JsonPropertyName("name")] public string Name { get; set; } = "";

    [JsonPropertyName("description")] public string Description { get; set; } = "";

    /// <summary>runtime | mod | patch | tool</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "mod";

    [JsonPropertyName("version")] public string Version { get; set; } = "0.0.0";

    [JsonPropertyName("url")] public string Url { get; set; } = "";

    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";

    [JsonPropertyName("size")] public long Size { get; set; }

    /// <summary>Whether the component is installed by default on a fresh setup.</summary>
    [JsonPropertyName("default")] public bool Default { get; set; } = true;

    /// <summary>Component lives in the private manifest; never shown without a token.</summary>
    [JsonPropertyName("private")] public bool Private { get; set; }

    /// <summary>Zip layout: <c>sevo</c> (sevo.mod.json + payload) or <c>zip</c> (plain archive).</summary>
    [JsonPropertyName("package")] public string Package { get; set; } = "sevo";

    /// <summary>Relative game path the plain zip is extracted to. Ignored for sevo packages.</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = ".";

    /// <summary>Strip a single shared top-level folder inside the archive (Uplink-style zips).</summary>
    [JsonPropertyName("stripRoot")] public bool StripRoot { get; set; }

    /// <summary>Release asset file name (used for private API URLs and diagnostics).</summary>
    [JsonPropertyName("assetName")] public string? AssetName { get; set; }

    [JsonPropertyName("requires")] public List<string> Requires { get; set; } = new();

    /// <summary>For kind=runtime: relative path to the config file whose setting must be forced.</summary>
    [JsonPropertyName("configFile")] public string? ConfigFile { get; set; }

    public override string ToString() => $"{Id} {Version}";
}

public sealed class InstalledComponent
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("root")] public string Root { get; set; } = "";
    [JsonPropertyName("files")] public List<string> Files { get; set; } = new();
    /// <summary>File path -> backup path for files overwritten by a patch component.</summary>
    [JsonPropertyName("backups")] public Dictionary<string, string> Backups { get; set; } = new();
    [JsonPropertyName("installedAt")] public DateTime InstalledAt { get; set; }
}

public sealed class InstallState
{
    [JsonPropertyName("components")] public Dictionary<string, InstalledComponent> Components { get; set; } = new();
}
