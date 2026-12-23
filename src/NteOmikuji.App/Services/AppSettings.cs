using System.Text.Json;
using NteOmikuji.Core.Mapping;

namespace NteOmikuji.App.Services;

/// <summary>Display preferences, kept with the user's data so they travel with the folder.</summary>
public sealed class AppSettings
{
    private const string FileName = "settings.json";

    /// <summary>The language reward names are shown in.</summary>
    public string DisplayLanguage { get; set; } = RewardSchema.Chinese;

    /// <summary>The interface language, or null to follow Windows.</summary>
    public string? UiLanguage { get; set; }

    public HashSet<string> VisibleLocales { get; set; } = [RewardSchema.Chinese, RewardSchema.English];

    public bool AutoUpdateMappings { get; set; } = true;

    /// <summary>What the player counts each Mystery Box prize as worth, by lower-case pool ID and then lower-case reward ID.</summary>
    public Dictionary<string, Dictionary<string, double>> MysteryValues { get; set; } = [];

    /// <summary>An HTTPS folder holding the mapping files, for when someone else takes over maintaining them.</summary>
    public string? MappingSource { get; set; }

    public static AppSettings Load(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(folder, FileName))) ?? new AppSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged preferences are not worth interrupting anyone for.
            return new AppSettings();
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
