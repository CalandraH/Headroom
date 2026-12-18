using Dalamud.Game.Gui.Dtr;
using Dalamud.Plugin.Services;
using Headroom.Game;

namespace Headroom.Windows;

/// <summary>
/// "Hidden: 3" in the server info bar while players are hidden, "Headroom: off" while it's off. One click opens the
/// window, the other switches Headroom on and off (which one is which is an option).
/// </summary>
internal sealed class ServerInfoEntry(Configuration config, HeadroomService service, IDtrBar dtrBar, IPluginLog log, Action open, Action switchOnOff)
    : IDisposable
{
    private const string Title = "Headroom";
    private IDtrBarEntry? entry;
    private bool failed;
    private string shown = string.Empty;
    private bool? leftToggles;

    public void Update(IFramework _)
    {
        var count = service.HiddenCount;
        // While it's off the entry stays, so it can be switched on again from there.
        var wanted = config.InServerInfoBar && (count > 0 || !config.Enabled || config.ServerInfoAlways);
        if (!wanted)
        {
            if (entry is { Shown: true })
                entry.Shown = false;
            return;
        }
        if (entry == null)
        {
            if (failed)
                return;
            try
            {
                entry = dtrBar.Get(Title);
                entry.OnClick = OnClick;
            }
            catch (Exception e)
            {
                // Tried once per start: Dalamud refuses a second entry with the same name.
                failed = true;
                log.Warning(e, "Adding Headroom to the server info bar failed.");
                return;
            }
        }
        if (leftToggles != config.ServerInfoLeftClickToggles)
        {
            leftToggles = config.ServerInfoLeftClickToggles;
            entry.Tooltip = leftToggles.Value
                ? "Players Headroom hides to keep your game smooth.\nLeft click: switch Headroom on or off.\nRight click: open the window."
                : "Players Headroom hides to keep your game smooth.\nLeft click: open the window.\nRight click: switch Headroom on or off.";
        }
        var text = config.Enabled ? $"Hidden: {count}" : "Headroom: off";
        if (text != shown)
        {
            entry.Text = text;
            shown = text;
        }
        if (!entry.Shown)
            entry.Shown = true;
    }

    private void OnClick(DtrInteractionEvent e)
    {
        var left = e.ClickType == MouseClickType.Left;
        if (left == config.ServerInfoLeftClickToggles)
            switchOnOff();
        else
            open();
    }

    public void Dispose() => entry?.Remove();
}
