using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using GameTranslator.Core.Models;
using GameTranslator.Core.Services;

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
    public string AdaptersDirectory { get; }
    public string LocalCatalogPath { get; }

    public PackManagerService(string? baseDir = null)
    {
        AppBaseDirectory = baseDir ?? AppContext.BaseDirectory;
        PacksDirectory = Path.Combine(AppBaseDirectory, "packs");
        AdaptersDirectory = Path.Combine(AppBaseDirectory, "adapters");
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
            throw new InvalidOperationException($"Pack URL belum dikonfigurasi untuk {profile.Title}.");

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

        var profilePath = Path.Combine(targetDir, "profile.json");
        if (!File.Exists(profilePath))
        {
            await File.WriteAllTextAsync(profilePath, JsonSerializer.Serialize(profile, JsonOptions), ct);
        }

        return targetDir;
    }

    /// <summary>
    /// Mengimpor file CSV lokal (kolom: source_text,target_text,context atau dipisah koma/tab)
    /// langsung menjadi Game Pack (profile.json + translations.db) di folder packs/.
    /// </summary>
    public async Task<int> ImportCsvAsPackAsync(string csvPath, GameProfile profile)
    {
        var targetDir = Path.Combine(PacksDirectory, profile.GameId);
        Directory.CreateDirectory(targetDir);

        var dbPath = Path.Combine(targetDir, "translations.db");
        using var db = new TranslationDatabaseService();
        db.Open(dbPath, preloadIntoMemory: false);

        int count = 0;
        var lines = await File.ReadAllLinesAsync(csvPath);
        foreach (var rawLine in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;
            var parts = ParseCsvLine(rawLine);
            if (parts.Count < 2) continue;

            var src = parts[0].Trim();
            var tgt = parts[1].Trim();
            var ctx = parts.Count >= 3 ? parts[2].Trim() : null;
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(tgt)) continue;

            db.UpsertTranslation(src, tgt, string.IsNullOrEmpty(ctx) ? null : ctx);
            count++;
        }

        profile.EntryCount = count;
        var profilePath = Path.Combine(targetDir, "profile.json");
        await File.WriteAllTextAsync(profilePath, JsonSerializer.Serialize(profile, JsonOptions));
        return count;
    }

    public string InstallUe4ssLuaAdapter(string gameBinariesWin64Dir)
    {
        var sourceLua = Path.Combine(AdaptersDirectory, "ue4ss", "ue4ss_subtitle_pipe.lua");
        if (!File.Exists(sourceLua))
            throw new FileNotFoundException("File adapter ue4ss_subtitle_pipe.lua tidak ditemukan.", sourceLua);

        var modDir = Path.Combine(gameBinariesWin64Dir, "Mods", "VaxelSubtitlePipe");
        var scriptsDir = Path.Combine(modDir, "Scripts");
        Directory.CreateDirectory(scriptsDir);

        var destLua = Path.Combine(scriptsDir, "main.lua");
        File.Copy(sourceLua, destLua, overwrite: true);
        File.WriteAllText(Path.Combine(modDir, "enabled.txt"), string.Empty);
        return modDir;
    }

    public static string InstallUnrealPakMod(string sourcePakPath, string gameContentPaksDir)
    {
        if (!File.Exists(sourcePakPath))
            throw new FileNotFoundException("File mod .pak tidak ditemukan.", sourcePakPath);

        var modsDir = Path.Combine(gameContentPaksDir, "~mods");
        Directory.CreateDirectory(modsDir);

        var destPath = Path.Combine(modsDir, Path.GetFileName(sourcePakPath));
        File.Copy(sourcePakPath, destPath, overwrite: true);
        return destPath;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        bool inQuotes = false;
        var current = new System.Text.StringBuilder();

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result;
    }
}
