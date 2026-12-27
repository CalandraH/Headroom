using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Headroom.Core;
using Headroom.Game;

namespace Headroom.Windows;

/// <summary>The one window: the switch and level on top, then who is hidden, then the rarely needed parts folded away.</summary>
internal sealed class MainWindow : Window
{
    private readonly Configuration config;
    private readonly Action save;
    private readonly HeadroomService service;
    private string newEntry = string.Empty;

    public MainWindow(Configuration config, Action save, HeadroomService service) : base("Headroom###HeadroomMain")
    {
        this.config = config;
        this.save = save;
        this.service = service;
        Size = new Vector2(600, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 280), MaximumSize = new Vector2(1400, 1600) };
    }

    public override void Draw()
    {
        if (config.ShowFirstSteps)
        {
            // Changes here go to the place's own settings if it has some, so say so; offering them is for later.
            if (service.PlaceSaved)
                DrawPlace();
            DrawFirstSteps();
            return;
        }
        DrawPlace();
        var enabled = config.Enabled;
        if (ImGui.Checkbox("Hide far, heavy players when my game struggles", ref enabled))
        {
            config.Enabled = enabled;
            save();
        }
        ImGuiComponents.HelpMarker(
            "When your frame rate drops or graphics memory runs full, Headroom hides one player at a time: the ones whose mods cost the most, furthest away first. "
            + "With headroom again, they return one by one. This changes only what you see.\n"
            + "Everyone shows in group pose, duties, PvP and cutscenes, and for a moment after you change zones.");

        DrawLevel();

        ImGui.Spacing();
        ImGui.TextWrapped(service.Status);
        DrawNumbers();

        if (service.ShowingAllUntil != null)
        {
            if (ImGui.Button("Carry on now"))
                service.Resume();
        }
        else if (ImGui.Button("Show everyone for 2 minutes"))
        {
            service.ShowEveryoneForAWhile();
        }

        ImGui.Separator();
        DrawHidden();

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Who always stays"))
            DrawKeep();
        if (ImGui.CollapsingHeader("This session"))
            DrawSession();
        if (config.Places.Count > 0 && ImGui.CollapsingHeader("Places with their own settings"))
            DrawPlaces();
        if (ImGui.CollapsingHeader("Details"))
            DrawDetails();
        if (ImGui.CollapsingHeader("Options"))
            DrawOptions();
    }

    /// <summary>The few choices that matter at the start, instead of everything else until "Done".</summary>
    private void DrawFirstSteps()
    {
        ImGui.TextColored(ImGuiColors.ParsedGreen, "First steps");
        ImGui.TextWrapped("Headroom hides far, heavily modded players while your game struggles, and brings them back when it can. Only you see the difference.");

        ImGui.Spacing();
        ImGui.TextUnformatted("1. How strongly should it step in?");
        ImGui.Indent();
        var current = config.CurrentLevel;
        var style = ImGui.GetStyle();
        var textAt = ImGui.GetCursorPosX() + ImGui.GetFrameHeight() + style.ItemInnerSpacing.X
                     + Level.Presets.Max(l => ImGui.CalcTextSize(l.Label).X) + style.ItemSpacing.X;
        foreach (var level in Level.Presets)
        {
            if (ImGui.RadioButton(level.Label, level.Id == current.Id))
            {
                config.Level = level.Id;
                save();
            }
            ImGui.SameLine(textAt);
            Dim(level.Tooltip);
        }
        Dim("Mild is a good start. You can change it any time at the top (Strength).");
        ImGui.Unindent();

        ImGui.Spacing();
        ImGui.TextUnformatted("2. Who always stays?");
        ImGuiComponents.HelpMarker(
            "Also on: anyone targeting you, anyone playing an instrument and anyone with the materia icon. "
            + "All of it is under \"Who always stays\" later.");
        ImGui.Indent();
        Dim("Always: you, your target, your party and players on a mount.");
        var changed = Checkbox("Friends", config.KeepFriends, v => config.KeepFriends = v);
        ImGui.SameLine();
        changed |= Checkbox("My free company", config.KeepFreeCompany, v => config.KeepFreeCompany = v);
        ImGui.SameLine();
        changed |= Checkbox("Alliance", config.KeepAlliance, v => config.KeepAlliance = v);
        var near = config.NearRadius;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Anyone this close to me", ref near, Configuration.MinNear, Configuration.MaxNear, "%.0f yalms"))
        {
            config.NearRadius = near;
            changed = true;
        }
        if (changed)
            save();
        ImGui.Unindent();

        ImGui.Spacing();
        ImGui.TextUnformatted("3. People who must never vanish, like a DJ");
        ImGuiComponents.HelpMarker(
            "In Chat 2 the entries are under \"Integrations\". Or target them and type /headroom keep, or /headroom dj for a DJ. "
            + "The list is under \"Who always stays\" later.");
        ImGui.Indent();
        ImGui.TextWrapped("Right-click them in the world, the chat or the party list and choose \"Headroom: never hide\", or \"Headroom: never hide (DJ)\".");
        ImGui.Unindent();

        ImGui.Spacing();
        ImGui.TextUnformatted("4. Where you see it");
        ImGui.Indent();
        if (Checkbox("Show the count in the server info bar", config.InServerInfoBar, v => config.InServerInfoBar = v))
            save();
        ImGuiComponents.HelpMarker("\"Hidden: 3\" at the top right of the screen while players are hidden. Click it to open this window.");
        ImGui.Unindent();

        ImGui.Spacing();
        if (ImGui.Button("Done"))
        {
            config.ShowFirstSteps = false;
            save();
        }
        ImGui.SameLine();
        Dim("Everything else is in this window, folded away.");
    }

    /// <summary>Greyed text that wraps, its later lines starting where the first one did.</summary>
    private static void Dim(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private const string PlaceSettingsList =
        "on or off, strength, hide at most, players out of view, \"Anyone this close to me\" and \"Anyone this close to\"";

    /// <summary>Where you are, and whether this place has its own settings.</summary>
    private void DrawPlace()
    {
        if (service.PlaceName is not { } name)
            return;
        if (service.PlaceSaved)
        {
            ImGui.TextColored(ImGuiColors.ParsedGreen, $"Own settings of {name}");
            ImGuiComponents.HelpMarker(
                $"This place keeps its own settings: {PlaceSettingsList}. What you change here stays here. "
                + "They switch in by themselves when you arrive; everywhere else your other settings apply.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Forget this place") && config.ActivePlace is { } key)
                service.ForgetPlace(key);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Your settings for everywhere else apply here again.");
            return;
        }
        ImGui.TextDisabled($"Here: {name}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Own settings for this place"))
            service.RememberPlace();
        ImGuiComponents.HelpMarker(
            $"Gives this place its own settings, starting as a copy of the ones you have now: {PlaceSettingsList}. "
            + "Then change them here; they switch in by themselves whenever you arrive. Everywhere else keeps your current settings.\n"
            + "Inside a house this is that house (its address), elsewhere the whole zone, like Limsa Lominsa Lower Decks.");
    }

    private void DrawPlaces()
    {
        string? forget = null;
        foreach (var place in config.Places)
        {
            ImGui.PushID(place.Key);
            if (ImGui.SmallButton("Forget"))
                forget = place.Key;
            ImGui.SameLine();
            var s = place.Settings;
            var here = config.ActivePlace == place.Key;
            // While you're there, the settings in use are that place's newest.
            var level = here ? config.CurrentLevel : Level.Resolve(s.Level, s.CustomTargetFps, s.CustomMemoryLimit);
            var on = here ? config.Enabled : s.Enabled;
            ImGui.TextUnformatted($"{place.Name}{(here ? " (here)" : string.Empty)}: {(on ? level.Label : "off")}");
            ImGui.PopID();
        }
        if (forget != null)
            service.ForgetPlace(forget);
    }

    private void DrawSession()
    {
        var stats = service.Stats;
        var now = DateTime.UtcNow;
        ImGui.TextUnformatted($"Since {stats.Since.ToLocalTime():HH:mm} ({SessionStats.Duration(now - stats.Since)})");
        ImGuiComponents.HelpMarker(
            "Starts over when you log in. Per place: how long you were there, the average frame rate, how often it was under the target while Headroom was at work, "
            + "players around you, and how many were hidden on average and at most. Loading screens and the wait after arriving don't count.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy##session"))
            ImGui.SetClipboardText(stats.Text(now));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Puts this summary on the clipboard, to paste it somewhere.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Start over"))
            service.ResetStats();

        var rows = stats.Rows;
        if (rows.Count > 0)
        {
            const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit;
            if (ImGui.BeginTable("##session", 6, flags))
            {
                ImGui.TableSetupColumn("Place", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Time");
                ImGui.TableSetupColumn("fps");
                ImGui.TableSetupColumn("Under target");
                ImGui.TableSetupColumn("Players");
                ImGui.TableSetupColumn("Hidden");
                ImGui.TableHeadersRow();
                foreach (var r in rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(r.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(SessionStats.Duration(TimeSpan.FromSeconds(r.Seconds)));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(r.Fps is { } fps ? $"{fps:0}" : "-");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(r.BelowShare is { } below ? $"{below * 100:0}%" : "-");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{r.Players:0}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{r.Hidden:0.0} (at most {r.MostHidden})");
                }
                ImGui.EndTable();
            }
        }
        ImGui.TextWrapped(stats.HidesLine());
        ImGui.TextWrapped(stats.ChecksLine());
        ImGui.TextWrapped(stats.KeptLine());
    }

    private void DrawLevel()
    {
        var current = config.CurrentLevel;
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("Strength", current.Label))
        {
            foreach (var level in Level.Presets)
            {
                if (ImGui.Selectable(level.Label, level.Id == current.Id))
                {
                    config.Level = level.Id;
                    save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(level.Tooltip);
            }
            if (ImGui.Selectable("Custom", current.Id == Level.CustomId))
            {
                config.Level = Level.CustomId;
                save();
            }
            ImGui.EndCombo();
        }
        ImGuiComponents.HelpMarker(string.Join("\n", Level.Presets.Select(l => $"{l.Label}: {l.Tooltip}"))
                                   + "\nCustom: your own numbers.\nThe frame rate it defends is never more than 90% of the best your PC managed since the plugin started (with a 60 fps cap: at most 54).");

        var priority = (int)config.Priority;
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("Priority", ref priority, "People first\0Balanced\0Frame rate first\0"))
        {
            config.Priority = Configuration.CleanPriority((Priority)priority);
            save();
        }
        ImGuiComponents.HelpMarker(
            "What matters more to you when hiding people barely helps.\n"
            + "People first: gives up soon, and people come back with less room above the target. You see more people, but some may come and go more often.\n"
            + "Balanced: hides as long as it clearly helps. If it doesn't, people come back, except those who clearly cost frame rate together.\n"
            + "Frame rate first: keeps trying longest. After giving up, whoever seemed to help stays hidden, so more people may be gone for little.");

        var max = config.MaxHidden;
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Hide at most", ref max, 0, Configuration.MaxHiddenLimit, max == 0 ? "no limit" : "%d players"))
        {
            config.MaxHidden = Math.Clamp(max, 0, Configuration.MaxHiddenLimit);
            save();
        }
        ImGuiComponents.HelpMarker("How many players you're willing to lose at most. 0: no limit. Lowering it brings the extra ones back at once.");

        DrawView();

        if (current.Id != Level.CustomId)
            return;
        var fps = config.CustomTargetFps;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Keep the frame rate above", ref fps, Level.MinFps, Level.MaxFps, "%.0f fps"))
        {
            config.CustomTargetFps = fps;
            save();
        }
        var memory = config.CustomMemoryLimit * 100f;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Keep graphics memory under", ref memory, Level.MinMemory * 100f, Level.MaxMemory * 100f, "%.0f%%"))
        {
            config.CustomMemoryLimit = memory / 100f;
            save();
        }
    }

    /// <summary>Players off the screen: whether they go first, and bringing people back while you look away.</summary>
    private void DrawView()
    {
        var mode = (int)config.OutOfView;
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("Players out of view", ref mode, "Same as everyone\0Go first\0Only they go\0"))
        {
            config.OutOfView = Configuration.CleanOutOfView((OutOfViewMode)mode);
            save();
        }
        ImGuiComponents.HelpMarker(
            "Out of view: off the screen (behind the camera or to the side) for 2 seconds or more. A quick turn of the camera doesn't count.\n"
            + "Go first: they count as twice as costly, so people mostly vanish while you aren't looking. A far, heavy player on screen can still go first. "
            + "While the graphics card is the limit (GPU 90% or more) it's the same as everyone: hiding someone off the screen saves the card little.\n"
            + "Only they go: nobody vanishes while you look at them. If everyone is on screen, Headroom waits.\n"
            + "Turning the camera never hides anyone or brings anyone back by itself. Only the frame rate and graphics memory decide that; the camera only decides who and when.");

        if (Checkbox("Bring people back while I look away", config.ReturnOutOfView, v => config.ReturnOutOfView = v))
            save();
        ImGuiComponents.HelpMarker(
            "Hidden players come back while they're off the screen, so nobody pops in before your eyes. "
            + "If all of them are on screen, Headroom waits at most the time below, then brings one back anyway.");
        if (!config.ReturnOutOfView)
            return;
        ImGui.Indent();
        var wait = config.ReturnWaitSeconds;
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Wait for that at most", ref wait, 0, Configuration.MaxReturnWait, "%d s"))
        {
            config.ReturnWaitSeconds = Math.Clamp(wait, 0, Configuration.MaxReturnWait);
            save();
        }
        ImGui.Unindent();
    }

    private void DrawNumbers()
    {
        var fps = service.Fps is { } f ? $"{f:0} fps"
            : service.FrameRateNotCounted is { } why ? $"frame rate not counted ({why})"
            : "frame rate: measuring";
        var line = $"{fps}, target {service.Target:0}";
        if (service.Memory is { } m)
            line += $"  ·  graphics memory {m.Usage / 1073741824.0:0.0} of {m.Budget / 1073741824.0:0.0} GB ({100.0 * m.Usage / m.Budget:0}%, limit {config.CurrentLevel.MemoryLimit * 100:0}%)";
        ImGui.TextDisabled(line);

        if (service.PcSample is not { } pc)
            return;
        var parts = new List<string>();
        if (pc.GpuGame is { } gpu)
            parts.Add($"GPU {gpu:0}%");
        if (pc.MainThread is { } main)
            parts.Add($"main thread {main:0}%");
        if (pc.CpuGame is { } cpu)
            parts.Add($"CPU {cpu:0}%");
        parts.Add(pc.GamePrivate is { } held
            ? $"game memory {held / 1073741824.0:0.0} GB, {pc.GameRam / 1073741824.0:0.0} GB of it in RAM"
            : $"game RAM {pc.GameRam / 1073741824.0:0.0} GB");
        if (pc.RamFree is { } free && pc.RamTotal is { } total)
            parts.Add($"PC RAM free {free / 1073741824.0:0.0} of {total / 1073741824.0:0.0} GB");
        if (pc.CommitUsed is { } used && pc.CommitLimit is { } limit && limit > 0)
            parts.Add($"commit {used / 1073741824.0:0} of {limit / 1073741824.0:0} GB");
        if (service.SharedMemory is { } shared)
            parts.Add($"shared GPU memory {shared / 1073741824.0:0.0} GB");
        ImGui.TextDisabled(string.Join("  ·  ", parts));
        ImGuiComponents.HelpMarker(
            "Where the limit is:\n"
            + "GPU near 100%: the graphics card is the limit. Hiding players helps, the more triangles and textures, the more.\n"
            + "Main thread near 100% while the GPU is lower: the CPU's main thread is the limit.\n"
            + "Shared GPU memory growing: the card's own memory is full and it works from system RAM, which stutters.\n"
            + "PC RAM free near 0: Windows moves memory to the page file, which also stutters.\n"
            + "Game memory growing over an evening and not shrinking: something piles up. The log keeps it every second.\n"
            + "Commit near its limit: Windows can't promise programs more memory, and the game or a plugin may crash, however empty the page file is.");
    }

    private void DrawHidden()
    {
        var hidden = service.Hidden.ToDictionary(h => h.Id);
        ImGui.TextUnformatted(hidden.Count == 0 ? "Nobody is hidden." : $"Hidden now: {hidden.Count}");
        if (hidden.Count == 0)
            return;
        ImGuiComponents.HelpMarker(
            "Click a column title to sort by it, again to turn the order around, a third time for the order they were hidden in.");

        var players = service.Players.ToDictionary(p => p.Id);
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit
            | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortTristate;
        var height = Math.Min(hidden.Count + 1, 10) * ImGui.GetFrameHeightWithSpacing() + 4;
        if (!ImGui.BeginTable("##hidden", 6, flags, new Vector2(0, height)))
            return;
        // The user id of each column is what it sorts by. Heaviest first on the first click for the mod columns.
        ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 0, (uint)HiddenSort.Name);
        ImGui.TableSetupColumn("Away", ImGuiTableColumnFlags.None, 0, (uint)HiddenSort.Away);
        ImGui.TableSetupColumn("Textures", ImGuiTableColumnFlags.PreferSortDescending, 0, (uint)HiddenSort.Textures);
        ImGui.TableSetupColumn("Triangles", ImGuiTableColumnFlags.PreferSortDescending, 0, (uint)HiddenSort.Triangles);
        ImGui.TableSetupColumn("Because of", ImGuiTableColumnFlags.None, 0, (uint)HiddenSort.Why);
        ImGui.TableSetupColumn(string.Empty, ImGuiTableColumnFlags.NoSort);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        var (by, descending) = SortOf(ImGui.TableGetSortSpecs());
        var rows = hidden.Values.Select(h =>
        {
            players.TryGetValue(h.Id, out var p);
            var measured = p is { Measured: true };
            return new HiddenRow(h.Id, h.Name, h.Since, h.Why, p?.Distance,
                measured ? p!.Bytes : (long?)null, measured ? p!.Triangles : (long?)null);
        });
        foreach (var row in HiddenOrder.Sort(rows, by, descending))
        {
            var h = hidden[row.Id];
            ImGui.PushID((int)h.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(h.Name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{h.Key}\nHidden since {h.Since.ToLocalTime():HH:mm:ss}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Away is { } away ? $"{away:0} y" : "-");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Textures is { } bytes ? HeadroomService.Mb(bytes) : "-");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Graphics memory their mods would add if they came back (textures nobody visible wears already).");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Triangles is { } triangles ? HeadroomService.Kilo(triangles) : "-");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(h.Why);
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Show"))
                service.ShowPlayer(h.Id, h.Key);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show them and keep them shown until the plugin restarts.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Never hide"))
            {
                service.AddAlwaysShow(h.Key);
                service.ShowPlayer(h.Id, h.Key);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Never hide them again (saved, everywhere).");
            ImGui.SameLine();
            if (ImGui.SmallButton("DJ"))
            {
                service.AddAlwaysShow(h.Key, AlwaysList.DjNote);
                service.ShowPlayer(h.Id, h.Key);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Never hide them again, noted as DJ in the list.");
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The column picked in the table's header, or the order they were hidden in while none is.</summary>
    private static (HiddenSort By, bool Descending) SortOf(ImGuiTableSortSpecsPtr specs)
    {
        if (specs.IsNull || specs.SpecsCount == 0)
            return (HiddenSort.Hidden, false);
        var first = specs.Specs;
        return ((HiddenSort)first.ColumnUserID, first.SortDirection == ImGuiSortDirection.Descending);
    }

    private void DrawKeep()
    {
        ImGui.TextWrapped("Never hidden: you, your target and focus target, your party and players on a mount.");
        var changed = false;
        var friends = config.KeepFriends;
        if (ImGui.Checkbox("Friends", ref friends))
        {
            config.KeepFriends = friends;
            changed = true;
        }
        ImGui.SameLine();
        var fc = config.KeepFreeCompany;
        if (ImGui.Checkbox("My free company", ref fc))
        {
            config.KeepFreeCompany = fc;
            changed = true;
        }
        ImGuiComponents.HelpMarker("Players with the same free company tag as you.");
        ImGui.SameLine();
        var alliance = config.KeepAlliance;
        if (ImGui.Checkbox("Alliance", ref alliance))
        {
            config.KeepAlliance = alliance;
            changed = true;
        }
        changed |= Checkbox("Anyone targeting me", config.KeepTargetingMe, v => config.KeepTargetingMe = v);
        ImGuiComponents.HelpMarker("Someone who has you targeted is usually playing or talking with you.");
        ImGui.SameLine();
        changed |= Checkbox("Anyone playing an instrument", config.KeepPerformers, v => config.KeepPerformers = v);
        ImGuiComponents.HelpMarker("Players in performance mode. A DJ who streams the music doesn't count: right-click them and choose \"Headroom: never hide (DJ)\".");
        changed |= Checkbox("Anyone with the materia icon", config.KeepMateriaIcon, v => config.KeepMateriaIcon = v);
        ImGuiComponents.HelpMarker("The online status \"Looking to Meld Materia\" in front of the name. Many venues have their staff set it.");

        var near = config.NearRadius;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Anyone this close to me", ref near, Configuration.MinNear, Configuration.MaxNear, "%.0f yalms"))
        {
            config.NearRadius = near;
            changed = true;
        }

        var around = config.AroundRadius;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Anyone this close to", ref around, 0f, AroundRule.MaxRadius, around <= 0f ? "off" : "%.0f yalms"))
        {
            config.AroundRadius = Math.Clamp(around, 0f, AroundRule.MaxRadius);
            changed = true;
        }
        ImGuiComponents.HelpMarker(
            "Players standing this close to someone from the groups below stay too, so the people your friends talk to don't vanish. "
            + "Measured only from those groups, never further from the players it keeps. 0: off.\n"
            + "The fuller it is around your friends, the fewer players Headroom can hide. Around 5 yalms is a good start.");
        if (config.AroundRadius > 0f)
        {
            ImGui.Indent();
            // Friends and free company only count while they stay themselves (the checkboxes above).
            ImGui.BeginDisabled(!config.KeepFriends);
            changed |= Checkbox("Friends##around", config.AroundFriends, v => config.AroundFriends = v);
            ImGui.EndDisabled();
            ImGui.SameLine();
            changed |= Checkbox("Party##around", config.AroundParty, v => config.AroundParty = v);
            ImGui.SameLine();
            ImGui.BeginDisabled(!config.KeepFreeCompany);
            changed |= Checkbox("Free company##around", config.AroundFreeCompany, v => config.AroundFreeCompany = v);
            ImGui.EndDisabled();
            ImGuiComponents.HelpMarker("Friends and free company count here only while they stay themselves (ticked above).");
            changed |= Checkbox("Never-hide list##around", config.AroundAlwaysShow, v => config.AroundAlwaysShow = v);
            ImGui.SameLine();
            changed |= Checkbox("My target##around", config.AroundTarget, v => config.AroundTarget = v);
            ImGui.Unindent();
        }
        if (changed)
            save();

        DrawKeptNow();

        ImGui.Spacing();
        ImGui.TextUnformatted(config.AlwaysShow.Count == 0 ? "Never-hide list: empty." : "Never-hide list:");
        ImGuiComponents.HelpMarker(
            "Saved for good and the same everywhere: every venue, every place with its own settings. Only you take someone off.\n"
            + "Ways onto the list: right-click a player (in the world, the chat or the party list) and choose \"Headroom: never hide\" or \"Headroom: never hide (DJ)\", "
            + "even while they're hidden. Or target them and type /headroom keep or /headroom dj, use \"Never hide\" or \"DJ\" next to a hidden player, or type the name below.");
        var target = service.TargetPlayer;
        if (target != null && !service.IsSelf(target) && !service.IsAlwaysShown(HeadroomService.KeyOf(target)))
        {
            if (ImGui.SmallButton($"Add my target: {target.Name.TextValue}"))
                service.AddAlwaysShow(HeadroomService.KeyOf(target));
            ImGui.SameLine();
            if (ImGui.SmallButton("as DJ##target"))
                service.AddAlwaysShow(HeadroomService.KeyOf(target), AlwaysList.DjNote);
        }
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        var enter = ImGui.InputTextWithHint("##newEntry", "Name or Name@World", ref newEntry, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.SmallButton("Add") || enter) && service.AddAlwaysShow(newEntry))
            newEntry = string.Empty;
        ImGui.SameLine();
        if (ImGui.SmallButton("Add as DJ") && service.AddAlwaysShow(newEntry, AlwaysList.DjNote))
            newEntry = string.Empty;
        ImGuiComponents.HelpMarker("Without a world the name counts on every world. Handy when you know the DJs' names from the venue's ad.");
        string? remove = null;
        foreach (var key in config.AlwaysShow)
        {
            ImGui.PushID(key);
            if (ImGui.SmallButton("Remove"))
                remove = key;
            ImGui.SameLine();
            ImGui.TextUnformatted(key);
            ImGui.SameLine();
            var note = service.NoteOf(key) ?? string.Empty;
            ImGui.SetNextItemWidth(90 * ImGuiHelpers.GlobalScale);
            if (ImGui.InputTextWithHint("##note", "note", ref note, AlwaysList.NoteLength))
                service.SetNote(key, note, done: false);
            if (ImGui.IsItemDeactivatedAfterEdit())
                service.SetNote(key, note, done: true);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Why they're on the list, like DJ. Only for you.");
            ImGui.PopID();
        }
        if (remove != null)
            service.RemoveAlwaysShow(remove);

        if (service.ShownByYou.Count == 0)
            return;
        ImGui.Spacing();
        ImGui.TextUnformatted("Shown by you until the plugin restarts:");
        string? forget = null;
        foreach (var key in service.ShownByYou)
        {
            ImGui.PushID("shown" + key);
            if (ImGui.SmallButton("Let it hide them"))
                forget = key;
            ImGui.SameLine();
            ImGui.TextUnformatted(key);
            ImGui.PopID();
        }
        if (forget != null)
            service.ForgetShown(forget);
    }

    private static bool Checkbox(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value))
            return false;
        set(value);
        return true;
    }

    /// <summary>"Staying right now: 4 near you, 2 on your friend list", to see what each rule keeps.</summary>
    private void DrawKeptNow()
    {
        var kept = service.Players.Where(p => p.Keep != Keep.None).GroupBy(p => p.Keep).OrderByDescending(g => g.Count()).ToList();
        ImGui.TextDisabled(kept.Count == 0
            ? "Staying right now because of these rules: nobody."
            : "Staying right now: " + string.Join(", ", kept.Select(g => $"{g.Count()} {KeepText.Of(g.Key)}")));
    }

    private void DrawDetails()
    {
        var now = DateTime.UtcNow;
        ImGui.TextUnformatted($"Best frame rate since the game started: {service.BestFps:0} fps");
        if (service.Memory == null)
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"Graphics memory: not measured. {service.MemoryProblem}");
        ImGui.TextUnformatted(service.PenumbraAnswers
            ? $"Penumbra: answers. Mods measured for {service.MeasuredCount} players."
            : "Penumbra: doesn't answer. Players are ranked by distance only.");
        if (service.PenumbraAnswers && service.SlowAnswerCount > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"Slow for {service.SlowAnswerCount}");
            ImGuiComponents.HelpMarker("Penumbra answers on the game's main thread, so a slow answer is a long frame. These players are asked again when their mods change, otherwise every 10 minutes instead of every minute.");
        }
        ImGui.TextUnformatted(service.PerPlayerMs is { } perPlayer
            ? $"Each player drawn costs about {perPlayer:0.00} ms a frame here (from {service.CostMinutes} min)."
            : "What a player costs here: not clear yet.");
        ImGuiComponents.HelpMarker(
            "Learned over your stay in this place: the time a frame takes against how many players are drawn.\n"
            + "In a big crowd one far player brings less than the frame rate wobbles, so a few hides alone can look like no help. "
            + "When this is clear, it decides whether hiding still helps, and who stays hidden when it stops.");
        if (now < service.FrameRateIgnoredUntil)
            ImGui.TextWrapped($"Hiding more people didn't lift the frame rate, so nobody else is hidden for it until {service.FrameRateIgnoredUntil.ToLocalTime():HH:mm}.");
        if (now < service.MemoryIgnoredUntil)
        {
            var why = service.MemoryStuck ? "Graphics memory stayed high with nobody left to hide" : "Hiding didn't free graphics memory";
            ImGui.TextWrapped($"{why}, so nobody else is hidden for it until {service.MemoryIgnoredUntil.ToLocalTime():HH:mm}.");
        }
        ImGui.TextUnformatted($"Wait before bringing people back: {service.CalmWait.TotalSeconds:0} s");
        ImGuiComponents.HelpMarker("Grows when it had to hide someone right after bringing someone back, so it doesn't flip back and forth.");
        if (service.GpuProblem != null)
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"GPU use: not measured. {service.GpuProblem}");

        ImGui.Spacing();
        var log = service.SessionLog;
        ImGui.TextUnformatted(config.WriteLog
            ? $"Detailed log: on. Today {log.TodaySize / 1048576.0:0.0} MB, all days {log.TotalSize / 1048576.0:0.0} MB."
            : "Detailed log: off (Options).");
        ImGui.SameLine();
        if (ImGui.SmallButton("Open folder"))
        {
            Directory.CreateDirectory(log.Folder);
            Dalamud.Utility.Util.OpenLink(log.Folder);
        }
        ImGuiComponents.HelpMarker($"One file per day: {Path.GetFileName(log.TodayFile)}. Players are P1, P2 and so on, never names, so you can send the file. Nothing is deleted.");
        if (log.Problem != null)
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"The log couldn't be written: {log.Problem}");
        if (config.WriteLog && config.LogPluginTimes)
            DrawXlStats();

        ImGui.Spacing();
        ImGui.TextUnformatted("Recent, newest first:");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy"))
            ImGui.SetClipboardText(string.Join("\n", service.Recent.Select(r => $"{r.When:HH:mm:ss}  {r.Text}")));
        ImGuiComponents.HelpMarker("Each hide is followed a few seconds later by what it did to the frame rate or graphics memory. Copy puts the list on the clipboard, to paste it somewhere.");
        if (service.Recent.Count == 0)
            ImGui.TextDisabled("Nothing yet.");
        foreach (var (when, text) in service.Recent)
            ImGui.TextWrapped($"{when:HH:mm:ss}  {text}");
    }

    private void DrawXlStats()
    {
        // Made on the next tick after the option is switched on.
        if (service.XlStats is not { } xl)
            return;
        var parts = new List<string>();
        if (xl.FrameworkOn)
            parts.Add("framework");
        if (xl.DrawOn)
            parts.Add("draw");
        if (parts.Count > 0)
            ImGui.TextUnformatted($"/xlstats times ({string.Join(" and ", parts)}): in the log every minute.");
        else
            ImGui.TextDisabled("/xlstats times: tick tracking in /xlstats to log them.");
        ImGuiComponents.HelpMarker(
            "In /xlstats, \"Framework times\" and \"Draw times\" each have a tracking box. While one is ticked, Headroom writes a line a minute: "
            + "how many ms of each frame every plugin takes, most expensive first. Headroom only reads these numbers, it never ticks the boxes itself.");
        if (xl.FrameworkProblem != null)
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"Framework times can't be read: {xl.FrameworkProblem}");
        if (xl.DrawProblem != null)
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"Draw times can't be read: {xl.DrawProblem}");
    }

    private void DrawOptions()
    {
        var writeLog = config.WriteLog;
        if (ImGui.Checkbox("Write a detailed log", ref writeLog))
        {
            config.WriteLog = writeLog;
            save();
        }
        ImGuiComponents.HelpMarker(
            "Every second: frame rate, graphics memory, GPU, CPU and RAM. Plus every hide, return and what it did. "
            + "About 1.5 MB per hour of play. One file per day, players as P1, P2 and so on. Old files are never deleted: remove them yourself under Details, Open folder.");
        if (config.WriteLog)
        {
            ImGui.Indent();
            if (Checkbox("Also plugin times from /xlstats", config.LogPluginTimes, v => config.LogPluginTimes = v))
                save();
            ImGuiComponents.HelpMarker(
                "Tick tracking in /xlstats too. Then a line a minute: how many ms of each frame every plugin takes. "
                + "Those lines name your plugins, so look before you post a log publicly.");
            ImGui.Unindent();
        }
        if (Checkbox("\"Headroom: never hide\" in the right-click menu", config.ContextMenu, v => config.ContextMenu = v))
            save();
        ImGuiComponents.HelpMarker(
            "Right-click a player in the world, the chat or the party list to put them on the never-hide list (also as DJ) or take them off.\n"
            + "In Chat 2 the entries are under \"Integrations\" and name the player: the one you right-clicked, or else whoever wrote the message.");

        if (Checkbox("Show the count in the server info bar", config.InServerInfoBar, v => config.InServerInfoBar = v))
            save();
        ImGuiComponents.HelpMarker("\"Hidden: 3\" while players are hidden, \"Headroom: off\" while it's off, so you can switch it on again from there.");
        if (config.InServerInfoBar)
        {
            ImGui.Indent();
            if (Checkbox("Also while nobody is hidden", config.ServerInfoAlways, v => config.ServerInfoAlways = v))
                save();
            ImGuiComponents.HelpMarker("Shows \"Hidden: 0\" too, so the switch is always there.");
            ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
            var toggles = config.ServerInfoLeftClickToggles ? 1 : 0;
            if (ImGui.Combo("Left click", ref toggles, "Opens this window\0Switches Headroom on or off\0"))
            {
                config.ServerInfoLeftClickToggles = toggles == 1;
                save();
            }
            ImGuiComponents.HelpMarker("Right click does the other one.");
            ImGui.Unindent();
        }
        var names = config.HideNames;
        if (ImGui.Checkbox("Hide their names too (not tested in game yet)", ref names))
        {
            config.HideNames = names;
            save();
        }
        ImGuiComponents.HelpMarker("Off: only the model goes, like during a Penumbra redraw. Whether the game still shows the name then is still to be tried.\nOn: sets one more flag to hide the name as well. Applies to players hidden from now on.");

        ImGui.Spacing();
        if (ImGui.SmallButton("Show the first steps again"))
        {
            config.ShowFirstSteps = true;
            save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The short setup from the first start: strength, who always stays, the never-hide list and the server info bar.");
    }
}
