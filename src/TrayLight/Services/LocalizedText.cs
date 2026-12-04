using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TrayLight.Services;

/// <summary>
/// Resolves admin-configured texts that carry several languages in one value:
/// <c>[en]IT Support[de]IT-Support[nl]ICT-ondersteuning</c>.
///
/// <list type="bullet">
/// <item>A value is multi-language only when it starts with a tag. A tag is
/// <c>[xx]</c> or <c>[xx-YY]</c> naming a real culture (de, de-AT, zh-CN), so
/// ordinary brackets such as <c>[Info]</c> or <c>[1]</c> stay part of the text.</item>
/// <item>Resolution for the UI culture: exact culture (de-AT), then its
/// language (de), then English, then the first entry. Empty segments are
/// skipped. A sibling region is never used (zh-TW does not take zh-CN).</item>
/// <item>A value without tags is returned unchanged.</item>
/// </list>
///
/// Runs before any other markup, so InfoText syntax (<c>*bold*</c>, <c>|</c>,
/// <c>||</c>) and <c>{{Placeholder}}</c> tokens work inside each segment.
/// This is the only parser for the syntax; the registry reader applies it to
/// every admin text, and the UI tests link this file to compute expectations.
/// </summary>
public static class LocalizedText
{
    private static readonly Regex TagPattern = new(
        @"\[(?<tag>[a-z]{2,3}(?:-[A-Z]{2})?)\]",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LeadingTag = new(
        @"^\s*\[(?<tag>[a-z]{2,3}(?:-[A-Z]{2})?)\]",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, bool> KnownCultures = new(StringComparer.Ordinal);

    /// <summary>One language segment of a multi-language value.</summary>
    public sealed record Segment(string Tag, string Text);

    /// <summary>Resolves <paramref name="value"/> for the current UI culture. Null stays null.</summary>
    public static string? Resolve(string? value) => Resolve(value, CultureInfo.CurrentUICulture);

    /// <summary>Resolves <paramref name="value"/> for <paramref name="culture"/>. Null stays null.</summary>
    public static string? Resolve(string? value, CultureInfo culture)
    {
        if (string.IsNullOrEmpty(value)) return value;

        var segments = Parse(value);
        if (segments is null) return value;

        var withText = segments.Where(s => s.Text.Length > 0).ToList();
        if (withText.Count == 0) return string.Empty;

        return (Find(withText, culture.Name)
                ?? Find(withText, culture.TwoLetterISOLanguageName)
                ?? Find(withText, "en")
                ?? withText.FirstOrDefault(s => s.Tag.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
                ?? withText[0]).Text;
    }

    /// <summary>
    /// Splits a multi-language value into its segments, or returns <c>null</c>
    /// when the value does not start with a language tag.
    /// </summary>
    public static IReadOnlyList<Segment>? Parse(string value)
    {
        var lead = LeadingTag.Match(value);
        if (!lead.Success || !IsCulture(lead.Groups["tag"].Value)) return null;

        var segments = new List<Segment>();
        var tag = lead.Groups["tag"].Value;
        var textStart = lead.Index + lead.Length;

        foreach (Match m in TagPattern.Matches(value, textStart))
        {
            var next = m.Groups["tag"].Value;
            if (!IsCulture(next)) continue; // ordinary brackets stay in the text

            segments.Add(new Segment(tag, value[textStart..m.Index].Trim()));
            tag = next;
            textStart = m.Index + m.Length;
        }
        segments.Add(new Segment(tag, value[textStart..].Trim()));
        return segments;
    }

    private static Segment? Find(List<Segment> segments, string tag) =>
        string.IsNullOrEmpty(tag)
            ? null
            : segments.FirstOrDefault(s => string.Equals(s.Tag, tag, StringComparison.OrdinalIgnoreCase));

    private static bool IsCulture(string tag) => KnownCultures.GetOrAdd(tag, static t =>
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(t, predefinedOnly: true);
            return culture.Name.Length > 0;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    });
}
