using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Headroom.Game;
using Headroom.Windows;

namespace Headroom;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/headroom";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IPartyList Party { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly Configuration config;
    private readonly WindowSystem windows = new("Headroom");
    private readonly HeadroomService service;
    private readonly MainWindow window;
    private readonly ServerInfoEntry serverInfo;
    private readonly PlayerMenu playerMenu;
    private readonly ChatTwoMenu chatTwoMenu;

    public Plugin()
    {
        var saved = PluginInterface.GetPluginConfig() as Configuration;
        config = saved ?? Configuration.NewInstall();
        config.Clean();
        service = new HeadroomService(config, Save, Framework, ClientState, Objects, Condition, Targets, Party, Log, PluginInterface, GameGui, Data, GameConfig);
        window = new MainWindow(config, Save, service);
        windows.AddWindow(window);
        serverInfo = new ServerInfoEntry(config, service, DtrBar, Log, () => window.Toggle(), SwitchOnOff);
        playerMenu = new PlayerMenu(config, service, ContextMenu, Objects, Chat);
        chatTwoMenu = new ChatTwoMenu(config, service, playerMenu, PluginInterface, Objects, Log);

        Commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Headroom. /headroom on, off: switch hiding. /headroom show: everyone back for two minutes. "
                          + "/headroom keep: never hide your target, or let them be hidden again. /headroom dj: never hide your target, noted as DJ.",
        });
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += window.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += window.Toggle;
        Framework.Update += serverInfo.Update;
        if (saved == null)
            Framework.Update += Greet;
    }

    /// <summary>After a new install, one line in the chat as soon as you're in the game, then the settings are saved, so it comes only once.</summary>
    private void Greet(IFramework framework)
    {
        if (!ClientState.IsLoggedIn || Objects.LocalPlayer == null)
            return;
        Framework.Update -= Greet;
        var how = config.Enabled ? $"is on ({config.CurrentLevel.Label})" : "is off for now";
        Chat.Print($"Headroom {how}: it hides far, heavily modded players while your game struggles. Type {Command} to set it up.");
        Save();
    }

    private void Save() => PluginInterface.SavePluginConfig(config);

    private void SwitchOnOff() => SetEnabled(!config.Enabled);

    /// <summary>Switches hiding and says so in the chat, naming the place if it has its own settings (then only it changes).</summary>
    private void SetEnabled(bool on)
    {
        config.Enabled = on;
        Save();
        var here = service.PlaceSaved ? $" (own settings of {service.PlaceName})" : string.Empty;
        Chat.Print(config.Enabled ? $"Headroom: on{here}." : $"Headroom: off{here}, everyone shows.");
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "on":
                SetEnabled(true);
                break;
            case "off":
                SetEnabled(false);
                break;
            case "show":
                service.ShowEveryoneForAWhile();
                break;
            case "keep":
                playerMenu.ToggleTarget();
                break;
            case "dj":
                playerMenu.MarkTargetAsDj();
                break;
            default:
                window.Toggle();
                break;
        }
    }

    public void Dispose()
    {
        // Everyone visible again first, whatever happens to the rest.
        try
        {
            service.Dispose();
        }
        finally
        {
            Framework.Update -= serverInfo.Update;
            Framework.Update -= Greet;
            PluginInterface.UiBuilder.Draw -= windows.Draw;
            PluginInterface.UiBuilder.OpenMainUi -= window.Toggle;
            PluginInterface.UiBuilder.OpenConfigUi -= window.Toggle;
            Commands.RemoveHandler(Command);
            windows.RemoveAllWindows();
            serverInfo.Dispose();
            chatTwoMenu.Dispose();
            playerMenu.Dispose();
        }
    }
}
