using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PersikMusic.Core;

public static class AppSecrets
{
    public const string DefaultMongoUri = "";
    public const string DefaultS3AccessKey = "";
    public const string DefaultS3SecretKey = "";
    public const string DefaultS3Bucket = "";
    public const string DefaultS3Endpoint = "";
    public const string DefaultS3Region = "";
    public const string DefaultYandexAiApiKey = "";
    public const string DefaultYandexAiFolderId = "";
    public const string DefaultYandexAiPromptId = "";
    public const string DefaultS3BotId = "";
    public const string DefaultS3KmsKeyId = "";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> StorageSettings =
        new(() => LoadStorageSettings(EnumerateAppSettingsFiles()));

    public static string MongoConnectionString => GetValue("PERSIKMUSIC_MONGODB_URI", DefaultMongoUri);
    public static string S3AccessKey => GetStorageValue("PERSIKMUSIC_S3_ACCESS_KEY", "AccessKey", DefaultS3AccessKey);
    public static string S3SecretKey => GetStorageValue("PERSIKMUSIC_S3_SECRET_KEY", "SecretKey", DefaultS3SecretKey);
    public static string S3Bucket => GetStorageValue("PERSIKMUSIC_S3_BUCKET", "Bucket", DefaultS3Bucket);
    public static string S3Endpoint => GetStorageValue("PERSIKMUSIC_S3_ENDPOINT", "Endpoint", DefaultS3Endpoint);
    public static string S3Region => GetStorageValue("PERSIKMUSIC_S3_REGION", "Region", DefaultS3Region);
    public static bool UseAnonymousS3 => bool.TryParse(
        GetStorageValue("PERSIKMUSIC_S3_ANONYMOUS", "Anonymous", "false"), out bool enabled) && enabled;
    public static string YandexAiApiKey => GetValue("PERSIKMUSIC_YANDEX_AI_API_KEY", DefaultYandexAiApiKey);
    public static string YandexAiFolderId => GetValue("PERSIKMUSIC_YANDEX_AI_FOLDER_ID", DefaultYandexAiFolderId);
    public static string YandexAiPromptId => GetValue("PERSIKMUSIC_YANDEX_AI_PROMPT_ID", DefaultYandexAiPromptId);

    private static string GetStorageValue(string environmentVariable, string settingName, string defaultValue)
    {
        string? value = Environment.GetEnvironmentVariable(environmentVariable)?.Trim();
        if (string.IsNullOrWhiteSpace(value))
            value = Environment.GetEnvironmentVariable($"Storage__{settingName}")?.Trim();

        if (!string.IsNullOrWhiteSpace(value))
            return value;

        return StorageSettings.Value.TryGetValue(settingName, out value)
            ? value
            : defaultValue;
    }

    private static string GetValue(string name, string defaultValue)
    {
        string? val = Environment.GetEnvironmentVariable(name)?.Trim();
        return !string.IsNullOrWhiteSpace(val) ? val : defaultValue;
    }

    internal static IReadOnlyDictionary<string, string> LoadStorageSettings(IEnumerable<string> paths)
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var settingNames = new[] { "AccessKey", "SecretKey", "Bucket", "Endpoint", "Region", "Anonymous" };

        foreach (string path in paths)
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });

            if (!TryGetPropertyIgnoreCase(document.RootElement, "Storage", out JsonElement storage) ||
                storage.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (string settingName in settingNames)
            {
                if (settings.ContainsKey(settingName) ||
                    !TryGetPropertyIgnoreCase(storage, settingName, out JsonElement setting))
                {
                    continue;
                }

                string? value = setting.ValueKind == JsonValueKind.String ? setting.GetString()?.Trim() :
                    settingName == "Anonymous" && setting.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? setting.GetRawText()
                        : null;
                if (!string.IsNullOrWhiteSpace(value))
                    settings.Add(settingName, value);
            }
            // Never combine one endpoint with credentials from another configuration.
            if (settings.Count != 0) break;
        }

        return settings;
    }

    internal static string StorageProfilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersikMusic", "storage.json");

    internal static bool RememberPublicStorage(string path, string endpoint, string bucket, string region)
    {
        if (File.Exists(path) || string.IsNullOrWhiteSpace(bucket) ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var profile = new { Storage = new { Endpoint = endpoint, Bucket = bucket, Region = region, Anonymous = true } };
            File.WriteAllText(temporary, JsonSerializer.Serialize(profile));
            File.Move(temporary, path);
            return true;
        }
        finally { File.Delete(temporary); }
    }

    private static IEnumerable<string> EnumerateAppSettingsFiles()
    {
        // A launch folder or its parents may be controlled by a different user.
        string path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (File.Exists(path)) yield return path;
        if (File.Exists(StorageProfilePath)) yield return StorageProfilePath;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
