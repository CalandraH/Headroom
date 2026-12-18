using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Headroom.Core;

namespace Headroom.Game;

/// <summary>
/// The same entries as <see cref="PlayerMenu"/> in Chat 2's right-click menu, under "Integrations": Chat 2 draws its
/// own window and menu, so the game's menu (and Dalamud's entries in it) never opens there. Uses Chat 2's IPC
/// (ChatTwo.Register, Unregister, Available and Invoke). Without Chat 2 nothing happens; once it loads, Headroom
/// registers.
/// </summary>
internal sealed class ChatTwoMenu : IDisposable
{
    private readonly Configuration config;
    private readonly HeadroomService service;
    private readonly PlayerMenu playerMenu;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<string> register;
    private readonly ICallGateSubscriber<string, object?> unregister;
    private readonly ICallGateSubscriber<object?> available;
    private readonly ICallGateSubscriber<string, PlayerPayload?, ulong, Payload?, SeString?, SeString?, object?> invoke;

    /// <summary>What Chat 2 gave Headroom on registering; it passes it back with every menu it draws.</summary>
    private string? id;

    public ChatTwoMenu(Configuration config, HeadroomService service, PlayerMenu playerMenu, IDalamudPluginInterface plugin,
        IObjectTable objects, IPluginLog log)
    {
        this.config = config;
        this.service = service;
        this.playerMenu = playerMenu;
        this.objects = objects;
        this.log = log;
        register = plugin.GetIpcSubscriber<string>("ChatTwo.Register");
        unregister = plugin.GetIpcSubscriber<string, object?>("ChatTwo.Unregister");
        available = plugin.GetIpcSubscriber<object?>("ChatTwo.Available");
        invoke = plugin.GetIpcSubscriber<string, PlayerPayload?, ulong, Payload?, SeString?, SeString?, object?>("ChatTwo.Invoke");
        // Chat 2 says "available" when it loads after Headroom or reloads (then the old id is gone with it).
        available.Subscribe(Register);
        invoke.Subscribe(OnMenu);
        Register();
    }

    private void Register()
    {
        try
        {
            id = register.InvokeFunc();
        }
        catch (Exception e)
        {
            // Chat 2 isn't loaded (IpcNotReadyError) or answers differently: no entries, nothing else breaks.
            id = null;
            log.Debug($"Chat 2 not registered: {e.Message}");
        }
    }

    /// <summary>
    /// Draws the entries inside Chat 2's menu. The player is the one you right-clicked, or else whoever wrote the
    /// message; their name is in every entry so it's clear whom it means.
    /// </summary>
    private void OnMenu(string menuId, PlayerPayload? sender, ulong contentId, Payload? clicked, SeString? senderText, SeString? content)
    {
        if (menuId != id || !config.ContextMenu)
            return;
        try
        {
            if ((clicked as PlayerPayload ?? sender) is not { } player || player.PlayerName.Length == 0 || player.World.RowId == 0)
                return;
            var name = player.PlayerName;
            var key = HeadroomService.KeyOf(name, player.World);
            if (objects.LocalPlayer is { } me && HeadroomService.KeyOf(me) == key)
                return;
            if (service.IsAlwaysShown(key))
            {
                if (ImGui.Selectable($"Headroom: may hide {name} again"))
                    playerMenu.Toggle(key, name);
                return;
            }
            if (ImGui.Selectable($"Headroom: never hide {name}"))
                playerMenu.Toggle(key, name);
            if (ImGui.Selectable($"Headroom: never hide {name} (DJ)"))
                playerMenu.Toggle(key, name, AlwaysList.DjNote);
        }
        catch (Exception e)
        {
            log.Error(e, "Chat 2 menu");
        }
    }

    public void Dispose()
    {
        available.Unsubscribe(Register);
        invoke.Unsubscribe(OnMenu);
        if (id == null)
            return;
        try
        {
            unregister.InvokeAction(id);
        }
        catch (Exception e)
        {
            log.Debug($"Chat 2 not unregistered: {e.Message}");
        }
        id = null;
    }
}
