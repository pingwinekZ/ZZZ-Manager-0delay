using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZZZManager.Core;

/// <summary>One download candidate from the latest GitHub release of the app.</summary>
public sealed record UpdateRelease(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string AssetName,
    string DownloadUrl,
    string? ChecksumUrl);

/// <summary>
/// Pure helpers for the GitHub Releases update feed: version parsing and comparison, release
/// JSON selection of the win-x64 package asset and its SHA-256 checksum, and hash checks.
/// </summary>
public static class AppUpdate
{
    public const string Repository = "pingwinekZ/ZZZ-Manager-0delay";

    public static string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{Repository}/releases/latest";

    public static string ReleasesPageUrl =>
        $"https://github.com/{Repository}/releases/latest";

    private static readonly Regex PackageAssetPattern = new(
        @"^ZZZManager-.+-win-x64\.zip$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Sha256Pattern = new(
        @"\b[0-9a-fA-F]{64}\b",
        RegexOptions.CultureInvariant);

    /// <summary>Current app version as a three-part version (for example 0.1.0).</summary>
    public static Version CurrentVersion
    {
        get
        {
            return Version.TryParse(AppInfo.Version, out var parsed)
                ? Normalize(parsed)
                : new Version(0, 0, 0);
        }
    }

    public static bool IsPackageAsset(string? assetName)
    {
        return !string.IsNullOrWhiteSpace(assetName)
            && PackageAssetPattern.IsMatch(assetName.Trim());
    }

    /// <summary>Reads a release tag like "v0.2.0", "0.2.0" or "v0.2.0-beta" into a version.</summary>
    public static bool TryParseTagVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var cut = text.IndexOfAny(['-', '+']);
        if (cut >= 0)
        {
            text = text[..cut];
        }

        if (!Version.TryParse(text, out var parsed))
        {
            return false;
        }

        version = Normalize(parsed);
        return version > new Version(0, 0, 0);
    }

    public static bool IsNewerVersion(Version current, Version latest)
    {
        return Normalize(latest) > Normalize(current);
    }

    /// <summary>
    /// Parses the GitHub "latest release" JSON and picks the first win-x64 package asset.
    /// Returns null when the JSON is not a published release with a package asset.
    /// </summary>
    public static UpdateRelease? ParseLatestRelease(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (IsTrue(root, "draft") || IsTrue(root, "prerelease"))
            {
                return null;
            }

            var tagName = GetString(root, "tag_name")?.Trim();
            if (!TryParseTagVersion(tagName, out var version))
            {
                return null;
            }

            string? assetName = null;
            string? downloadUrl = null;
            var checksumUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var name = GetString(asset, "name")?.Trim();
                    var url = GetString(asset, "browser_download_url")?.Trim();
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    {
                        continue;
                    }

                    if (IsPackageAsset(name))
                    {
                        assetName ??= name;
                        downloadUrl ??= url;
                    }
                    else if (name.EndsWith(".zip.sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrls[name] = url;
                    }
                }
            }

            if (assetName is null || downloadUrl is null)
            {
                return null;
            }

            checksumUrls.TryGetValue(assetName + ".sha256", out var checksumUrl);
            var releaseUrl = GetString(root, "html_url")?.Trim();
            if (string.IsNullOrWhiteSpace(releaseUrl))
            {
                releaseUrl = ReleasesPageUrl;
            }

            return new UpdateRelease(
                version,
                tagName!,
                releaseUrl,
                assetName,
                downloadUrl,
                checksumUrl);
        }
    }

    /// <summary>Extracts the first 64-digit SHA-256 hash from a checksum file or line.</summary>
    public static string? ParseSha256(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var match = Sha256Pattern.Match(content);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool HashesMatch(string? expected, string? actual)
    {
        return !string.IsNullOrWhiteSpace(expected)
            && !string.IsNullOrWhiteSpace(actual)
            && string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static Version Normalize(Version version)
    {
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build));
    }

    private static bool IsTrue(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.True;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}

/// <summary>Downloads release information and files from GitHub Releases.</summary>
public sealed class GitHubUpdateClient : IDisposable
{
    private readonly HttpClient _http;

    public GitHubUpdateClient(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd($"ZZZManager/{AppInfo.Version}"))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZZZManager");
        }
    }

    public async Task<UpdateRelease?> GetLatestReleaseAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AppUpdate.LatestReleaseApiUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(
                $"No public release was found at github.com/{AppUpdate.Repository}.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub returned HTTP {(int)response.StatusCode} while checking for updates.");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return AppUpdate.ParseLatestRelease(json);
    }

    public async Task<string> GetTextAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Download failed with HTTP {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DownloadFileAsync(string url, string destinationPath, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = destinationPath + ".download";
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Download failed with HTTP {(int)response.StatusCode}.");
            }

            await using (var file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of a partial download.
            }
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}

/// <summary>Download verification and staged package paths for the update installer.</summary>
public static class AppUpdatePackage
{
    public static string UpdatesDirectory => Path.Combine(AppPaths.DataDirectory, "updates");

    public static string PackagePath(UpdateRelease release)
    {
        return Path.Combine(UpdatesDirectory, release.AssetName);
    }

    /// <summary>
    /// Downloads the release zip, checks it against the release's .sha256 asset and returns the
    /// saved path. Throws <see cref="InvalidOperationException"/> on any failure.
    /// </summary>
    public static async Task<string> DownloadAndVerifyAsync(
        GitHubUpdateClient client,
        UpdateRelease release,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(release.ChecksumUrl))
        {
            throw new InvalidOperationException(
                "The release has no SHA-256 checksum file, so the update was not downloaded.");
        }

        var checksumText = await client.GetTextAsync(release.ChecksumUrl!, cancellationToken).ConfigureAwait(false);
        var expected = AppUpdate.ParseSha256(checksumText);
        if (expected is null)
        {
            throw new InvalidOperationException("The release checksum file is not valid.");
        }

        var zipPath = PackagePath(release);
        await client.DownloadFileAsync(release.DownloadUrl, zipPath, cancellationToken).ConfigureAwait(false);
        var actual = AppUpdate.ComputeFileSha256(zipPath);
        if (!AppUpdate.HashesMatch(expected, actual))
        {
            try
            {
                File.Delete(zipPath);
            }
            catch
            {
                // Best-effort cleanup of a bad download.
            }

            throw new InvalidOperationException(
                "The downloaded update did not match its SHA-256 checksum and was removed.");
        }

        return zipPath;
    }
}
