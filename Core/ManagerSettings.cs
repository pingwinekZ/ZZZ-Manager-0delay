using System.Text.Json;

namespace ZZZManager.Core;

/// <summary>
/// Runtime settings for the local manager server, persisted in the build output's
/// <c>Data/manager_settings.json</c>. Defaults mirror the website contract: port 8765, enabled,
/// no dry-run, loopback origins always allowed on any port, and the public zenless-optimizer
/// GitHub Pages site allowed by default.
/// </summary>
public sealed class ManagerSettings
{
    public const int DefaultPort = 8765;

    /// <summary>Origin of the public zenless-optimizer site (https://pingwinekz.github.io/zenless-optimizer-0delay/).</summary>
    public const string DefaultSiteOrigin = "https://pingwinekz.github.io";

    public int Port { get; set; } = DefaultPort;
    public bool Enabled { get; set; } = true;
    public bool DryRun { get; set; }

    /// <summary>Use the in-game Drive Disc filter for scans and agent recognition. Default on.</summary>
    public bool UseInGameFilters { get; set; } = true;

    /// <summary>Check GitHub Releases for a newer app version on startup. Default on.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>
    /// Additional origins beyond localhost/127.0.0.1/[::1]. Defaults to the public zenless-optimizer
    /// site origin; users can add or remove entries in the app.
    /// </summary>
    public List<string> AllowedOrigins { get; set; } = new() { DefaultSiteOrigin };


    public static string SettingsPath => Path.Combine(AppPaths.DataDirectory, "manager_settings.json");

    public static ManagerSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(SettingsPath), JsonDefaults.Settings);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on unreadable settings.
        }

        return new ManagerSettings();
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temp = SettingsPath + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonDefaults.Settings));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
            }
        }
    }

    public void Normalize()
    {
        if (Port is < 1 or > 65535)
        {
            Port = DefaultPort;
        }

        AllowedOrigins ??= new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>();
        foreach (var raw in AllowedOrigins)
        {
            var key = NormalizeOrigin(raw);
            if (key is not null && seen.Add(key))
            {
                normalized.Add(key);
            }
        }

        AllowedOrigins = normalized;
    }

    /// <summary>True when the browser Origin header is allowed to call the local server.</summary>
    public bool IsOriginAllowed(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.AbsolutePath.Length > 1)
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            return false;
        }

        // Loopback origins (localhost, 127.0.0.1, [::1]) on any port are always allowed.
        if (uri.IsLoopback)
        {
            return true;
        }

        var normalized = NormalizeOrigin(origin);
        if (normalized is null)
        {
            return false;
        }

        foreach (var allowed in AllowedOrigins ?? new List<string>())
        {
            if (string.Equals(NormalizeOrigin(allowed), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string? NormalizeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return null;
        }

        var trimmed = origin.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        var builder = new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port);
        return builder.Uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }
}
