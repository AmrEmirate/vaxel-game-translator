using System.Text.Json.Serialization;

namespace GameTranslator.Core.Models;

public enum TranslationMode
{
    DirectHook,
    ModInstaller,
    OcrSafe
}

public sealed class GameProfile
{
    [JsonPropertyName("game_id")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("process_name")]
    public string ProcessName { get; set; } = string.Empty;

    [JsonPropertyName("engine")]
    public string Engine { get; set; } = "unknown";

    [JsonPropertyName("has_anticheat")]
    public bool HasAnticheat { get; set; }

    [JsonPropertyName("recommended_mode")]
    public string RecommendedMode { get; set; } = "direct_hook";

    [JsonPropertyName("hook_adapter")]
    public string HookAdapter { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("pack_url")]
    public string? PackUrl { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("entry_count")]
    public int EntryCount { get; set; }

    /// <summary>
    /// Enforces Dual-Mode anti-ban security rule (BAB 5.1):
    /// If has_anticheat is true, Direct Hook / memory reading is strictly blocked
    /// and the mode is locked to Screen OCR.
    /// </summary>
    public TranslationMode ResolveEffectiveMode(TranslationMode? requestedMode = null)
    {
        if (HasAnticheat)
        {
            return TranslationMode.OcrSafe;
        }

        if (requestedMode.HasValue)
        {
            return requestedMode.Value;
        }

        return RecommendedMode.ToLowerInvariant() switch
        {
            "ocr_safe" => TranslationMode.OcrSafe,
            "mod_installer" => TranslationMode.ModInstaller,
            _ => TranslationMode.DirectHook
        };
    }

    public bool IsHookAllowed => !HasAnticheat;
}

public sealed class CatalogManifest
{
    [JsonPropertyName("catalog_version")]
    public string CatalogVersion { get; set; } = "1.0.0";

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;

    [JsonPropertyName("games")]
    public List<GameProfile> Games { get; set; } = new();
}
