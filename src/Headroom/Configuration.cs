using Dalamud.Configuration;
using Headroom.Core;

namespace Headroom;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Hide players when the game struggles.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Id of a <see cref="Core.Level"/> preset, or "custom".</summary>
    public string Level { get; set; } = Core.Level.DefaultId;

    public float CustomTargetFps { get; set; } = 45f;
    public float CustomMemoryLimit { get; set; } = 0.93f;

    public bool KeepFriends { get; set; } = true;
    public bool KeepFreeCompany { get; set; } = true;
    public bool KeepAlliance { get; set; } = true;

    /// <summary>Players this close (yalms) are never hidden.</summary>
    public float NearRadius { get; set; } = 10f;

    /// <summary>Players who have you targeted stay.</summary>
    public bool KeepTargetingMe { get; set; } = true;

    /// <summary>Players in performance mode (playing an instrument) stay.</summary>
    public bool KeepPerformers { get; set; } = true;

    /// <summary>Players with the online status "Looking to Meld Materia" (the materia icon, venue staff) stay.</summary>
    public bool KeepMateriaIcon { get; set; } = true;

    /// <summary>Players this close (yalms) to someone in the groups below stay too; 0 turns it off.</summary>
    public float AroundRadius { get; set; }

    public bool AroundFriends { get; set; } = true;
    public bool AroundParty { get; set; } = true;
    public bool AroundFreeCompany { get; set; }
    public bool AroundAlwaysShow { get; set; }
    public bool AroundTarget { get; set; }

    /// <summary>"Headroom: never hide" (and "never hide (DJ)") in the right-click menu of players.</summary>
    public bool ContextMenu { get; set; } = true;

    /// <summary>Keep the server info entry even while nobody is hidden (and while Headroom is off).</summary>
    public bool ServerInfoAlways { get; set; }

    /// <summary>Left click on the server info entry switches Headroom on and off; right click opens the window. False: the other way round.</summary>
    public bool ServerInfoLeftClickToggles { get; set; }

    /// <summary>Hide at most this many players; 0 for no limit.</summary>
    public int MaxHidden { get; set; }

    internal const int MaxHiddenLimit = 50;

    /// <summary>What matters more while hiding people brings little: seeing them or the frame rate.</summary>
    public Priority Priority { get; set; } = Priority.Balanced;

    /// <summary>Whether players off the screen go first when Headroom picks whom to hide.</summary>
    public OutOfViewMode OutOfView { get; set; } = OutOfViewMode.First;

    /// <summary>Bring hidden players back while they're off the screen.</summary>
    public bool ReturnOutOfView { get; set; } = true;

    /// <summary>Wait at most this many seconds for that, then bring one back on screen anyway.</summary>
    public int ReturnWaitSeconds { get; set; } = 20;

    internal const int MaxReturnWait = 120;

    /// <summary>Places with their own settings (a house, or a zone such as Limsa Lominsa).</summary>
    public List<Place> Places { get; set; } = [];

    /// <summary>Your settings for everywhere else, kept here while a place's own settings are in use.</summary>
    public PlaceSettings? Elsewhere { get; set; }

    /// <summary>The place whose settings are in use right now; null: your settings for everywhere else.</summary>
    public string? ActivePlace { get; set; }

    /// <summary>"Name@World" (or just "Name" for every world) of players who are never hidden.</summary>
    public List<string> AlwaysShow { get; set; } = [];

    /// <summary>A short note per entry of the never-hide list, like "DJ"; the key is the entry as it stands in the list.</summary>
    public Dictionary<string, string> AlwaysShowNotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Also hide the name of hidden players (an extra render flag; not tested in game yet).</summary>
    public bool HideNames { get; set; }

    /// <summary>
    /// Write the detailed log (logs\headroom-YYYY-MM-DD.jsonl) for working out what hiding brings. Off for new installs
    /// since 0.4.7; a saved setting stays as it was.
    /// </summary>
    public bool WriteLog { get; set; }

    /// <summary>
    /// Also log what /xlstats measures per plugin (only while its tracking is on, and only with <see cref="WriteLog"/>).
    /// Off by default: it reads Dalamud internals, and the lines name your plugins.
    /// </summary>
    public bool LogPluginTimes { get; set; }

    /// <summary>
    /// The window shows the first steps instead of everything else, until they're done. Only a new install starts with
    /// it (<see cref="NewInstall"/>): a file saved before 0.4.9 has no such entry and counts as set up.
    /// </summary>
    public bool ShowFirstSteps { get; set; }

    /// <summary>The number of hidden players in the server info bar.</summary>
    public bool InServerInfoBar { get; set; } = true;

    /// <summary>
    /// The best frame rate when the plugin last stopped, and which run of the game it belongs to ("process id:start
    /// ticks"). Not a setting: a reload or update in the same game takes the best over, a new game start doesn't.
    /// </summary>
    public float CarriedBestFps { get; set; }

    public string CarriedBestGame { get; set; } = string.Empty;

    /// <summary>The settings of a plugin that has none saved yet.</summary>
    internal static Configuration NewInstall() => new() { ShowFirstSteps = true };

    internal Level CurrentLevel => Core.Level.Resolve(Level, CustomTargetFps, CustomMemoryLimit);

    internal ViewRules View => new(OutOfView, ReturnOutOfView, TimeSpan.FromSeconds(ReturnWaitSeconds));

    internal const float MinNear = 0f;
    internal const float MaxNear = 30f;

    /// <summary>Fixes values a hand-edited or older file may hold.</summary>
    internal void Clean()
    {
        AlwaysShow = (AlwaysShow ?? [])
            .Select(AlwaysList.Clean)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        AlwaysShowNotes = AlwaysList.CleanNotes(AlwaysShowNotes, AlwaysShow);

        Places = (Places ?? [])
            .Where(p => p is { Settings: not null } && !string.IsNullOrWhiteSpace(p.Key))
            .DistinctBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var place in Places)
        {
            place.Name = string.IsNullOrWhiteSpace(place.Name) ? place.Key : place.Name;
            place.Settings.Clean();
        }
        Elsewhere?.Clean();
        // In use were the settings of a place that is gone: everywhere else takes over.
        if (ActivePlace != null && PlaceRules.Find(this, ActivePlace) == null)
        {
            if (Elsewhere != null)
                PlaceRules.Apply(this, Elsewhere);
            ActivePlace = null;
        }

        NearRadius = CleanNear(NearRadius);
        AroundRadius = CleanAround(AroundRadius);
        MaxHidden = CleanMaxHidden(MaxHidden);
        Level = CleanLevel(Level);
        var custom = Core.Level.Resolve(Core.Level.CustomId, CustomTargetFps, CustomMemoryLimit);
        CustomTargetFps = custom.TargetFps;
        CustomMemoryLimit = custom.MemoryLimit;
        Priority = CleanPriority(Priority);
        OutOfView = CleanOutOfView(OutOfView);
        ReturnWaitSeconds = Math.Clamp(ReturnWaitSeconds, 0, MaxReturnWait);
    }

    internal static float CleanNear(float v) => float.IsFinite(v) ? Math.Clamp(v, MinNear, MaxNear) : 10f;

    internal static float CleanAround(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, AroundRule.MaxRadius) : 0f;

    internal static int CleanMaxHidden(int v) => Math.Clamp(v, 0, MaxHiddenLimit);

    /// <summary>A saved level id, or the default if it's unknown. Before 0.4.8 the levels were "gentle", "balanced" and "smooth".</summary>
    internal static string CleanLevel(string? id)
    {
        id = id switch
        {
            "gentle" => "mild",
            "balanced" => "medium",
            "smooth" => "strong",
            _ => id,
        };
        return id != null && (id == Core.Level.CustomId || Core.Level.Presets.Any(l => l.Id == id)) ? id : Core.Level.DefaultId;
    }

    internal static Priority CleanPriority(Priority p) => Enum.IsDefined(p) ? p : Priority.Balanced;

    internal static OutOfViewMode CleanOutOfView(OutOfViewMode m) => Enum.IsDefined(m) ? m : OutOfViewMode.First;
}
