using System.Text.Json;
using SevoPack.Models;
using SevoPack.Services;

var failures = 0;
void Check(bool condition, string message)
{
    Console.WriteLine((condition ? "  ok   " : "  FAIL ") + message);
    if (!condition) failures++;
}

var packDir = args.Length > 0 ? Path.GetFullPath(args[0]) : "../../pack";
var privatePackDir = args.Length > 1 ? Path.GetFullPath(args[1]) : "../../../sevo-pack-private/pack";
var searchDirs = new[]
{
    Path.Combine(packDir, "dist"),
    Path.Combine(privatePackDir, "dist"),
    "/tmp/opencode/evo/bepinex",
};

var port = 18080 + Random.Shared.Next(0, 500);
var server = new System.Net.HttpListener();
server.Prefixes.Add($"http://127.0.0.1:{port}/");
server.Start();
_ = Task.Run(async () =>
{
    while (server.IsListening)
    {
        try
        {
            var ctx = await server.GetContextAsync();
            var name = Path.GetFileName(ctx.Request.Url!.AbsolutePath);
            var file = searchDirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
            if (file != null)
            {
                ctx.Response.ContentType = "application/zip";
                await using var stream = File.OpenRead(file);
                ctx.Response.ContentLength64 = stream.Length;
                await stream.CopyToAsync(ctx.Response.OutputStream);
            }
            else ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch { break; }
    }
});

string NewGame()
{
    var game = Path.Combine(Path.GetTempPath(), "sevo-pack-test-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(game);
    File.WriteAllText(Path.Combine(game, "Starship EVO.exe"), "original-exe");
    Directory.CreateDirectory(Path.Combine(game, "BepInEx", "config"));
    File.WriteAllText(Path.Combine(game, "BepInEx", "config", "BepInEx.cfg"),
        "[General]\nenabled = true\n\n[Chainloader]\nHideManagerGameObject = false\n");
    return game;
}

void PointAtServer(PackManifest manifest)
{
    foreach (var component in manifest.Components)
        component.Url = $"http://127.0.0.1:{port}/{component.AssetName ?? Path.GetFileName(new Uri(component.Url).AbsolutePath)}";
}

AppPaths.Ensure();
var net = new ManifestService();
var real = Environment.GetEnvironmentVariable("SEVO_REAL") == "1";
var token = Environment.GetEnvironmentVariable("SEVO_TOKEN");
var installer = new Installer(net, token);

var publicManifestUrl = "https://github.com/rimgro/sevo-pack/releases/download/pack/pack.json";
var privateManifestUrl = "https://github.com/rimgro/sevo-pack-private/releases/download/pack/pack.private.json";

PackManifest manifest;
if (real)
{
    manifest = (await net.LoadManifestAsync(publicManifestUrl, null, CancellationToken.None))!;
}
else
{
    manifest = JsonSerializer.Deserialize<PackManifest>(
        File.ReadAllText(Path.Combine(packDir, "dist", "pack.json")), Json.Options)!;
    PointAtServer(manifest);
}

var game = NewGame();
Console.WriteLine("public pack: install all");
foreach (var component in manifest.Components)
{
    try
    {
        await installer.InstallAsync(component, game, null, CancellationToken.None);
        Check(installer.IsCurrent(component), $"{component.Id} {component.Version}");
    }
    catch (Exception ex) { Check(false, $"{component.Id}: {ex.Message}"); }
}

Check(File.Exists(Path.Combine(game, "winhttp.dll")), "BepInEx extracted to game root");
Check(File.Exists(Path.Combine(game, "BepInEx", "plugins", "StarshipInventorySyncFix.dll")), "sync fix in plugins");
Check(File.Exists(Path.Combine(game, "BepInEx", "plugins", "StarshipMultiplayerFix.dll")), "mp fix in plugins");
Check(manifest.Components.First(c => c.Id == "starship.assembler-tooltip").Default == false,
    "tooltip is optional in the manifest");
var cfg = File.ReadAllText(Path.Combine(game, "BepInEx", "config", "BepInEx.cfg"));
Check(cfg.Contains("HideManagerGameObject = true"), "Chainloader.HideManagerGameObject forced");

Console.WriteLine("public pack: reinstall is idempotent");
var before = installer.Installed("starship.inventory-sync-fix")!.Files.ToHashSet();
await installer.InstallAsync(manifest.Components.First(c => c.Id == "starship.inventory-sync-fix"), game, null, CancellationToken.None);
var after = installer.Installed("starship.inventory-sync-fix")!.Files.ToHashSet();
Check(before.SetEquals(after), "file list unchanged");

Console.WriteLine("public pack: remove");
await installer.RemoveAsync("starship.inventory-sync-fix", game, null);
Check(!File.Exists(Path.Combine(game, "BepInEx", "plugins", "StarshipInventorySyncFix.dll")), "dll removed");
Check(installer.Installed("starship.inventory-sync-fix") == null, "state entry removed");
Check(File.Exists(Path.Combine(game, "BepInEx", "plugins", "StarshipMultiplayerFix.dll")), "other mod untouched");

Console.WriteLine("local bundle: install from plain file paths");
var localGame = NewGame();
var localManifest = JsonSerializer.Deserialize<PackManifest>(
    File.ReadAllText(Path.Combine(packDir, "dist", "pack.json")), Json.Options)!;
foreach (var component in localManifest.Components)
{
    var name = component.AssetName ?? Path.GetFileName(new Uri(component.Url).AbsolutePath);
    var file = searchDirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    if (file == null) { Check(false, "missing local asset " + name); continue; }
    component.Url = file;
}
foreach (var component in localManifest.Components)
{
    try
    {
        await installer.InstallAsync(component, localGame, null, CancellationToken.None);
        Check(installer.IsCurrent(component), "local " + component.Id);
    }
    catch (Exception ex) { Check(false, "local " + component.Id + ": " + ex.Message); }
}
Check(File.Exists(Path.Combine(localGame, "BepInEx", "plugins", "StarshipMultiplayerFix.dll")),
    "local file install deployed plugins");
Directory.Delete(localGame, true);

var privateManifestPath = Path.Combine(privatePackDir, "dist", "pack.private.json");
if (real || File.Exists(privateManifestPath))
{
    Console.WriteLine("private pack: patch install + backup + restore");
    var privateManifest = real
        ? (await net.LoadManifestAsync(privateManifestUrl, token, CancellationToken.None))!
        : JsonSerializer.Deserialize<PackManifest>(File.ReadAllText(privateManifestPath), Json.Options)!;
    if (!real) PointAtServer(privateManifest);

    var patchGame = NewGame();
    var patch = privateManifest.Components[0];
    try
    {
        await installer.InstallAsync(patch, patchGame, null, CancellationToken.None);
        Check(File.ReadAllText(Path.Combine(patchGame, "Starship EVO.exe")) != "original-exe",
            "game exe replaced by patch");
        Check(File.Exists(Path.Combine(patchGame, "Starship EVO_Data", "Plugins", "x86_64", "steam_settings", "configs.user.ini")),
            "steam_settings deployed");

        await installer.RemoveAsync(patch.Id, patchGame, null);
        Check(File.ReadAllText(Path.Combine(patchGame, "Starship EVO.exe")) == "original-exe",
            "original exe restored on removal");
        Check(!File.Exists(Path.Combine(patchGame, "Starship EVO_Data", "Plugins", "x86_64", "steam_api64.dll")),
            "patch-only files removed on removal");
    }
    catch (Exception ex) { Check(false, patch.Id + ": " + ex.Message); }

    Directory.Delete(patchGame, true);
}
else
{
    Console.WriteLine("  skip private pack (not built)");
}

Directory.Delete(game, true);
server.Stop();
Console.WriteLine(failures == 0 ? "PASS" : $"{failures} FAILURE(S)");
return failures == 0 ? 0 : 1;
