using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AHKManager;

public sealed class AppSettings
{
    public const string DefaultUpdateManifestUrl =
        "https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json";
    public const string DefaultSupabaseProjectUrl =
        "https://aqtblobtuwuvaegswius.supabase.co";
    public const string DefaultSupabasePublishableKey =
        "sb_publishable_4xY130L86rXAo9JWTfAquQ_CXsYkkYK";

    public string ScriptsFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AHK Manager",
        "Scripts");

    public string Language { get; set; } = "ru";
    public string Theme { get; set; } = "dark";
    public bool RunScriptsAsAdministrator { get; set; }
    [JsonIgnore]
    public string SupabaseProjectUrl { get; set; } = DefaultSupabaseProjectUrl;
    [JsonIgnore]
    public string SupabasePublishableKey { get; set; } = DefaultSupabasePublishableKey;
    [JsonPropertyName(nameof(SupabaseProjectUrl))]
    public string ProtectedSupabaseProjectUrl
    {
        get => Protect(SupabaseProjectUrl);
        set => SupabaseProjectUrl = Unprotect(value);
    }
    [JsonPropertyName(nameof(SupabasePublishableKey))]
    public string ProtectedSupabasePublishableKey
    {
        get => Protect(SupabasePublishableKey);
        set => SupabasePublishableKey = Unprotect(value);
    }
    [JsonIgnore]
    public string SupabaseSessionProjectUrl { get; set; } = string.Empty;
    [JsonIgnore]
    public string SupabaseRefreshToken { get; set; } = string.Empty;
    [JsonPropertyName(nameof(SupabaseSessionProjectUrl))]
    public string ProtectedSupabaseSessionProjectUrl
    {
        get => Protect(SupabaseSessionProjectUrl);
        set => SupabaseSessionProjectUrl = Unprotect(value);
    }
    [JsonPropertyName(nameof(SupabaseRefreshToken))]
    public string ProtectedSupabaseRefreshToken
    {
        get => Protect(SupabaseRefreshToken);
        set => SupabaseRefreshToken = Unprotect(value);
    }
    public string UpdateManifestUrl { get; set; } = DefaultUpdateManifestUrl;
    public bool UpdateChecksEnabled { get; set; } = true;
    public string ShortcutLibrary { get; set; } = "Ctrl+1";
    public string ShortcutStore { get; set; } = "Ctrl+2";
    public string ShortcutSettings { get; set; } = "Ctrl+4";
    public string ShortcutTemplates { get; set; } = "Ctrl+3";
    public string ShortcutMap { get; set; } = "Ctrl+H";

    public static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AHK Manager",
        "settings.json");

    public static AppSettings Load()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return new AppSettings();
        }

        var json = File.ReadAllText(SettingsFilePath);
        var settings = JsonSerializer.Deserialize<AppSettings>(json)
            ?? throw new InvalidDataException("Файл настроек пуст или имеет неверный формат.");
        var migratedShortcuts = settings.ShortcutSettings == "Ctrl+3"
            && settings.ShortcutTemplates == "Ctrl+4";
        if (migratedShortcuts)
        {
            settings.ShortcutSettings = "Ctrl+4";
            settings.ShortcutTemplates = "Ctrl+3";
        }

        var migratedUpdateManifest = !string.Equals(
            settings.UpdateManifestUrl,
            DefaultUpdateManifestUrl,
            StringComparison.Ordinal);
        if (migratedUpdateManifest)
        {
            settings.UpdateManifestUrl = DefaultUpdateManifestUrl;
        }

        var migratedSupabaseConfiguration = false;
        if (string.IsNullOrWhiteSpace(settings.SupabaseProjectUrl))
        {
            settings.SupabaseProjectUrl = DefaultSupabaseProjectUrl;
            migratedSupabaseConfiguration = true;
        }

        if (string.IsNullOrWhiteSpace(settings.SupabasePublishableKey))
        {
            settings.SupabasePublishableKey = DefaultSupabasePublishableKey;
            migratedSupabaseConfiguration = true;
        }

        if (NeedsProtection(settings.SupabaseProjectUrl)
            || NeedsProtection(settings.SupabasePublishableKey)
            || NeedsProtection(settings.SupabaseSessionProjectUrl)
            || NeedsProtection(settings.SupabaseRefreshToken)
            || migratedShortcuts
            || migratedUpdateManifest
            || migratedSupabaseConfiguration)
        {
            settings.Save();
        }

        return settings;
    }

    public void Save()
    {
        var settingsDirectory = Path.GetDirectoryName(SettingsFilePath)
            ?? throw new InvalidOperationException("Не удалось определить папку настроек.");
        Directory.CreateDirectory(settingsDirectory);

        var temporaryPath = SettingsFilePath + ".tmp";
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
        File.Move(temporaryPath, SettingsFilePath, true);
    }

    private static string Protect(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(value),
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return $"dpapi:{Convert.ToBase64String(protectedBytes)}";
    }

    private static string Unprotect(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            return value;
        }

        var protectedBytes = Convert.FromBase64String(value["dpapi:".Length..]);
        var plaintextBytes = ProtectedData.Unprotect(
            protectedBytes,
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plaintextBytes);
    }

    private static bool NeedsProtection(string value) =>
        !string.IsNullOrEmpty(value) && !value.StartsWith("dpapi:", StringComparison.Ordinal);
}
