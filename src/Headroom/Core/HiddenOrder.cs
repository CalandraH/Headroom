namespace Headroom.Core;

/// <summary>What the list of hidden players is sorted by. The numbers are the table's column ids.</summary>
internal enum HiddenSort
{
    /// <summary>In the order they were hidden, oldest first (no column picked).</summary>
    Hidden,
    Name,
    Away,
    Textures,
    Triangles,
    Why,
}

/// <summary>One line of the list of hidden players. A null value isn't known; the window shows "-".</summary>
internal sealed record HiddenRow(uint Id, string Name, DateTime Since, string Why, float? Away, long? Textures, long? Triangles);

internal static class HiddenOrder
{
    /// <summary>
    /// Sorts the list by one column. Unknown values go last either way, so "-" never tops the list.
    /// Equal values keep the order they were hidden in.
    /// </summary>
    public static List<HiddenRow> Sort(IEnumerable<HiddenRow> rows, HiddenSort by, bool descending)
    {
        var list = rows.ToList();
        list.Sort((a, b) =>
        {
            var c = by switch
            {
                HiddenSort.Name => Flip(StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name), descending),
                HiddenSort.Away => Known(a.Away, b.Away, descending),
                HiddenSort.Textures => Known(a.Textures, b.Textures, descending),
                HiddenSort.Triangles => Known(a.Triangles, b.Triangles, descending),
                HiddenSort.Why => Flip(StringComparer.OrdinalIgnoreCase.Compare(a.Why, b.Why), descending),
                _ => Flip(a.Since.CompareTo(b.Since), descending),
            };
            if (c == 0)
                c = a.Since.CompareTo(b.Since);
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        });
        return list;
    }

    private static int Flip(int c, bool descending) => descending ? -c : c;

    private static int Known<T>(T? a, T? b, bool descending) where T : struct, IComparable<T>
    {
        if (a is not { } x || b is not { } y)
            return (a is null).CompareTo(b is null);
        return Flip(x.CompareTo(y), descending);
    }
}
