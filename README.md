# Headroom

A Dalamud plugin for FINAL FANTASY XIV. When your frame rate drops or your graphics memory fills up, Headroom hides the players who cost the most and stand furthest away, one at a time. Once there is room again, it brings them back one by one. It only changes what your own game draws: nobody else sees a difference.

Made for crowded places full of modded players: venues, parties, Limsa.

## Install

1. In game, open `/xlsettings` > Experimental. Under Custom Plugin Repositories, paste
   `https://raw.githubusercontent.com/CalandraH/DalamudPlugins/main/repo.json`
   into the empty field, click +, make sure it is enabled, then Save and Close. That list has all my plugins.
2. Open `/xlplugins`, search for Headroom and install it.
3. `/headroom` opens the window. The first time, it shows four short steps: strength, who always stays, people who must never vanish and the server info bar. Headroom is already on, on Mild.

Penumbra is optional. With it, Headroom knows what each player's mods cost (texture memory and triangles). Without it, everyone costs the same and distance decides.

## Commands

| Command | What it does |
|---|---|
| `/headroom` | Opens the window |
| `/headroom on`, `/headroom off` | Switches hiding on or off |
| `/headroom show` | Shows everyone for 2 minutes |
| `/headroom keep` | Puts your target on the never-hide list, or takes them off it |
| `/headroom dj` | Puts your target on the never-hide list with the note "DJ" |

You can also right-click a player (in the world, the chat or the party list) and choose "Headroom: never hide" or "Headroom: never hide (DJ)". This works while they are hidden, too: they come back at once. In Chat 2 the same entries are under "Integrations" in its right-click menu, with the player's name in them.

## How it decides

Once a second, Headroom compares your frame rate and graphics memory with the level you picked.

| Level | Keeps the frame rate above | Keeps graphics memory under |
|---|---|---|
| Mild (default) | 30 fps | 96 % |
| Medium | 45 fps | 93 % |
| Strong | 60 fps | 86 % |
| Custom | 20 to 240 fps | 50 to 98 % |

**Priority** says what matters more to you when hiding barely helps:

- **People first** gives up soon, and people come back with less room (4 fps above the target). You see more people, but some may come and go more often.
- **Balanced** (default) hides as long as it clearly helps. If it doesn't, people come back, except those who clearly cost frame rate together.
- **Frame rate first** keeps trying longest. After giving up, whoever seemed to help stays hidden, so more people may be gone for little.

The frame rate target is at most 90 % of the best frame rate since the game started, so with a 60 fps cap, Strong aims for 54. The memory limits leave room for what graphics memory can grow by before Headroom reacts: measured with memory already 75 % full, within 20 s it grew by at most 4 % of the budget 9 times in 10, 7 % 19 times in 20 and 14 % 99 times in 100.

- **Hiding** starts when the frame rate is below the target, or graphics memory has been over the limit for at least 15 s. At most one player every 6 s for the frame rate (that is how long a hide takes to show in it) or every 2 s for memory.
- **Who goes first:** cost times distance. Cost is the triangles of a player's mods when the frame rate is low, and the texture memory only they use when memory is full (a texture two players share frees nothing). Players at the edge of your "close to me" range go last.
- **Out of view first:** players who have been off screen for 2 s count as more expensive, so people mostly vanish while you aren't looking. "Only they go" never hides anyone in front of you.
- **Checking itself:** every hide is checked before the next one: it helped if the frame rate rose by 1.7 fps (or memory dropped). If four in a row bring less, even together, Headroom stops hiding for the frame rate for 9 minutes (then 18, 36, at most 63) and everyone hidden for it comes back. Below about 28 fps it takes up to twelve in a row, since one player shows less there. After twice as many hides it judges all of them together, whatever each did alone. It never gives up while the target is reached, and 30 s at the target end such a row. For memory, two hides in a row that free nothing do the same. If the frame rate drops for another reason (you turn the camera into the crowd, people arrive), that isn't held against the hide, and the row starts over.
- **When it gives up**, two things keep people hidden. After 5 minutes or more in a place, Headroom often knows what a player costs there: if those hidden before are worth at least 1.7 fps together (3.4 with People first), only the last few come back. After three times in a row everyone comes back once, to see whether hiding still helps. And if the frame rate falls by 3.4 fps while people come back, with at least 5 of them back, the rest stay hidden and hiding goes on when needed. Where a player clearly costs frame rate, the pause is always 9 minutes.
- **Bringing people back** needs a clear margin: 6 fps above the target (or within 2 fps of your best, at a frame rate cap), both over the last 3 and the last 10 seconds, and enough free graphics memory for their textures. Then one player every 10 s, preferably while they're off screen, so nobody pops in before your eyes. If it has to hide again right after a return, the wait before the next one doubles (from 6 s up to about 1.5 minutes).
- **Pauses:** everyone is shown during group pose, duties, PvP, cutscenes and for 2 minutes after "Show everyone". After a zone, ward or instance change it waits 15 s until everyone has loaded.
- **Frame rate in the background** counts as long as the game doesn't limit itself there. Graphics memory only hides players while the game is in front, since Windows gives a game in the background less memory.

