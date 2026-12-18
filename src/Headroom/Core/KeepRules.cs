using System.Numerics;

namespace Headroom.Core;

/// <summary>
/// "Around friends": players standing close to someone you keep stay too. Anchors are only the groups you picked
/// (friends, party and so on), never players kept by this rule, so it can't chain through a full venue.
/// </summary>
internal static class AroundRule
{
    public const float MaxRadius = 20f;

    /// <summary>For each player, whether they stand within <paramref name="radius"/> of an anchor other than themselves.</summary>
    public static bool[] Kept(IReadOnlyList<Vector3> positions, IReadOnlyList<bool> anchors, IReadOnlyList<bool> hidden, float radius)
    {
        var kept = new bool[positions.Count];
        if (radius <= 0f || !float.IsFinite(radius))
            return kept;
        var anchorIndices = Enumerable.Range(0, positions.Count).Where(i => anchors[i]).ToList();
        if (anchorIndices.Count == 0)
            return kept;
        for (var i = 0; i < positions.Count; i++)
        {
            foreach (var a in anchorIndices)
            {
                // The same margin as "near you": someone at the edge isn't hidden and shown over and over.
                if (a != i && NearRule.IsNear(Vector3.Distance(positions[i], positions[a]), radius, hidden[i]))
                {
                    kept[i] = true;
                    break;
                }
            }
        }
        return kept;
    }
}

/// <summary>
/// The never-hide list (called AlwaysShow in the settings file). An entry is "Name@World", or just "Name" when you
/// don't know the world (then it matches that name on every world). An entry can carry a short note, like "DJ".
/// </summary>
internal static class AlwaysList
{
    public const string DjNote = "DJ";
    public const int NoteLength = 24;

    /// <summary>Trims and collapses spaces, at most <see cref="NoteLength"/> characters. Empty if nothing usable.</summary>
    public static string CleanNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return string.Empty;
        var text = string.Join(' ', note.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= NoteLength ? text : text[..NoteLength].TrimEnd();
    }

    /// <summary>Notes only for entries still on the list, cleaned, keyed case-insensitively.</summary>
    public static Dictionary<string, string> CleanNotes(IReadOnlyDictionary<string, string>? notes, IEnumerable<string> entries)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (notes == null)
            return result;
        var onList = new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, note) in notes)
        {
            var key = Clean(entry);
            var text = CleanNote(note);
            if (key.Length > 0 && text.Length > 0 && onList.Contains(key))
                result[key] = text;
        }
        return result;
    }

    /// <summary>The note that goes with a player: of their own "Name@World" entry, else of a bare-name entry. Null if none.</summary>
    public static string? NoteFor(IReadOnlyDictionary<string, string> notes, string key)
    {
        if (notes.TryGetValue(key, out var note))
            return note;
        return notes.TryGetValue(NameOf(key), out note) ? note : null;
    }

    public static string NameOf(string key)
    {
        var at = key.IndexOf('@');
        return at < 0 ? key : key[..at];
    }

    /// <summary>Trims and collapses spaces: " Some  Name @ World " becomes "Some Name@World". Empty if nothing usable.</summary>
    public static string Clean(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
            return string.Empty;
        var parts = entry.Split('@', 2);
        var name = string.Join(' ', parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0)
            return string.Empty;
        if (parts.Length == 1)
            return name;
        var world = parts[1].Trim();
        return world.Length == 0 ? name : $"{name}@{world}";
    }

    public static bool Matches(IEnumerable<string> entries, string key)
    {
        var name = NameOf(key);
        return entries.Any(e => e.Equals(key, StringComparison.OrdinalIgnoreCase)
                                || (!e.Contains('@') && e.Equals(name, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Removes every entry that matches the player: "Name@World" and a bare "Name". Returns how many went.</summary>
    public static int Remove(List<string> entries, string key)
    {
        var name = NameOf(key);
        return entries.RemoveAll(e => e.Equals(key, StringComparison.OrdinalIgnoreCase)
                                      || (!e.Contains('@') && e.Equals(name, StringComparison.OrdinalIgnoreCase)));
    }
}
