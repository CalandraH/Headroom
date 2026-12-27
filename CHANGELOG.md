# Changelog

## 0.7.0 - No more giving up on everyone at once

- When only the last few people hidden bring nothing, the others stay hidden now. Until now everyone came back (except with Frame rate first), and in a full venue the frame rate could fall a lot, just because it was a little under the target and the last four hides didn't help.
  - For that it has to be clear what a player costs in this place (after 5 minutes or more, see "Details"), and the others must be worth at least 1.7 fps together (3.4 with People first).
  - "Recent" says how many stay hidden and about how many fps it would be without that.
  - After three times in a row, everyone comes back once, to see whether hiding still helps.
- If the frame rate clearly falls while people come back (by 3.4 fps, with at least 5 of them back), Headroom stops there: the rest stay hidden, and hiding goes on when needed.
- Where players clearly cost frame rate, the pause after giving up is always 9 minutes instead of up to 63, and it ends early after a group pose or "Show everyone".
- A frame rate limit below 8 fps (while you're away) no longer distorts what a player costs.
- In a simulation on 26 busy stays from logs, Balanced stays about 0.8 fps short of what hiding could reach (0.6.0: 1.9), and the fullest places gain 3 to 6 fps. Not measured in game yet.
- The price: more people are hidden, and in full places more of them come and go. Where hiding does nothing at all, about 6 are hidden for nothing instead of 4; where it stops helping halfway through the evening, about 10 instead of 5.

## 0.6.0 - Priority: people or frame rate

- New setting "Priority", right below "Strength": what matters more to you when hiding people barely helps. A place with its own settings has its own priority too.
  - People first gives up sooner, and people come back with less room (4 fps above the target). Some may come and go more often.
  - Balanced is the new default, also for existing settings.
  - Frame rate first works like 0.5.0.
- When hiding brings too little, everyone hidden for the frame rate comes back now. In 0.5.0, whoever seemed to help stayed hidden, but a swinging frame rate alone looks like help in 1 case of 5, so many people were gone for nothing.
- A frame rate that hovers around the target no longer starts the count over each time: it has to hold the target for 30 s now (6 s before).
- All hides are judged together sooner: after twice as many instead of three times.
- The price: where hiding does help, Balanced is usually about 1 fps or less below 0.5.0 in simulations, and 2 to 3.5 fps at very low frame rates or while you walk through a crowd.

## 0.5.0 - Fairer checks, cross-world parties

- Old misses expire: once the frame rate has held the target for 6 s, earlier hides that brought little no longer count towards giving up.
- Low frame rates get more tries: below about 28 fps, 5 to 12 hides are judged together instead of always 4, since a single player makes less of a difference there.
- After three times as many hides, all of them are judged together, so hiding that does nothing ends even when the frame rate swings a lot.
- Players who are shown again as you walk past them no longer distort the check: the short dip while they load in isn't taken for a loss, nor its end for a gain.
- Members of a cross-world party count as your party and are never hidden.
- Players hidden for graphics memory without freeing any come back once the frame rate has some room. The next time others go first.
- While graphics memory doesn't count, nobody returns into a full graphics card any more, unless they bring hardly any textures of their own. The window says that it's full instead of "Headroom to spare" or "All fine".

## 0.4.9 - Mild by default, first steps

- New installs start on Mild: Headroom steps in only under 30 fps or with graphics memory 96 % full. Saved settings stay as they are.
- First steps: after a new install the window shows four short steps first: strength, who always stays, how to keep someone from ever being hidden, and the server info bar. A chat line says once that Headroom is on and that `/headroom` sets it up. "Options > Show the first steps again" brings them back.

## 0.4.8 - First public release

- Click a column title in the list of hidden players to sort by it (name, distance, textures, triangles or reason), again to turn the order around, a third time for the order they were hidden in. Textures and triangles start with the heaviest. Unknown values ("-") always stay at the bottom.
- Chat 2: "never hide", "never hide (DJ)" and "may hide again" are in Chat 2's right-click menu too, under "Integrations", with the player's name in the entry (the name you clicked, or else whoever wrote the message).
- New wording for the status lines and reasons. The level setting is called "Strength", with the levels Mild, Medium and Strong; their memory limits (96, 93 and 86 %) come from how fast graphics memory grew in the logs.
- Timings and thresholds measured from logs of twelve evenings:
  - At most one hide every 6 s for the frame rate (a hide takes that long to show in it), checked before the next one; every 2 s for graphics memory, which drops at once.
  - A hide helps when the frame rate rises by 1.7 fps; four in a row that each bring less must bring that together. A memory hide helps when it frees 8 MB.
  - After giving up, the frame rate or memory doesn't count for 9 minutes, then 18, 36, at most 63.
  - The first wait before a return is 6 s, growing to at most 96 s when people come and go again.
- Bringing people back needs a fixed 6 fps above the target now, or 2 fps under your best at a frame rate cap. Frame rate swings measured over many evenings were the same in fps at targets 30 and 45, so a fixed distance fits better than a share.

## 0.4.7 - Log off by default

- The detailed log is off for new installs. Switch it on under Options when you want to look into an evening or report a problem.
- Plugin times from `/xlstats` have their own option ("Also plugin times from /xlstats", off). While it's off, Headroom doesn't look into Dalamud's internals at all. Those log lines name your plugins.

## 0.4.6 - Big parties

- Players at the edge of your "close to me" range (up to 10 yalms beyond it) are hidden last, and anyone there who came back in the last 2 minutes stays. Fewer people vanish and reappear as they walk around you.
- Headroom learns what each drawn player costs in frame time at a place. When three hides together look like too little but that cost says they should help, it carries on instead of giving up (at most twice in a row).
- Penumbra isn't asked in the first 15 s at a place, and players whose answer was slow are asked again only after a redraw or 10 minutes. Penumbra answers on the main thread, so this saves long frames.
- When Windows reports 0 % GPU use for every program (after a graphics driver problem), the window says "GPU use: not measured" instead of counting it as a value.

## 0.4.5 - Bringing people back in busy cities

- A short dip above the target only holds up the next return instead of starting the wait over. The window counts the wait down: "Room again: waiting 7 s before bringing someone back."
- For 5 s after a return nobody is hidden for frame rate: the returning model loads, and the frame rate drops for a moment.
- The wait before returns no longer grows when new people arrived since the return.

## 0.4.4 - Giving up keeps the hides that helped

- When hiding doesn't lift the frame rate, only the players whose hiding didn't help come back; the others stay hidden until there is room.
- The frame rate also counts while another window is in front, as long as the game doesn't limit itself there. Not while minimized or AFK with a lowered frame rate.
- The best frame rate survives a plugin update or reload.
- Headroom prepares its code on a separate thread at start, so the first frames don't stutter.

## 0.4.3 - Venue staff stay

- New under "Who always stays": "Anyone with the materia icon" (on by default). Many venues ask their staff to wear the "Looking to Meld Materia" status.
- Fixed: after giving up for a few minutes, the window said all was fine even at a low frame rate.

## 0.4.2 - Plugin times from /xlstats

- While `/xlstats` tracking is on, the log gets a line per minute with the time each plugin takes per frame.
- Fixed: changing settings on the title screen changed the settings of the last saved place.
- Fixed: "Remove" in the never-hide list kept a player visible until restart.

## 0.4.1 - Marking a DJ

- Right-click a player: "Headroom: never hide" or "Headroom: never hide (DJ)". `/headroom dj` does the same for your target.
- The "Always show" list is now "Never hide", with a short note per entry.

## 0.4.0 - Out of view, settings per place, this session

- "Players out of view": players off screen go first, or only they go.
- "Bring people back while I look away": returns happen preferably while the player is off screen.
- Own settings per house or zone, applied when you arrive.
- "This session": a summary of the evening per place.

## 0.3.0 - DJ and friends stay

- Right-click menu, `/headroom keep` and typed names for the list of players who are never hidden.
- "Anyone this close to": players near your friends, party, free company, list or target stay too.
- Anyone targeting you and anyone playing an instrument stays.
- The server info bar entry opens the window or switches Headroom on and off.

## 0.2.0 - Calmer returns

- Returns need room over the last 10 seconds too, and come at most one every 10 s.
- Graphics memory counts only while the game is in front and after 15 s over the limit.

## 0.1.0 - First version

- Hides far players with heavy mods when the frame rate drops or graphics memory fills up, and brings them back when there is room.
- Three levels and Custom; "Hide at most".
- Costs from Penumbra: textures (shared ones count once) and model triangles.
- A detailed log per day, other players only as P1, P2 and so on.
