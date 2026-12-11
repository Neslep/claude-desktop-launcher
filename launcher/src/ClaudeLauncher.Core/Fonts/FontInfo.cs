using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace ClaudeLauncher.Core.Fonts;

/// <summary>WPF-side helpers: read a font file's real family name and build a FontFamily with a fallback chain.</summary>
public static class FontInfo
{
    /// <summary>The family name under which WPF resolves this file's regular face, read from the file itself;
    /// null if none resolves. Candidates in order: <see cref="GlyphTypeface.Win32FamilyNames"/>,
    /// <see cref="GlyphTypeface.FamilyNames"/> (en-US first), then the families WPF enumerates in the file.
    /// For Claude's variable fonts WPF exposes the named instances as "Anthropic Sans Variable Text"/"…Display"
    /// (Win32 name), not the typographic "Anthropic Sans Variable", so the typographic name alone fails.</summary>
    public static string? FamilyName(string fontPath)
    {
        try
        {
            var g = new GlyphTypeface(new Uri(fontPath));
            var candidates = Ordered(g.Win32FamilyNames).Concat(Ordered(g.FamilyNames)).ToList();
            try
            {
                candidates.AddRange(System.Windows.Media.Fonts.GetFontFamilies(new Uri(fontPath))
                    .SelectMany(f => Ordered(f.FamilyNames)));
            }
            catch { }
            return candidates.Where(n => !string.IsNullOrWhiteSpace(n))
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .FirstOrDefault(n => Resolves(fontPath, n));
        }
        catch { return null; }
    }

    private static IEnumerable<string> Ordered(IDictionary<CultureInfo, string> names)
    {
        var enUs = CultureInfo.GetCultureInfo("en-US");
        if (names.TryGetValue(enUs, out var en)) yield return en;
        foreach (var kv in names) if (!kv.Key.Equals(enUs)) yield return kv.Value;
    }

    private static IEnumerable<string> Ordered(LanguageSpecificStringDictionary names) =>
        Ordered((IDictionary<XmlLanguage, string>)names);

    private static IEnumerable<string> Ordered(IDictionary<XmlLanguage, string> names)
    {
        var enUs = XmlLanguage.GetLanguage("en-us");
        if (names.TryGetValue(enUs, out var en)) yield return en;
        foreach (var kv in names) if (!kv.Key.Equals(enUs)) yield return kv.Value;
    }

    /// <summary><c>&lt;file&gt;#&lt;family&gt;</c> followed by <paramref name="fallback"/>, anchored at the font's folder.
    /// The file-specific form (not the brief's folder form) avoids ambiguity if two cached versions co-exist.</summary>
    public static FontFamily Build(string fontPath, string family, string fallback) =>
        new(new Uri(Path.GetDirectoryName(fontPath)!.TrimEnd('\\') + "\\"),
            $"./{Path.GetFileName(fontPath)}#{family}, {fallback}");

    /// <summary>True if the regular face of the built family really comes from <paramref name="fontPath"/>
    /// (WPF silently falls back when the #family fragment doesn't match).</summary>
    public static bool Resolves(string fontPath, string family) => Resolves(Build(fontPath, family, "Segoe UI"), fontPath);

    public static bool Resolves(FontFamily ff, string fontPath)
    {
        try
        {
            var tf = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!tf.TryGetGlyphTypeface(out var g)) return false;
            return g.FontUri.IsFile &&
                   string.Equals(Path.GetFullPath(g.FontUri.LocalPath), Path.GetFullPath(fontPath), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
