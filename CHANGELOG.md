# Changelog

## Unreleased

### Added
- **Four new hats, two back items and two stick items:** Top Hat, Trader's Hat, Umbrella Hat, Propeller Hat, Shark Fin, Wet Floor Sign, Donuts and Fairy Lights. The propeller spins, and the fairy lights glow.
- **Community survey:** while the PuckStats community survey is open, a small card beside the main menu asks if you want to take it. It shows at most three times, three days apart, and No Thanks turns it off for that survey.

## 2.7.2

### Fixed
- **Steam login no longer fails with TRL enabled.** The game could pick up the Steam ticket TRL asks for at startup and try to log in with it, which failed and left the game retrying forever. TRL now keeps its ticket away from the game's login, and only uses the ticket it asked for itself.

## 2.7.1

### Fixed
- **No more caution icon on resource packs in the Mods menu.** The game marked every resource pack as out of date because packs don't ship a game-version folder. Code mods still show the icon when they really are out of date.

## 2.7.0

### Changed
- **Updated for Puck b1692.**
- **Tape reskins work differently, and old tape packs no longer load.** The game now winds stick tape around the stick instead of using a modelled tape. A tape reskin is now one square image printed along the tape, using the new `tape` type, and any tape reskin can go on any blade or shaft. The old per-part tape types (`tape_attacker_blade` and the rest) are skipped, and pack makers need to remake those tapes with the new template.
- **TRL tapes need a tape from the game.** Own at least one tape in Puck to use TRL tapes. TRL keeps the game's tape shape and changes only the print or colour.
- **The vanilla Appearance menu shows your synced vanilla look.** While it's open, TRL customizations are hidden so you can see what other players see. They come back when you leave.

### Added
- **Enable Speakers** (Arena): hides the speaker models hanging in the hangar. The music still plays.
- **Enable Holiday Lights** (Arena): hides the string lights. The holiday snow and sky are hidden along with the hangar.

## 2.6.3

### Added
- **Player flags next to names.** The flag each player picked for their helmet now shows to the left of their name on the TAB scoreboard and in chat. Turn it off with "Show player flags next to names" under Scoreboard.
- **Search in the settings menu.** Type in the box above the page list to find any setting. Matching settings show up right there and can be changed without leaving the search; click a page name to jump to it.
- **Move the vote popups.** Vote kicks and other votes now sit just under the chat box by default, even when you've made the chat taller (before, a tall chat covered them). Turn off "Place votes below chat" under Chat to put them anywhere with the X/Y sliders.

### Changed
- **Settings sharing now includes your arena and effect choices.** With "Share Settings Analytics" on (under Privacy), the snapshot sent once per launch now also includes things like whether banners, crowd, glass and hangar are shown, skybox and puck trail values, and tape modes. Team names are never sent. Turn the toggle off to stop sharing and delete what was sent.

## 2.6.2

### Added
- **Option to color whole scoreboard rows by team.** The game now marks each player's team with a thin stripe on the left of their row. Turn on "Team color fills the whole player row" under Scoreboard to get the old full-row colors back. It works with or without custom team colors.

### Fixed
- **Custom team colors on the scoreboard match the game's new look.** They now color the team stripe instead of filling the whole row.
- **Reskin packs installed in a different Steam library now load.** Packs were only looked for next to the game, so on some setups subscribed packs never showed up. TRL now asks Steam where each item is installed.
- **Transparent stick and tape textures are see-through again.** Since the game's Unity upgrade, the clear parts of a stick or tape texture showed as black.
- **Custom ice is no longer washed out.** The game now lays a faint white film over the ice; it is removed while a custom ice texture is selected.
- **The pause menu shows the server's real frame rate.** It used to say "Tick Rate: 100 Hz" on every server. It now shows the rate the server is actually set to run at.
- **Opening the Mods menu no longer freezes the game.** The first open each session could hang for several seconds with a lot of mods installed. Mod sizes and the outdated-mod check now load in the background and fill in a moment after the menu appears.
- **No more doubled jersey numbers in chat next to a match star.** With "Prefix player names with jersey number" on, a star player's chat line on Toaster's Rink showed their number twice.

## 2.6.1

### Fixed
- **Custom ice no longer has the stock rink lines drawn over it.** Since the b1572 update the lines are a separate layer on top of the ice; it is now hidden while a custom ice texture is selected.

