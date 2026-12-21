# Toaster's Reskin Loader: Features

Everything is set from the **Reskin Manager** menu (the RESKIN MANAGER button in the main and pause menus). The search box above the page list finds any setting.

Reskins are clientside: only you see your sticks, jerseys, arena and so on. Appearance items (hats, body, skin tone) and chat emotes are synced through puckstats.io, so other TRL users see those.

## Reskins

### Sticks and tape
- Skater and goalie sticks.
- A "personal" stick for yourself and a "team" stick for everyone else, set separately for Blue and Red.
- Blade and shaft tape for Blue and Red skaters and goalies: Unchanged, a solid colour, or a textured tape from a pack. You need to own at least one tape in Puck.

### Skaters and goalies
- Per team: jersey torso, jersey groin, helmet texture and colour, lettering colour and number outline colour.
- Goalies also get leg pads (texture and colour), helmet, mask and cage colour.
- The Players page edits each team and role in one place, with team names and team colours, and can copy a setup from one team or role to another.

### Pucks
- Puck texture, with a preview.
- Puck Randomizer: pick several pucks and get a random one.
- Puck FX: outline, indicator, line and silhouette colours, and a trail with colour, width, lifetime and opacity.

### Arena
- Ice texture and smoothness.
- Boards in three colour bands, glass pillar colour, glass smoothness, goal net skin.
- Show or hide the hangar, crowd (with crowd density), glass, scoreboard, banners, speakers and holiday lights.

### Skybox
- Atmosphere thickness, exposure, sun size and disk, ground colour and sky tint.

## Presets
- Save your current look as a preset, choosing which parts to include (Blue team, Red team, global).
- Apply a team preset to either team, rename or delete presets, or reset everything to defaults.
- Reskin packs can ship their own presets.

## Appearance (synced to other players)
- Hats, with a second hat slot from level 15.
- Body type, skin tone, facial hair style and colour.
- Seasonal unlocks, such as the Santa hat and beard for playing on Toaster's Rink in December.
- Codes in Extras unlock items and hidden features.
- Display settings to show or hide other players' hats, skin tones and personalisation.

## Emotes
- `:name:` emotes in chat, with autocomplete, a picker and hover previews.
- Upload and manage your own emotes on puckstats.io.
- Other mods (such as Toaster's Quick Chat Plus) can send emotes through TRL.

## Display and rendering
- Colour correction: saturation, contrast, brightness, warmth, and optional HDR.
- Glossiness control and environment reflection reduction, per object type.
- Minimap: colours, icon sizes, refresh rate, puck height display, rotation (off, 90 degrees, or follow your player), and showing the minimap while spectating or watching replays.
- Floating player names coloured by team.

## Quality of life

### Server browser
- Favourite and block servers.
- Saved passwords.
- Filters remembered between sessions, and a cached server list.
- Fast scanning, official community server badges.
- Auto-queue when you join a full server.
- Quick Join and Server Browser buttons on the title screen.

### Multiplayer
- Enhanced friends list and a friends-in-game board.
- Party members shown in the locker room.
- Matchmaking ping panel and auto-connect to matchmaking matches.

### Chat
- Drag to highlight and copy lines.
- Hide chat when inactive, or keep old messages from fading.
- Jersey number before player names.
- Chat height and background.
- Move the quick chat menu and the vote popups.

### Scoreboard
- Milliseconds on the clock, and a clock that turns amber then red in the final 30 seconds.
- Player flags next to names.
- Team colour across the whole player row.
- Turn off the goal-scored screen flash.
- The pause menu shows the server's real tick rate.

### Camera
- Free camera, toggled with F8 (rebindable): WASD, Space and Ctrl to move, Shift to boost, scroll to zoom.
- Free look while picking your position.

### Interface and fixes
- Enhanced Mods menu with search, sort, badges and an update checker.
- Text shadow on game UI, restyled dropdowns.
- Restores missing Unicode glyphs and fixes the server IP Puck sends to Steam presence.

## For pack makers
- Packs load from the Steam Workshop and from a local folder, so you can test without uploading.
- Each pack has a `reskinpack.json` with `name`, `unique-id`, `pack-version`, `version` and a `reskins` list of `{name, type, path}`.
- Supported `type` values: `stick_attacker`, `stick_goalie`, `tape`, `puck`, `net`, `rink_ice`, `jersey_torso`, `jersey_groin`, `legpad`, `helmet`, `goalie_mask`.
- Since 2.7.0, tape is one square image using the `tape` type (template in `docs/templates/tape_template.png`). The old `tape_*_blade` and `tape_*_shaft` types no longer load.
- Packs can include presets in a `presets/` folder.
- Guide: [Making a Reskin Pack](https://github.com/ckhawks/ToastersReskinLoader/wiki/Making-a-Reskin-Pack)

## For mod authors
`ToasterReskinLoaderAPI` exposes team colours, team names and minimap settings, and lets other mods add their own page to the Reskin Manager with `RegisterSettingsPanel`. `EmoteAPI` lets mods send and render emotes.

## Privacy
TRL sends reskin usage and settings analytics to puckstats.io to help improve the mod. Both can be turned off under Privacy.
