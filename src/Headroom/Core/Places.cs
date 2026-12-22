namespace Headroom.Core;

/// <summary>The settings a place can have its own of. Everything else (who stays, the lists, options) is the same everywhere.</summary>
[Serializable]
public sealed class PlaceSettings
{
    public bool Enabled { get; set; } = true;
    public string Level { get; set; } = Core.Level.DefaultId;
    public float CustomTargetFps { get; set; } = 45f;
    public float CustomMemoryLimit { get; set; } = 0.93f;
    public int MaxHidden { get; set; }
    public Priority Priority { get; set; } = Priority.Balanced;
    public float NearRadius { get; set; } = 10f;
    public float AroundRadius { get; set; }
    public OutOfViewMode OutOfView { get; set; } = OutOfViewMode.First;

    /// <summary>Fixes values a hand-edited or older file may hold.</summary>
    internal void Clean()
    {
        Level = Configuration.CleanLevel(Level);
        var custom = Core.Level.Resolve(Core.Level.CustomId, CustomTargetFps, CustomMemoryLimit);
        CustomTargetFps = custom.TargetFps;
        CustomMemoryLimit = custom.MemoryLimit;
        MaxHidden = Configuration.CleanMaxHidden(MaxHidden);
        Priority = Configuration.CleanPriority(Priority);
        NearRadius = Configuration.CleanNear(NearRadius);
        AroundRadius = Configuration.CleanAround(AroundRadius);
        OutOfView = Configuration.CleanOutOfView(OutOfView);
    }
}

/// <summary>A place with its own settings: a house (by its address) or a zone such as Limsa Lominsa.</summary>
[Serializable]
public sealed class Place
{
    /// <summary>"house:" and the game's house id in hex, or "zone:" and the zone's id.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>As the window shows it, like "Mist, Ward 5, Plot 12 (Phoenix)".</summary>
    public string Name { get; set; } = string.Empty;

    public PlaceSettings Settings { get; set; } = new();
}

/// <summary>
/// Switching settings when you arrive somewhere. The settings in use always live in the configuration itself, so the
/// window and the rest of the plugin read them as before; this only swaps them in and out. Before a swap, what is in
/// use is stored back where it belongs (the place you left, or "everywhere else"), so changes made at a place stay
/// that place's.
/// </summary>
internal static class PlaceRules
{
    public static PlaceSettings Capture(Configuration c) => new()
    {
        Enabled = c.Enabled,
        Level = c.Level,
        CustomTargetFps = c.CustomTargetFps,
        CustomMemoryLimit = c.CustomMemoryLimit,
        MaxHidden = c.MaxHidden,
        Priority = c.Priority,
        NearRadius = c.NearRadius,
        AroundRadius = c.AroundRadius,
        OutOfView = c.OutOfView,
    };

    public static void Apply(Configuration c, PlaceSettings s)
    {
        c.Enabled = s.Enabled;
        c.Level = s.Level;
        c.CustomTargetFps = s.CustomTargetFps;
        c.CustomMemoryLimit = s.CustomMemoryLimit;
        c.MaxHidden = s.MaxHidden;
        c.Priority = s.Priority;
        c.NearRadius = s.NearRadius;
        c.AroundRadius = s.AroundRadius;
        c.OutOfView = s.OutOfView;
    }

    public static Place? Find(Configuration c, string? key) => key == null ? null : c.Places.FirstOrDefault(p => p.Key == key);

    /// <summary>You are at <paramref name="key"/> now. Returns whether the settings in use changed hands.</summary>
    public static bool Arrive(Configuration c, string key)
    {
        var next = Find(c, key);
        if (c.ActivePlace == next?.Key)
            return false;
        StoreInUse(c);
        if (next != null)
        {
            Apply(c, next.Settings);
            c.ActivePlace = next.Key;
        }
        else
        {
            if (c.Elsewhere != null)
                Apply(c, c.Elsewhere);
            c.ActivePlace = null;
        }
        return true;
    }

    /// <summary>
    /// You left the place you were at (a loading screen began). Its settings are stored back and your settings for
    /// everywhere else take over until the next place is known, so a change made in between doesn't land in the place
    /// you left. Returns whether the settings in use changed hands.
    /// </summary>
    public static bool Leave(Configuration c)
    {
        if (c.ActivePlace == null)
            return false;
        StoreInUse(c);
        if (c.Elsewhere != null)
            Apply(c, c.Elsewhere);
        c.ActivePlace = null;
        return true;
    }

    /// <summary>
    /// Gives the place you are at its own settings, starting as a copy of those in use. From then on, changes made
    /// there stay there; everywhere else keeps what was in use.
    /// </summary>
    public static void Remember(Configuration c, string key, string name)
    {
        if (Find(c, key) != null)
            return;
        StoreInUse(c);
        c.Places.Add(new Place { Key = key, Name = name, Settings = Capture(c) });
        c.ActivePlace = key;
    }

    /// <summary>Drops a place's own settings. If you are there, your settings for everywhere else take over.</summary>
    public static void Forget(Configuration c, string key)
    {
        if (Find(c, key) is not { } place)
            return;
        c.Places.Remove(place);
        if (c.ActivePlace != key)
            return;
        if (c.Elsewhere != null)
            Apply(c, c.Elsewhere);
        c.ActivePlace = null;
    }

    private static void StoreInUse(Configuration c)
    {
        if (Find(c, c.ActivePlace) is { } active)
            active.Settings = Capture(c);
        else
            c.Elsewhere = Capture(c);
    }
}
