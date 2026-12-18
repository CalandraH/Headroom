using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using DalamudKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace Headroom.Game;

/// <summary>
/// Hides and shows players the way Penumbra's redraw does (Penumbra Interop/Services/RedrawService.cs,
/// WriteInvisible and WriteVisible): set the Model bit of the game object's render flags
/// (ClientStructs <see cref="VisibilityFlags.Model"/> = 0x2, Penumbra's DrawState.Invisibility) and let the game
/// unload the model; clear it and the game builds it again. A Mount or Ornament (fashion accessory) object in the
/// next slot belongs to the player and gets the same bit. Only bits Headroom added are cleared again.
/// Optionally also sets 0x800 (ClientStructs VisibilityFlags.Nameplate; Penumbra calls it IsLoading) to hide the
/// name: not tested in game yet.
/// Every frame it re-applies the bit (another plugin's redraw clears it) and shows players who mounted up.
/// Before each write it checks the slot still holds the same player.
/// </summary>
internal sealed unsafe class Hider(IObjectTable objects)
{
    internal sealed class Hidden
    {
        public required uint Id;
        public required ushort Index;
        public required string Key;
        public required string Name;

        /// <summary>The bits Headroom added (a bit someone else had set already isn't ours to clear).</summary>
        public required VisibilityFlags Added;

        public required DateTime Since;
        public required string Why;

        /// <summary>Where you and they stood when they were hidden, for the log when they come back.</summary>
        public required System.Numerics.Vector3 YouAt;

        public required System.Numerics.Vector3 TheyAt;
    }

    private const VisibilityFlags Model = VisibilityFlags.Model;
    private readonly Dictionary<uint, Hidden> hidden = [];

    public IReadOnlyCollection<Hidden> All => hidden.Values;
    public int Count => hidden.Count;
    public bool IsHidden(uint id) => hidden.ContainsKey(id);

    public bool Hide(IPlayerCharacter player, string key, string why, bool hideName, DateTime now, System.Numerics.Vector3 youAt)
    {
        if (hidden.ContainsKey(player.EntityId) || !IsSame(player.ObjectIndex, player.EntityId, out var obj))
            return false;
        // Only a player whose model is up and not already hidden by someone else (a redraw in progress).
        if (obj->DrawObject == null || (obj->RenderFlags & Model) != 0)
            return false;
        var wanted = hideName ? Model | VisibilityFlags.Nameplate : Model;
        var added = wanted & ~obj->RenderFlags;
        obj->RenderFlags |= added;
        SetCompanion(player.ObjectIndex, true);
        hidden[player.EntityId] = new Hidden
        {
            Id = player.EntityId,
            Index = player.ObjectIndex,
            Key = key,
            Name = player.Name.TextValue,
            Added = added,
            Since = now,
            Why = why,
            YouAt = youAt,
            TheyAt = player.Position,
        };
        return true;
    }

    public void Show(uint id)
    {
        if (hidden.Remove(id, out var entry))
            Restore(entry);
    }

    /// <summary>Shows everyone. Safe after a zone change too: a slot that holds someone else is left alone.</summary>
    public void ShowAll()
    {
        foreach (var entry in hidden.Values)
            Restore(entry);
        hidden.Clear();
    }

    /// <summary>
    /// Every frame: keeps hidden players hidden, drops those who left, and shows those who mounted up (hiding a
    /// rider isn't tested). Returns the names of players shown because they mounted.
    /// </summary>
    public List<(uint Id, string Name)>? Enforce()
    {
        List<uint>? gone = null;
        List<(uint, string)>? mounted = null;
        foreach (var entry in hidden.Values)
        {
            if (!IsSame(entry.Index, entry.Id, out var obj))
            {
                (gone ??= []).Add(entry.Id);
                continue;
            }
            var mode = ((Character*)obj)->Mode;
            if (mode is CharacterModes.Mounted or CharacterModes.RidingPillion)
            {
                Restore(entry);
                (gone ??= []).Add(entry.Id);
                (mounted ??= []).Add((entry.Id, entry.Name));
                continue;
            }
            if ((obj->RenderFlags & entry.Added) != entry.Added)
                obj->RenderFlags |= entry.Added;
            SetCompanion(entry.Index, true);
        }
        if (gone != null)
        {
            foreach (var id in gone)
                hidden.Remove(id);
        }
        return mounted;
    }

    private void Restore(Hidden entry)
    {
        if (!IsSame(entry.Index, entry.Id, out var obj))
            return;
        obj->RenderFlags &= ~entry.Added;
        SetCompanion(entry.Index, false);
    }

    /// <summary>The Mount or Ornament object in the slot after a player (Penumbra does the same).</summary>
    private void SetCompanion(ushort playerIndex, bool hide)
    {
        var next = objects[playerIndex + 1];
        if (next is not { ObjectKind: DalamudKind.Mount or DalamudKind.Ornament } || next.Address == 0)
            return;
        var obj = (GameObject*)next.Address;
        if (hide)
            obj->RenderFlags |= Model;
        else
            obj->RenderFlags &= ~Model;
    }

    /// <summary>The object at <paramref name="index"/> is still the player with this entity id.</summary>
    private bool IsSame(ushort index, uint id, out GameObject* obj)
    {
        obj = null;
        if (objects[index] is not IPlayerCharacter player || player.EntityId != id || player.Address == 0)
            return false;
        obj = (GameObject*)player.Address;
        return true;
    }
}
