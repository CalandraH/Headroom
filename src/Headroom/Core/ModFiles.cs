namespace Headroom.Core;

/// <summary>A mod file a player loads: a texture (its size on disk is about what it takes on the graphics card) or a model.</summary>
internal readonly record struct ModFile(string Path, long Bytes, long Triangles);

/// <summary>
/// What players' mods cost. Two players wearing the same mod share its textures on the graphics card, so a texture
/// counts only for the player who alone loads it. Triangles are drawn for every player, so they always count.
/// </summary>
internal static class ModFiles
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    /// <summary>For each visible player: the texture bytes only they load, so hiding them frees about that much.</summary>
    public static Dictionary<TKey, long> Freeable<TKey>(IReadOnlyDictionary<TKey, IReadOnlyList<ModFile>> visible)
        where TKey : notnull
    {
        var users = new Dictionary<string, int>(Paths);
        foreach (var files in visible.Values)
        {
            foreach (var path in files.Select(f => f.Path).Distinct(Paths))
                users[path] = users.GetValueOrDefault(path) + 1;
        }
        return visible.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.DistinctBy(f => f.Path, Paths).Where(f => users[f.Path] == 1).Sum(f => f.Bytes));
    }

    /// <summary>The texture files visible players load now.</summary>
    public static HashSet<string> Loaded(IEnumerable<IReadOnlyList<ModFile>> visible) =>
        visible.SelectMany(files => files.Select(f => f.Path)).ToHashSet(Paths);

    /// <summary>For a hidden player: the texture bytes showing them would add (files no visible player loads yet).</summary>
    public static long Added(IReadOnlyList<ModFile> files, IReadOnlySet<string> loaded) =>
        files.DistinctBy(f => f.Path, Paths).Where(f => !loaded.Contains(f.Path)).Sum(f => f.Bytes);

    /// <summary>The triangles of a player's modded models.</summary>
    public static long Triangles(IReadOnlyList<ModFile> files) => files.DistinctBy(f => f.Path, Paths).Sum(f => f.Triangles);

    /// <summary>The middle value, for players not measured yet; <paramref name="fallback"/> if nobody is.</summary>
    public static long Median(IEnumerable<long> values, long fallback)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? fallback : sorted[sorted.Count / 2];
    }
}