## 2.6.0

### Added
- **Santa Hat and Santa Beard.** Play on Toaster's Rink in December (or on January 1) to unlock both for good. You get a message in game when they unlock.

### Changed
- **Works with the latest Puck update (b1572).**
- **A game update no longer disables the whole mod.** If an update breaks one feature, only that feature turns off.

### Fixed
- **Team colors on the scoreboard and in match history** work again.
- **Emotes show as images again** after the game's Unity upgrade.

## 2.5.3

### Fixed
- **Server emotes no longer disappear after switching servers.** Joining a new server straight from the server browser while still connected could drop that server's emote set, so its emotes showed as `:name:` unless they were also in the sender's own set.
- **Emotes of players who join after you load right away.** Their set is now fetched when they join, so their first emote shows as an image instead of text.

## 2.5.2

### Added
- **Emotes in quick chat.** With Quick Chat Plus you can bind your own emotes to quick chat slots, and the menu shows them as images.
- **Manage emotes from settings.** Chat > Emotes has a button that opens your emotes on puckstats.io.

## 2.5.1

### Fixed
- **Chat no longer keeps eating your typing after you send.** Picking an emote from autocomplete with Enter and then sending could leave the hidden chat box still taking keys, so you'd skate and type at the same time, and Enter would send it.

### Changed
- **Emotes stay up to date.** A player's emotes are fetched again whenever they join, so changes made on puckstats.io show up after a rejoin.
- **Emotes load faster and more smoothly.** Images download several at a time and are decoded across frames, so joining a busy server no longer stutters. Other players' emotes load the first time they're used in chat; that first message shows the `:name:` for a moment before the image appears.

## 2.5.0

### Added
- **Emotes in chat.** Type `:name:` to show an emote, animated ones included. Everyone with the mod sees it.
- **Your own emotes.** Upload them on puckstats.io/emotes, or import 7TV and Discord links. Once staff approve them, they work on any server that allows personal emotes.
- **Server emotes.** Servers run by a puckstats community get that community's emote set.
- **Autocomplete.** Type `:` and two letters to see matching emotes. Arrow keys pick, Tab or Enter fills it in.
- **Emote picker.** The button next to the chat box lists server and personal emotes.
- **Hover preview.** Hover an emote to see it bigger, with its name.
- **Copying keeps emotes.** A copied chat line pastes its emotes as `:name:`.
- **Settings.** Under Chat in the Tweaks settings: turn emotes off, choose what happens to emote codes when they're off, or pause animated emotes in faded chat lines.

## 2.4.8

### Added
- **Official community servers show the community's logo.** In the server browser, a server that a community has registered on puckstats.io gets that community's logo in front of its name, and hovering it says "Official ... server". Anyone can name a server after a league, but only the league can put its servers on the list, so the logo is how you tell the real ones from lookalikes. Servers a community spins up for a match show their logo on your next refresh. Can be turned off under Server Browser in the QoL settings.

## 2.4.7

### Added
- **A second hat slot.** Reach level 15 and the Appearance tab gets a "Hat 2" row, so you can wear two of your unlocked items at once — a hat with the Backup Stick on your back, say, or one on your head and one on your stick. Any item can go in either slot, just not the same item in both. Until then the row shows the level it unlocks at. Other players see both of your hats in matches, replays and the locker-room party lineup. Players on older versions still see your first one.

### Changed
- **The Players editor opens on the cell you're actually using.** In a match it starts on your current team and role, instead of always the same one.
- **Stick and tape changes show up straight away.** Changing your stick, tape color, tape texture or tape mode now updates players already on the ice, instead of waiting for the next respawn.

### Fixed
- **Hats are more likely to load on a bad install, and say why when they don't.** If the hats file can't be opened normally, the mod now tries a second way of loading it, which gets past file locks and antivirus interference. If that fails too, the log names the file and its size and suggests resubscribing to re-download it, instead of a bare "failed to load".

## 2.4.6

