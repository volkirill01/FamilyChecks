using System.Text;

namespace FamilyChecks.Resources.Styles;

public readonly record struct TagColor(Color Light, Color Dark);

/// <summary>A stable shared palette. A tag keeps its color across launches and devices.</summary>
public static class TagPalette
{
    public static readonly List<TagColor> Colors =
    [
        Pair("#F3D6AA", "#665335"), Pair("#D6C3E9", "#50405F"),
        Pair("#B9DFE3", "#35575C"), Pair("#C8D5F0", "#3C4C69"),
        Pair("#F2C9AA", "#674B36"), Pair("#D8E4B4", "#4E5D34"),
        Pair("#E8C8DA", "#624254"), Pair("#BDDCCA", "#3A5746"),
        Pair("#E9D9B7", "#5C5038"), Pair("#C8C8E8", "#494968"),
        Pair("#B9E0D5", "#345C50"), Pair("#F0C6CE", "#65434B"),
        Pair("#CFDEEE", "#41546A"), Pair("#E1D0E8", "#594662"),
        Pair("#D5E3C7", "#4A5C3D"), Pair("#F1D2B9", "#634D3B"),
        Pair("#BFD5E7", "#3B5064"), Pair("#DCC5CA", "#5C4248"),
        Pair("#E5DFB8", "#5B5736"), Pair("#C3E0BD", "#3D5B37"),
        Pair("#D9C7EF", "#53416C"), Pair("#B7DDE9", "#335765"),
        Pair("#F3CDBF", "#69493E"), Pair("#CBE3DA", "#405C50"),
        Pair("#E5CADF", "#5F4258"), Pair("#D1DAAE", "#505A33"),
        Pair("#C6D5DD", "#42525B"), Pair("#EACF9F", "#62502F"),
        Pair("#D7CFC3", "#534D44"), Pair("#C7E3E1", "#3B5D59"),
        Pair("#E0D8ED", "#514961"), Pair("#ECD9CD", "#604F44")
    ];

    static TagPalette()
    {
        // Sampled from the supplied food/children badges.
        Colors[IndexFor("Еда")] = Pair("#5ABF88", "#315E46");
        Colors[IndexFor("Дети")] = Pair("#F2BBBB", "#714B51");
    }

    public static TagColor For(string tag) => Colors[IndexFor(tag)];

    public static int IndexFor(string tag)
    {
        var normalized = tag.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant().Replace('Ё', 'Е');
        var hash = 2166136261u;
        foreach (var value in Encoding.UTF8.GetBytes(normalized)) hash = unchecked((hash ^ value) * 16777619u);
        return (int)(hash % (uint)Colors.Count);
    }

    private static TagColor Pair(string light, string dark) => new(Color.FromArgb(light), Color.FromArgb(dark));
}
