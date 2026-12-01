using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using SevoPack.Models;

namespace SevoPack.Services;

public sealed class ManifestService : IDisposable
{
    private static readonly Regex GitHubReleaseAsset = new(
        @"^https://github\.com/(?<owner>[^/]+)/(?<repo>[^/]+)/releases/(?:latest/download|download/(?<tag>[^/?#]+))/(?<asset>[^/?#]+)$",
        RegexOptions.Compiled);

    private readonly HttpClient _http = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromMinutes(15),
    };

    public ManifestService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SevoPack/1.0 (+https://github.com/rimgro/sevo-pack)");
    }

    public static bool IsGitHubUrl(string url) =>
        url.Contains("github.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    public static bool IsLocalPath(string url) =>
        !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
        !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static bool IsPrivate(string url) =>
        url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("github.com", StringComparison.OrdinalIgnoreCase);

    public async Task<string> GetStringAsync(string url, string? token, CancellationToken ct)
    {
        if (IsLocalPath(url))
            return await File.ReadAllTextAsync(url, ct);

        using var response = await SendAsync(url, token, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    public async Task<PackManifest?> LoadManifestAsync(string url, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        var json = await GetStringAsync(url, token, ct);
        var manifest = JsonSerializer.Deserialize<PackManifest>(json, Json.Options);
        return manifest;
    }

    public async Task DownloadToFileAsync(string url, string? token, string targetPath,
        IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);

        if (IsLocalPath(url))
        {
            File.Copy(url, targetPath, overwrite: true);
            progress?.Report(1);
            return;
        }

        using var response = await SendAsync(url, token, ct);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1;
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        var temp = targetPath + ".part";

        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                         1 << 16, useAsync: true))
        {
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        if (File.Exists(targetPath)) File.Delete(targetPath);
        File.Move(temp, targetPath);
    }

    private async Task<HttpResponseMessage> SendAsync(string url, string? token, CancellationToken ct)
    {
        token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        if (token != null) token = new string(token.Where(c => !char.IsControl(c)).ToArray());

        // Private release assets must go through the API; the /releases/download/ endpoint
        // does not accept a bearer token for private repositories.
        var match = GitHubReleaseAsset.Match(url);
        if (match.Success && token != null)
        {
            var owner = match.Groups["owner"].Value;
            var repo = match.Groups["repo"].Value;
            var asset = match.Groups["asset"].Value;
            var tag = match.Groups["tag"].Success ? match.Groups["tag"].Value : "latest";
            var apiUrl = tag == "latest"
                ? $"https://api.github.com/repos/{owner}/{repo}/releases/latest"
                : $"https://api.github.com/repos/{owner}/{repo}/releases/tags/{tag}";
            var assetUrl = await ResolveAssetAsync(apiUrl, asset, token, ct);
            if (assetUrl != null) url = assetUrl;
        }

        // GitHub's release CDN caches assets by URL; a fresh manifest must not be stale.
        if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) &&
            !url.Contains("cb=", StringComparison.Ordinal))
            url = url + (url.Contains('?') ? "&" : "?") + "cb=" + DateTime.UtcNow.Ticks;

        HttpResponseMessage? last = null;
        Exception? lastError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (token != null && IsGitHubUrl(url))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

                var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.IsSuccessStatusCode) return response;

                last?.Dispose();
                last = response;
                var code = (int)response.StatusCode;
                if (code != 404 && code != 408 && code != 429 && code < 500) return response;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lastError = ex;
            }

            // A release asset can disappear for a moment while CI re-uploads it.
            if (attempt < 3) await Task.Delay(700 * (attempt + 1), ct);
        }

        if (last != null) return last;
        throw lastError ?? new HttpRequestException("request failed");
    }

    private async Task<string?> ResolveAssetAsync(string releaseApiUrl, string assetName, string token,
        CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, releaseApiUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("assets", out var assets)) return null;

        foreach (var item in assets.EnumerateArray())
        {
            if (!item.TryGetProperty("name", out var nameProp)) continue;
            if (!string.Equals(nameProp.GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
            if (item.TryGetProperty("url", out var urlProp)) return urlProp.GetString();
        }

        return null;
    }

    public void Dispose() => _http.Dispose();
}