### Fixed
- **Joining a server no longer freezes the game while it happens.** Every time a
  scene loaded, the mod re-applied everything it skins — ice, boards, glass, net,
  jerseys, sticks, pucks, pads, helmets, skybox, minimap — in one unbroken block,
  and nothing else in the game could run until it finished. That work now spreads
  itself across frames, the same way the mod already handles its startup load, so
  the game keeps running while it happens. This matters most when joining a
  server, because the rink loads while the connection is still being set up: a
  long enough freeze there and the connection times out, which the game reports
  as the server being unreachable. It also showed up as local offline practice
  taking seconds to start.
- **A skinning error can no longer drop you from a server.** When a player spawns,
  the game asks the mod to dress them. That happens partway through joining, at a
  point where the game does not expect anything to go wrong, so a single failure —
  a player missing a body part the mod expected, for instance — would abandon the
  rest of the join. The client would sit there until the server gave up on it, and
  the game would blame the network. Those steps are now contained: a failure skins
  one player wrong and is written to the log, instead of ending the session.
- **One failing skin step no longer silently cancels the rest.** The apply pass
  ran as a single sequence, so anything that went wrong partway through quietly
  abandoned every step after it — a bad jersey could cost you your skybox and
  minimap with nothing to indicate why. Each step is now isolated and logs its own
  failure by name.
- **A mod loading after this one no longer loses its scene setup** if this mod hits
  an error on a scene change. Unity stops notifying the remaining mods once one of
  them fails, and this mod was not catching its own failures.

### Changed
- The arena now finishes skinning over the first few frames after a scene loads
  rather than all at once before the first frame draws. Reskins may be very
  briefly visible arriving.

## 2.4.5

Compatibility release for the game's B1235 update.

### Fixed
- **The "START MATCHMAKING" button no longer sits on top of the game.** After the
  game's update it appeared over the locker room and the ice and stayed there for
  the rest of the session, with no way to dismiss it. The game moved that button
  out of the matchmaking panel and renamed a piece of matchmaking data the mod
  read while labelling the queue; reading the old name failed in a way the mod
  could not catch, which killed the game's own routine for drawing that panel
  part-way through — after it had drawn the button but before it hid it again.
- **Matchmaking can be started again after cancelling a server queue.** Cancelling
  a queue blanked the matchmaking panel and left it that way. That was survivable
  when matchmaking started from the Play screen's own buttons, but the update
  moved the entry point into that panel, so a blanked panel meant no way to queue
  at all until the game was restarted.
- **Mod overlays no longer take the matchmaking panel from the game.** Entering
  matchmaking while a server queue or Quick Join was running left the mod's status
  display on top: the "MATCH READY!" Connect button never appeared, the panel's X
  only dismissed the overlay, and a found match stayed unreachable until restart.
  The game's own matchmaking now always wins the panel — it has a join deadline
  and a match already waiting, while both overlays can simply be restarted. Also
  fixed along the way: the X could swallow a genuine matchmaking cancel, the
  countdown vanished after the panel changed hands, and cancelling a queue could
  leave the panel and its relabelled text stranded for the rest of the session.
- **Frame profiler server rows report again.** Two of the profiler's server
  measurements silently stopped after the update because the game renamed and
  restructured what they measured. A profiler row that reads zero looks like a
  system costing nothing rather than one that is not being measured.

### Removed
- **Overtime period numbering.** The base game now numbers successive overtimes
  itself, so the mod's version is gone. It had also become actively wrong: it
  worked out the regulation-period count by watching play, because the game never
  told the client what it was. The game now knows the real number, so the mod's
  guess could renumber a label the game had already got right.

## 2.4.4

### Fixed
- **Sliders now actually save.** Dragging a slider updated the game right away but
  never wrote the value to disk, so it reverted the next time you hit Reload or
  restarted. This hit every slider on the Skybox and Puck FX pages, the gloss and
  reflection sliders under Rendering, and the player appearance sliders. Typing a
  number into a slider's box had the same problem. Colors and checkboxes were
  always saved correctly, which is why the setting sometimes appeared to stick —
  changing anything else wrote the whole profile and picked up the stranded value
  along with it.
- **Reload no longer discards an edit you just made.** Dragging a slider and
  immediately clicking Reload threw the change away. Pending edits are now written
  out before the profile is re-read.

### Added
- **Save indicator next to the Reload button.** Shows "Unsaved" while a slider
  edit is still settling, a brief "Saved!" once it's written, and a red
  "Save failed" that stays up if the write didn't work — previously a failed save
  was completely silent and only appeared in the log.

