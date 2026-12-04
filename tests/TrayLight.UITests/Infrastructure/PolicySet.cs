using System.Text.Json;
using Microsoft.Win32;

namespace TrayLight.UITests.Infrastructure;

/// <summary>
/// A policy set loaded from tests/Policies/*.json (the same format
/// tests/SmokeTest.ps1 uses). Each top-level property is a key path relative
/// to HKLM\SOFTWARE\Policies\TrayLight ("/" or "\" as separator) holding
/// value names: strings become REG_SZ, numbers and booleans REG_DWORD.
/// Properties starting with "_" are comments.
/// </summary>
internal sealed class PolicySet
{
    private static readonly IReadOnlyDictionary<string, string> TileTitleKeys =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ComputerName"] = "TileComputerName",
            ["OsVersion"]    = "TileOsVersion",
            ["LastReboot"]   = "TileLastReboot",
            ["StorageUsed"]  = "TileStorage",
            ["NetworkInfo"]  = "TileNetwork",
            ["SerialNumber"] = "TileSerialNumber",
            ["IntuneSync"]   = "TileIntuneSync",
        };

    private PolicySet(string name, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> keys)
    {
        Name = name;
        Keys = keys;
    }

    public string Name { get; }

    /// <summary>Key path (backslash separated) to value name/value pairs.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> Keys { get; }

    public static string PolicyDirectory => Path.Combine(AppContext.BaseDirectory, "Policies");

    public static PolicySet LoadNamed(string name) => Load(Path.Combine(PolicyDirectory, name + ".json"));

    public static PolicySet Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        var keys = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in doc.RootElement.EnumerateObject())
        {
            if (key.Name.StartsWith('_')) continue;
            if (key.Value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{path}: '{key.Name}' must be an object of registry values.");

            var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in key.Value.EnumerateObject())
            {
                values[value.Name] = value.Value.ValueKind switch
                {
                    JsonValueKind.String => value.Value.GetString()!,
                    JsonValueKind.Number => value.Value.GetInt32(),
                    JsonValueKind.True   => 1,
                    JsonValueKind.False  => 0,
                    _ => throw new InvalidDataException(
                        $"{path}: '{key.Name}\\{value.Name}' must be a string, number or boolean."),
                };
            }
            keys[NormalizePath(key.Name)] = values;
        }

        return new PolicySet(Path.GetFileNameWithoutExtension(path), keys);
    }

    public object? GetValue(string keyPath, string valueName) =>
        Keys.TryGetValue(NormalizePath(keyPath), out var values) && values.TryGetValue(valueName, out var v) ? v : null;

    /// <summary>
    /// Policy string value resolved for the test culture (language tags
    /// [en]...[de]... applied), or null when not set.
    /// </summary>
    public string? GetText(string keyPath, string valueName, LanguageStrings strings) =>
        GetValue(keyPath, valueName) is string s ? strings.Resolve(s) : null;

    /// <summary>
    /// Tile titles in display order: enabled tiles with Position 0..7, the
    /// policy Title (resolved for the test culture) when set, otherwise the
    /// localized default title.
    /// </summary>
    public IReadOnlyList<string> ExpectedTileTitles(LanguageStrings strings) =>
        TileConfigs()
            .Select(t => t.Title is { } raw && strings.Resolve(raw) is { } title && !string.IsNullOrWhiteSpace(title)
                ? title
                : strings[TileTitleKeys[t.Type]])
            .ToList();

    /// <summary>Policy-defined (custom) tile titles, resolved for the test culture.</summary>
    public IReadOnlyList<string> CustomTileTitles(LanguageStrings strings) =>
        TileConfigs().Where(t => t.Title is not null).Select(t => strings.Resolve(t.Title!)).ToList();

    /// <summary>Shortcut titles and subtitles in display order, resolved for the test culture.</summary>
    public IReadOnlyList<(string Title, string Subtitle)> ExpectedShortcuts(LanguageStrings strings) =>
        Keys.Where(k => k.Key.StartsWith(@"Shortcuts\", StringComparison.OrdinalIgnoreCase))
            .Select(k => (
                Position: k.Value.TryGetValue("Position", out var p) ? (int)p : -1,
                Title: k.Value.TryGetValue("Title", out var t) ? strings.Resolve((string)t) : string.Empty,
                Subtitle: k.Value.TryGetValue("Subtitle", out var s) ? strings.Resolve((string)s) : string.Empty))
            .Where(s => s.Position >= 0 && s.Title.Length > 0)
            .OrderBy(s => s.Position)
            .Take(6)
            .Select(s => (s.Title, s.Subtitle))
            .ToList();

    private IEnumerable<(string Type, int Position, string? Title)> TileConfigs() =>
        Keys.Where(k => k.Key.StartsWith(@"InfoItems\", StringComparison.OrdinalIgnoreCase))
            .Select(k => (
                Type: k.Key[@"InfoItems\".Length..],
                Position: k.Value.TryGetValue("Position", out var p) ? (int)p : -1,
                Enabled: !k.Value.TryGetValue("Enabled", out var e) || (int)e != 0,
                Title: k.Value.TryGetValue("Title", out var t) && t is string { Length: > 0 } s ? s : null))
            .Where(t => t.Enabled && t.Position is >= 0 and <= 7 && TileTitleKeys.ContainsKey(t.Type))
            .OrderBy(t => t.Position)
            .Take(8)
            .Select(t => (t.Type, t.Position, t.Title));

    private static string NormalizePath(string path) => path.Replace('/', '\\').Trim('\\');
}

/// <summary>Writes, clears, saves and restores HKLM\SOFTWARE\Policies\TrayLight.</summary>
internal static class PolicyRegistry
{
    public const string RootPath = @"SOFTWARE\Policies\TrayLight";

    public static void Apply(PolicySet set)
    {
        Clear();
        using var root = Registry.LocalMachine.CreateSubKey(RootPath, writable: true);
        foreach (var (path, values) in set.Keys)
        {
            using var key = path.Length == 0 ? null : root.CreateSubKey(path, writable: true);
            var target = key ?? root;
            foreach (var (name, value) in values)
            {
                if (value is string s)
                    target.SetValue(name, s, RegistryValueKind.String);
                else
                    target.SetValue(name, (int)value, RegistryValueKind.DWord);
            }
        }
    }

    public static void Clear() => Registry.LocalMachine.DeleteSubKeyTree(RootPath, throwOnMissingSubKey: false);

    /// <summary>Captures the current policy tree, or null when it does not exist.</summary>
    public static RegistrySnapshot? Snapshot()
    {
        using var key = Registry.LocalMachine.OpenSubKey(RootPath);
        return key is null ? null : RegistrySnapshot.Capture(key);
    }

    public static void Restore(RegistrySnapshot? snapshot)
    {
        Clear();
        if (snapshot is null) return;
        using var key = Registry.LocalMachine.CreateSubKey(RootPath, writable: true);
        snapshot.WriteTo(key);
    }
}

/// <summary>Recursive copy of a registry key's values and sub-keys.</summary>
internal sealed class RegistrySnapshot
{
    private readonly List<(string Name, object Value, RegistryValueKind Kind)> _values = new();
    private readonly List<(string Name, RegistrySnapshot Child)> _children = new();

    public static RegistrySnapshot Capture(RegistryKey key)
    {
        var snapshot = new RegistrySnapshot();
        foreach (var name in key.GetValueNames())
        {
            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is not null)
                snapshot._values.Add((name, value, key.GetValueKind(name)));
        }
        foreach (var name in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(name);
            if (sub is not null)
                snapshot._children.Add((name, Capture(sub)));
        }
        return snapshot;
    }

    public void WriteTo(RegistryKey key)
    {
        foreach (var (name, value, kind) in _values)
            key.SetValue(name, value, kind);
        foreach (var (name, child) in _children)
        {
            using var sub = key.CreateSubKey(name, writable: true);
            child.WriteTo(sub);
        }
    }
}
