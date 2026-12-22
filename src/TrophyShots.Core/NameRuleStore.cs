using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrophyShots.Core;

public sealed record NamePresetSlot(string Name, ScreenshotNameRules Rules);

/// <summary>
/// 命名规则按录像目录保存，预设固定 5 个槽、跨目录共享。
/// 落点：%LOCALAPPDATA%\TrophyShots\naming-rules.json 与 naming-presets.json。
/// </summary>
public sealed class NameRuleStore
{
    public const int PresetSlotCount = 5;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _rulesPath;
    private readonly string _presetsPath;
    private readonly Dictionary<string, ScreenshotNameRules> _rulesByDirectory;
    private readonly List<NamePresetSlot> _presets;

    public NameRuleStore(string? dataDirectory = null)
    {
        string directory = dataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrophyShots");
        _rulesPath = Path.Combine(directory, "naming-rules.json");
        _presetsPath = Path.Combine(directory, "naming-presets.json");
        _rulesByDirectory = LoadRules();
        _presets = LoadPresets();
    }

    public ScreenshotNameRules ForDirectory(string directory) =>
        _rulesByDirectory.TryGetValue(Normalize(directory), out ScreenshotNameRules? rules)
            ? rules
            : new ScreenshotNameRules();

    public void SaveForDirectory(string directory, ScreenshotNameRules rules)
    {
        _rulesByDirectory[Normalize(directory)] = NormalizeRules(rules);
        Save(_rulesPath, _rulesByDirectory);
    }

    public IReadOnlyList<NamePresetSlot> Presets => _presets;

    public void SavePreset(int index, string name, ScreenshotNameRules rules)
    {
        if (index < 0 || index >= PresetSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        _presets[index] = new NamePresetSlot(name, NormalizeRules(rules));
        Save(_presetsPath, _presets);
    }

    private Dictionary<string, ScreenshotNameRules> LoadRules()
    {
        var result = new Dictionary<string, ScreenshotNameRules>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, ScreenshotNameRules rules) in Read<Dictionary<string, ScreenshotNameRules>>(_rulesPath) ?? [])
        {
            result[Normalize(key)] = NormalizeRules(rules);
        }

        return result;
    }

    private List<NamePresetSlot> LoadPresets()
    {
        List<NamePresetSlot> loaded = Read<List<NamePresetSlot>>(_presetsPath) ?? [];
        var slots = new List<NamePresetSlot>(PresetSlotCount);
        for (int i = 0; i < PresetSlotCount; i++)
        {
            NamePresetSlot slot = i < loaded.Count && loaded[i] is { } present
                ? new NamePresetSlot(present.Name ?? "", NormalizeRules(present.Rules))
                : new NamePresetSlot("", new ScreenshotNameRules());
            slots.Add(slot);
        }

        return slots;
    }

    private static ScreenshotNameRules NormalizeRules(ScreenshotNameRules? rules) =>
        new() { Rules = rules?.Rules?.Where(rule => rule is not null).ToList() ?? [] };

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), SerializerOptions)
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save<T>(string path, T value)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, SerializerOptions));
        File.Move(temporary, path, overwrite: true);
    }

    private static string Normalize(string directory) =>
        Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
