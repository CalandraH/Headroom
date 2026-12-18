using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using Headroom.Core;

namespace Headroom.Game;

/// <summary>
/// "Headroom: never hide" and "Headroom: never hide (DJ)" in the right-click menu of a player (in the world, the chat,
/// the party list and so on), so a DJ far away on the stage can go on the list for good, before Headroom ever hides
/// them or while they're hidden. <see cref="ChatTwoMenu"/> offers the same in Chat 2.
/// </summary>
internal sealed class PlayerMenu : IDisposable
{
    private readonly Configuration config;
    private readonly HeadroomService service;
    private readonly IContextMenu menu;
    private readonly IObjectTable objects;
    private readonly IChatGui chat;

    public PlayerMenu(Configuration config, HeadroomService service, IContextMenu menu, IObjectTable objects, IChatGui chat)
    {
        this.config = config;
        this.service = service;
        this.menu = menu;
        this.objects = objects;
        this.chat = chat;
        menu.OnMenuOpened += OnOpened;
    }

    private void OnOpened(IMenuOpenedArgs args)
    {
        if (!config.ContextMenu || args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault target)
            return;
        // Players only: NPCs and items have no home world.
        if (target.TargetName.Length == 0 || target.TargetHomeWorld.RowId == 0 || target.TargetObject is not (null or IPlayerCharacter))
            return;
        // Read now: the menu's target data is gone once it closes.
        var name = target.TargetName;
        var key = HeadroomService.KeyOf(name, target.TargetHomeWorld);
        if (objects.LocalPlayer is { } me && HeadroomService.KeyOf(me) == key)
            return;
        if (service.IsAlwaysShown(key))
        {
            args.AddMenuItem(new MenuItem { Name = "Headroom: may hide again", PrefixChar = 'H', OnClicked = _ => Toggle(key, name) });
            return;
        }
        args.AddMenuItem(new MenuItem { Name = "Headroom: never hide", PrefixChar = 'H', OnClicked = _ => Toggle(key, name) });
        args.AddMenuItem(new MenuItem { Name = "Headroom: never hide (DJ)", PrefixChar = 'H', OnClicked = _ => Toggle(key, name, AlwaysList.DjNote) });
    }

    /// <summary>Puts the player on the never-hide list (with the note) or takes them off, and says so in the chat.</summary>
    public void Toggle(string key, string name, string? note = null)
    {
        if (service.ToggleAlwaysShow(key, note))
            chat.Print($"Headroom: {name}{Tag(key)} is never hidden now.");
        else
            chat.Print($"Headroom: {name} is off the never-hide list and may be hidden again.");
    }

    /// <summary>/headroom keep: the same for your target.</summary>
    public void ToggleTarget()
    {
        if (Target() is { } pc)
            Toggle(HeadroomService.KeyOf(pc), pc.Name.TextValue);
    }

    /// <summary>/headroom dj: your target goes on the list as a DJ (or gets the note, if already on it).</summary>
    public void MarkTargetAsDj()
    {
        if (Target() is not { } pc)
            return;
        var key = HeadroomService.KeyOf(pc);
        service.AddAlwaysShow(key, AlwaysList.DjNote);
        chat.Print($"Headroom: {pc.Name.TextValue}{Tag(key)} is never hidden now.");
    }

    private string Tag(string key) => service.NoteForPlayer(key) is { } note ? $" ({note})" : string.Empty;

    /// <summary>Your target if it's another player; otherwise a hint in the chat and null.</summary>
    private IPlayerCharacter? Target()
    {
        if (service.TargetPlayer is not { } pc)
        {
            chat.Print("Headroom: target a player first, then /headroom keep or /headroom dj.");
            return null;
        }
        if (objects.LocalPlayer is { } me && me.EntityId == pc.EntityId)
        {
            chat.Print("Headroom: you never hide yourself. Target someone else first.");
            return null;
        }
        return pc;
    }

    public void Dispose() => menu.OnMenuOpened -= OnOpened;
}
