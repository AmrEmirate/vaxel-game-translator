using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using GameTranslator.Core.Models;

namespace GameTranslator.App.Services;

public sealed class PackManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly HttpClient _httpClient = new();

    public string AppBaseDirectory { get; }
    public string PacksDirectory { get; }
    public string LocalCatalogPath { get; }

    public PackManagerService(string? baseDir = null)
    {
        AppBaseDirectory = baseDir ?? AppContext.BaseDirectory;
        PacksDirectory = Path.Combine(AppBaseDirectory, "packs");
        LocalCatalogPath = Path.Combine(AppBaseDirectory, "catalog.json");
        Directory.CreateDirectory(PacksDirectory);
    }

    public async Task<CatalogManifest> LoadCatalogAsync(string? remoteCatalogUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(remoteCatalogUrl))
        {
            try
            {
                var json = await _httpClient.GetStringAsync(remoteCatalogUrl);
                var remote = JsonSerializer.Deserialize<CatalogManifest>(json, JsonOptions);
                if (remote is not null) return remote;
            }
            catch
            {
                // Fallback to local catalog when offline
            }
        }

        if (File.Exists(LocalCatalogPath))
        {
            var json = await File.ReadAllTextAsync(LocalCatalogPath);
            return JsonSerializer.Deserialize<CatalogManifest>(json, JsonOptions) ?? new CatalogManifest();
        }

        return new CatalogManifest();
    }

    public List<GameProfile> GetInstalledPacks()
    {
        var list = new List<GameProfile>();
        if (!Directory.Exists(PacksDirectory)) return list;

        foreach (var dir in Directory.GetDirectories(PacksDirectory))
        {
            var profilePath = Path.Combine(dir, "profile.json");
            if (!File.Exists(profilePath)) continue;

            try
            {
                var json = File.ReadAllText(profilePath);
                var profile = JsonSerializer.Deserialize<GameProfile>(json, JsonOptions);
                if (profile is not null)
                {
                    list.Add(profile);
                }
            }
            catch
            {
                // Skip malformed pack profile
            }
        }

        return list;
    }

    public string GetPackDatabasePath(string gameId)
        => Path.Combine(PacksDirectory, gameId, "translations.db");

    public bool IsPackInstalled(string gameId)
        => File.Exists(Path.Combine(PacksDirectory, gameId, "profile.json"))
           && File.Exists(GetPackDatabasePath(gameId));

    public async Task<string> DownloadAndInstallPackAsync(GameProfile profile, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile.PackUrl))
            throw new InvalidOperationException($"Pack URL is not configured for {profile.Title}.");

        var targetDir = Path.Combine(PacksDirectory, profile.GameId);
        Directory.CreateDirectory(targetDir);

        var tempZip = Path.Combine(Path.GetTempPath(), $"{profile.GameId}_pack.zip");
        using (var response = await _httpClient.GetAsync(profile.PackUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength ?? -1L;

            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;
            while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;
                if (totalBytes > 0)
                {
                    progress?.Report((double)totalRead / totalBytes * 100.0);
                }
            }
        }

        ZipFile.ExtractToDirectory(tempZip, targetDir, overwriteFiles: true);
        File.Delete(tempZip);

        // Ensure profile.json exists even if zip only contained translations.db
        var profilePath = Path.Combine(targetDir, "profile.json");
        if (!File.Exists(profilePath))
        {
            await File.WriteAllTextAsync(profilePath, JsonSerializer.Serialize(profile, JsonOptions), ct);
        }

        return targetDir;
    }

    public static string InstallUnrealPakMod(string sourcePakPath, string gameContentPaksDir)
    {
        if (!File.Exists(sourcePakPath))
            throw new FileNotFoundException("Translation .pak file not found.", sourcePakPath);

        var modsDir = Path.Combine(gameContentPaksDir, "~mods");
        Directory.CreateDirectory(modsDir);

        var destPath = Path.Combine(modsDir, Path.GetFileName(sourcePakPath));
        File.Copy(sourcePakPath, destPath, overwrite: true);
        return destPath;
    }
}
