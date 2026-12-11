using System.Globalization;

namespace SentryBox.Core;

/// <summary>Orden «natural» como el Finder/Explorador: srv9 antes que srv10, sin distinguir mayúsculas ni tildes.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    private const CompareOptions Options =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.NumericOrdering;

    public int Compare(string? x, string? y)
    {
        var c = CultureInfo.InvariantCulture.CompareInfo.Compare(x, y, Options);
        return c != 0 ? c : string.CompareOrdinal(x, y);
    }
}
