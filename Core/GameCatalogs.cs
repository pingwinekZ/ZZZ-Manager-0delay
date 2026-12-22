using System.Text.Json;

namespace ZZZManager.Core;

/// <summary>
/// English game-data catalogs loaded from <c>Data/catalogs</c>: disc set names, agent names, stat
/// labels and valid slot main-stat / substat key lists.
/// </summary>
public sealed class GameCatalogs
{
    private sealed class StatCatalog
    {
        public Dictionary<string, string>? Stats { get; set; }
        public Dictionary<string, List<string>>? SlotMainStatKeys { get; set; }
        public List<string>? SubStatKeys { get; set; }
    }

    public Dictionary<string, string> DiscSetNames { get; }
    public Dictionary<string, string> CharacterNames { get; }
    public Dictionary<string, string> StatLabels { get; }
    public Dictionary<string, List<string>> SlotMainStatKeys { get; }
    public HashSet<string> SubStatKeys { get; }
    public Dictionary<string, string> AgentFullNameToKey { get; }

    private GameCatalogs(
        Dictionary<string, string> discSetNames,
        Dictionary<string, string> characterNames,
        Dictionary<string, string> statLabels,
        Dictionary<string, List<string>> slotMainStatKeys,
        HashSet<string> subStatKeys,
        Dictionary<string, string> agentFullNameToKey)
    {
        DiscSetNames = discSetNames;
        CharacterNames = characterNames;
        StatLabels = statLabels;
        SlotMainStatKeys = slotMainStatKeys;
        SubStatKeys = subStatKeys;
        AgentFullNameToKey = agentFullNameToKey;
    }

    public static GameCatalogs LoadDefault() => LoadFromDirectory(
        Path.GetDirectoryName(AppPaths.DataFile(Path.Combine("catalogs", "stat_labels_en.json")))!);

    public static GameCatalogs LoadFromDirectory(string directory)
    {
        var discSetNames = ReadStringMap(Path.Combine(directory, "disc_names_en.json"));
        var characterNames = ReadStringMap(Path.Combine(directory, "character_names_en.json"));
        var agentFullNameToKey = ReadStringMap(Path.Combine(directory, "agent_full_names.json"));
        var statCatalog = JsonSerializer.Deserialize<StatCatalog>(
            File.ReadAllText(Path.Combine(directory, "stat_labels_en.json")),
            JsonDefaults.Read) ?? throw new InvalidDataException("stat_labels_en.json is empty");

        return new GameCatalogs(
            discSetNames,
            characterNames,
            statCatalog.Stats ?? new Dictionary<string, string>(StringComparer.Ordinal),
            statCatalog.SlotMainStatKeys ?? new Dictionary<string, List<string>>(StringComparer.Ordinal),
            new HashSet<string>(statCatalog.SubStatKeys ?? new List<string>(), StringComparer.Ordinal),
            agentFullNameToKey);
    }

    private static Dictionary<string, string> ReadStringMap(string path)
    {
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), JsonDefaults.Read)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public bool IsKnownDiscSet(string? key) => key is not null && DiscSetNames.ContainsKey(key);

    public bool IsKnownAgentKey(string? key) => key is not null && CharacterNames.ContainsKey(key);

    public bool IsKnownSubStatKey(string? key) => key is not null && SubStatKeys.Contains(key);

    public string? DiscSetName(string? key) => key is not null && DiscSetNames.TryGetValue(key, out var name) ? name : null;

    public string? AgentName(string? key) => key is not null && CharacterNames.TryGetValue(key, out var name) ? name : null;

    public string? StatLabel(string? key) => key is not null && StatLabels.TryGetValue(key, out var label) ? label : null;
}