## 2.4.3

### Fixed
- **Workshop reskin packs now load on macOS.** The mod worked out where the game
  was installed in a way that only held on Windows, so on Mac it looked for
  subscribed workshop packs inside the game's app bundle and found nothing —
  no workshop pack has ever loaded there. It now locates the install correctly
  on both platforms.
- **Mac settings, profiles and presets are saved next to the game** instead of
  inside the app bundle, where Steam could wipe them when it verified or updated
  the game. Mac users upgrading from an earlier version will start from default
  settings once; the old files can be recovered from inside the bundle at
  `Puck.app/Contents/Resources/reskinprofiles` and `.../config`.

## 2.4.2

### Fixed
- **The Deltapoint sight is visible again.** The stick-mounted Deltapoint has
  never actually appeared in game — its model was missing from the bundled hat
  assets, so the mod silently skipped it every time. The model is now included
  and the sight attaches to the stick as intended.

## 2.4.1

### Fixed
- **Custom team colors no longer stick after leaving a team.** When custom team
  colors were enabled, a player who switched from Red/Blue out to Spectator/None
  kept their old team color on the tab scoreboard row (and the same could happen
  to their minimap icon and stick). The custom color is now cleared on those
  transitions so the element returns to its normal spectator styling.

## 2.4.0

### Added
- **Usage analytics + Privacy section** (new "Privacy" settings page, on by
  default). TRL can share anonymous usage stats with puckstats.io once per game
  launch: which reskins you have equipped (to rank skins by real usage on the
  public gallery) and which mod features you have enabled (internal only, to help
  prioritize what to improve). Two independent opt-out toggles live on the new
  Privacy page at the bottom of the settings sidebar; turning either off stops
  that data being sent and tells the server to forget what it already stored.
  Server passwords and other private data are never sent.
- **Global free-fly camera** with a rebindable toggle key. Detach the camera and
  fly around freely; rebind the toggle in Input & Camera.
- **Friends-in-game board** (Multiplayer, on by default). A board to the right of
  the main menu listing which of your friends are currently in Puck. Now has its
  own toggle in the Multiplayer settings section.
- **Fix Steam server presence** (Fixes, on by default). Puck broadcasts an empty
  server IP to Steam, which breaks the "Join Game" button and hides which server
  you're on from friends. This rewrites your Steam presence with the real address
  you connected to. Only affects your own presence, and friends only benefit if
  they also run this mod. Toggle in the Fixes settings section.

## 2.3.4

### Added
- **Shrink puck viewmodel** (Pucks, on by default). Pulls the visible puck body
  in by 1% so it stops clipping into the stick at contact. Cosmetic only — the
  collider lives on the puck root, so physics and hit detection are unaffected.
  Toggle in the Pucks settings section.

## 2.3.3

### Added
- **"Refresh Visible" server-browser button** (Server Browser, on by default).
  A button next to REFRESH that re-pings only the servers currently shown in the
  list (those passing your active filters) to update their player counts and
  names, skipping the master-server roundtrip a full REFRESH does. Pings fan out
  in parallel like fast scanning, and the button shows live progress. Toggle in
  the Server Browser settings section.
- **Clock milliseconds precision** (Scoreboard). The "Clock shows milliseconds"
  option now has a precision picker — tenths, hundredths, or full milliseconds —
  plus an "Only show milliseconds in the final 5 seconds" toggle so the clock
  reads as plain `MM:SS` until the finish. Off/full by default.
- **Puck FX trail opacity** (Puck FX). Re-exposed the trail Start/End Opacity
  sliders. The trail material now uses straight alpha blending so the gradient
  actually controls opacity; it defaults to opaque at the head fading out along
  the tail.
- **Per-object reflection removal** (Rendering → Glossiness). "Remove From
  Specific Objects" strips the rink reflection from just sticks, players, or
  pucks — a finer-grained alternative to the scene-wide slider. The chosen
  objects stop reflecting the rink entirely (fallback is black, not the blue
  sky). Off by default. Note any other surface not covered by a reflection probe
  may lose its reflection too.
- **Overtime period numbering** (Scoreboard, always on). Successive overtimes now
  read `OVERTIME`, `OVERTIME 2`, `OVERTIME 3`, … instead of a flat `OVERTIME`
  every period, matching broadcast labeling.
