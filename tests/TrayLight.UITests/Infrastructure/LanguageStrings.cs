using System.Globalization;
using System.Text.Json;

namespace TrayLight.UITests.Infrastructure;

/// <summary>
/// Reads the JSON language files shipped next to the TrayLight.exe under test,
/// resolved the same way as the app's LocalizationService: en.json as the base,
/// overlaid by the exact culture file or else the two-letter language file.
/// Expected texts therefore always match the build being tested.
/// </summary>
internal sealed class LanguageStrings
{
    private readonly Dictionary<string, string> _strings;

    private LanguageStrings(Dictionary<string, string> strings, CultureInfo culture)
    {
        _strings = strings;
        Culture = culture;
    }

    /// <summary>UI culture TrayLight runs in for this test.</summary>
    public CultureInfo Culture { get; }

    /// <summary>Resolves a multi-language admin text ([en]...[de]...) for <see cref="Culture"/>.</summary>
    public string Resolve(string value) => TrayLight.Services.LocalizedText.Resolve(value, Culture) ?? string.Empty;

    public string this[string key] =>
        _strings.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"Language key '{key}' not found.");

    public static LanguageStrings Load(string executablePath, string cultureName)
    {
        var dir = Path.Combine(Path.GetDirectoryName(executablePath)!, "Languages");
        var merged = new Dictionary<string, string>(Read(Path.Combine(dir, "en.json")) ?? new(), StringComparer.OrdinalIgnoreCase);

        var culture = CultureInfo.GetCultureInfo(cultureName);
        if (!string.Equals(culture.TwoLetterISOLanguageName, "en", StringComparison.OrdinalIgnoreCase))
        {
            var overlay = Read(Path.Combine(dir, culture.Name + ".json"))
                       ?? Read(Path.Combine(dir, culture.TwoLetterISOLanguageName + ".json"));
            foreach (var (key, value) in overlay ?? new())
                merged[key] = value;
        }

        return new LanguageStrings(merged, culture);
    }

    /// <summary>The text of a composite format string before its first placeholder.</summary>
    public string FormatPrefix(string key)
    {
        var format = this[key];
        var index = format.IndexOf('{', StringComparison.Ordinal);
        return index < 0 ? format : format[..index];
    }

    private static Dictionary<string, string>? Read(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(path),
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    }
}