"Hide at most" limits how many players can be hidden at once (0: no limit).

## Who always stays

You, your target, focus target and soft target, your party and anyone on a mount are never hidden. Under "Who always stays" you pick who else stays:

- friends, your free company, your alliance,
- anyone targeting you, anyone playing an instrument,
- anyone with the materia icon ("Looking to Meld Materia"; many venues ask their staff to wear it),
- anyone closer to you than a distance you pick (0 to 30 yalms, default 10),
- anyone close to your friends, party, free company, never-hide list or target (0 to 20 yalms, off by default),
- the never-hide list: saved for good and the same everywhere. Each entry can have a short note, like "DJ" or "Host". A name without a world counts on every world, handy when you know the DJ line-up from a venue's ad.

Headroom only hides players the game is drawing anyway. If the game's own "Character and Object Quantity" (System Configuration > Other Settings > Display Limits) is set low, the game itself may leave out your friends or the DJ. Best keep it high and let Headroom decide.

## Settings per place

"Own settings for this place" at the top of the window gives the current house or zone its own settings: on or off, level, priority, "Hide at most", "Players out of view" and both distances. They apply on their own when you arrive. Everywhere else your other settings apply. For example: your venue on Mild, Limsa on Strong, home off.

## This session

"This session" sums up the evening per place: time, average frame rate, how often it was below the target, players around you and how many were hidden. "Copy" puts it on the clipboard.

## The log

"Write a detailed log" (under Options, off by default) writes one file a day to `%APPDATA%\XIVLauncher\pluginConfigs\Headroom\logs` ("Details > Open folder"). It has one JSON line per event: frame rate, graphics memory, GPU use, main thread, CPU and RAM once a second, every hide and return with what it brought. Other players appear only as P1, P2 and so on, never by name, and no house addresses, so the file can be shared. It is about 1.5 MB per hour of play and is never deleted by Headroom, and nothing is ever sent anywhere.

With "Also plugin times from /xlstats" (off by default) and tracking ticked in `/xlstats`, Headroom also logs the time each plugin takes per frame, once a minute. It only reads those values and never switches the tracking on itself. These lines name your plugins, so look before you post such a log publicly.

## Problems and ideas

Please open an [issue](https://github.com/CalandraH/Headroom/issues). Helpful to include: what happened, where (a venue, a city), your Headroom version, and the log file of that evening (switch on "Write a detailed log" under Options first; "Details > Open folder" shows the files). Pull requests are welcome.

Not tried in game yet: "Hide their names too" (off by default), and players synced through PlayerSync or Lightless.

## Where the game interfaces come from

- **Hiding:** the same way Penumbra redraws a character. Only the model flag in `GameObject.RenderFlags` is set and cleared later; the game unloads and rebuilds the model itself. A mount or fashion accessory in the next slot goes with it. Headroom only clears the bits it set itself, and only after checking the object at that index is still the same player.
- **Frame rate, window focus, mounts, instruments, housing:** FFXIVClientStructs (`Framework.FrameRate`, `Character.Mode`, `HousingManager`).
- **Mod files:** Penumbra's IPC `Penumbra.GetGameObjectResourcePaths.V5` and the `Penumbra.GameObjectRedrawn` event. Triangles are read from the first 64 bytes of each `.mdl` file (header layout from Lumina).
- **Graphics memory:** DXGI `QueryVideoMemoryInfo` on the adapter Dalamud draws with, through the TerraFX bindings Dalamud ships.
- **GPU use:** the Windows performance counters `\GPU Engine(*engtype_3D)\Utilization Percentage`, as in Task Manager.
- **In view or not:** Dalamud's `IGameGui.WorldToScreen` for feet, middle and head.
- **Chat 2:** its IPC for menu integrations (`ChatTwo.Register`, `ChatTwo.Invoke`, `ChatTwo.Available`, `ChatTwo.Unregister`).
- **Plugin times:** the values behind Dalamud's `/xlstats` window. Dalamud has no public interface for them, so an update may rename them; Headroom then simply stops logging them.

## Building

Needs the .NET 10 SDK and Dalamud's development files (installed with XIVLauncher, or point `DALAMUD_HOME` at them).

```
dotnet build src/Headroom/Headroom.csproj -c Release
dotnet test -c Release
```

The tests cover the decisions in `src/Headroom/Core` and the settings clean-up. They run outside the game.

## License

[AGPL-3.0](LICENSE)