- **Full server name in the scoreboard** (TAB, always on). Long server names that
  the game truncates in the replicated netcode value are re-fetched via the same
  TCP preview request the server browser uses and re-asserted onto the scoreboard.
- **Developer diagnostics**: a "verbose debug logging" toggle, and a per-mod
  enable-timing log (`[EnableTiming]` lines) that times how long each mod's
  `Enable()` takes at startup (mods that load after this one).

### Fixed
- **Launch freeze / black screen.** Startup used to decode every active reskin
  texture synchronously on the main thread, freezing the render thread at launch.
  Texture warm-up is now chunked across frames with a loading overlay, then the
  (cached) apply pass runs — the game keeps rendering throughout.
- **Female jerseys, sticks, and pucks going black/invisible on Reload.** The
  Reload button destroys the texture cache and re-applies without respawning,
  leaving spawn-time materials pointing at destroyed textures. The female
  torso/groin copy is now re-synced after a jersey apply, and stick/puck textures
  are re-applied in the reload pass.
- **Chat-open key leaking into the message** on non-QWERTY layouts (Dvorak/AZERTY)
  and after Shift/Caps Lock — the swallow now matches on the OS-layout character
  and is case-insensitive.

### Internal
- Sidebar rows in the mod menu now run flush against the vertical scrollbar
  instead of leaving a gap.

## 2.3.2

### Added
- **Environment Reflections control** (Rendering → Glossiness). A "Reduce
  Environment Reflections" toggle plus a Reflection amount slider that scale the
  scene's reflection probe(s) down. The game maps a static reflection of the rink
  (ice, boards, lights) onto glossy surfaces — it doesn't move with the world, so
  it looks pasted-on and slides oddly across a spinning puck or a stick. Dialing
  it down drops that reflection while keeping the direct shine from the arena
  lights. Scene-wide (affects ice/boards too), off by default. Re-applies on scene
  load since the game resets probe intensity per scene.

## 2.3.1

Bug-fix and quality-of-life release, primarily catching the mod up to the
recent game builds (B1117 / B1153) that reworked the render pipeline, minimap,
and mod-menu toggles.

### Added
- **Color & Saturation correction** (Rendering). Layers a runtime color grade
  on top of the game's grading to counteract the washed-out/gray look B1153
  introduced (HDR buffer disabled, ambient dimmed). Saturation, Contrast,
  Brightness, and Warmth sliders plus Neutral/Vivid/Punchy/Warm presets, and an
  experimental "Re-enable HDR" root-cause toggle. Off by default.
- **Disable goal-scored screen flash** (Scoreboard). Optional toggle that hides
  the full-screen team-colored flash on a goal. The goal slow-motion is
  unaffected. Off by default.
- **Minimap stick icon scale** slider, matching the existing player/puck scales.
- **Minimap puck elevation overrides**: puck can grow with height instead of
  shrinking, and the height fade can be turned off.

### Fixed
- **Custom ice textures read backwards** after a game update flipped the ice
  mesh UV orientation — the mapping is now rotated 180° to restore it.
- **Minimap puck color** had no effect since B1117 (the dot is painter-drawn
  with no background image); it's now drawn with a custom painter that fills the
  configured color. Puck-scale override likewise now composes on top of the
  game's per-frame elevation scale instead of being clobbered.
- **Minimap team colors** restored for B1117's new `(Root, Body)` player map and
  applied to the new stick elements.
- **Team-select button names** no longer double-render on B1153 — custom team
  names now retarget the new `NameLabel` child instead of the button text.
- **Mod-menu toggle chips** adapt to the game now rendering its own
  ENABLED/DISABLED text: the chip sizes to the native toggle and only recolors
  for state, instead of drawing a duplicate label.
- **Server-browser favorite star** no longer swallows the whole row's clicks
  (the game's `.server Button` USS stretched it to 100%); it's pinned to its
  glyph so clicks fall through to the connect button.
- **Scoreboard milliseconds** now count each second down (`.999 → .000`) in step
  with the vanilla digits, including the final `0:00` second, instead of freezing.

### Internal
- Corrective safety net for the vanilla goal-announcement leak
  (`AnnouncementHideGuard`), always on.
