using System.Numerics;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;

namespace Headroom.Game;

/// <summary>
/// Whether a player is on the screen, and since when they're off it. Only reads where the camera looks
/// (<c>IGameGui.WorldToScreen</c>, Dalamud), never game memory. Runs on the framework thread.
/// </summary>
internal sealed class ViewTracker(IGameGui gui)
{
    /// <summary>Someone this far past the edge (a share of the screen width) still counts as on the screen.</summary>
    private const float EdgeMargin = 0.06f;

    /// <summary>Feet, middle and head (yalms above the position), so tall players and close ones count while partly visible.</summary>
    private static readonly float[] Heights = [0.1f, 1.0f, 2.0f];

    private readonly Dictionary<uint, DateTime> offSince = [];

    /// <summary>On the screen now, and how long they've been off it (zero while on it).</summary>
    public (bool InView, TimeSpan OutFor) Look(uint id, Vector3 position, DateTime now)
    {
        if (OnScreen(position))
        {
            offSince.Remove(id);
            return (true, TimeSpan.Zero);
        }
        if (!offSince.TryGetValue(id, out var since))
            offSince[id] = since = now;
        return (false, now - since);
    }

    /// <summary>Forgets players who left.</summary>
    public void KeepOnly(IReadOnlySet<uint> present)
    {
        foreach (var id in offSince.Keys.Where(id => !present.Contains(id)).ToList())
            offSince.Remove(id);
    }

    public void Clear() => offSince.Clear();

    private bool OnScreen(Vector3 feet)
    {
        var viewport = ImGuiHelpers.MainViewport;
        var min = viewport.Pos;
        var size = viewport.Size;
        if (size.X <= 0 || size.Y <= 0)
            return true;
        var margin = size.X * EdgeMargin;
        foreach (var height in Heights)
        {
            // False: behind the camera.
            if (!gui.WorldToScreen(feet with { Y = feet.Y + height }, out var p, out _))
                continue;
            if (p.X >= min.X - margin && p.X <= min.X + size.X + margin && p.Y >= min.Y - margin && p.Y <= min.Y + size.Y + margin)
                return true;
        }
        return false;
    }
}
