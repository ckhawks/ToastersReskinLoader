using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.display;

namespace ToasterReskinLoader.swappers;

/// <summary>
/// Overrides team colors across all game UI elements via Harmony patches:
/// minimap player dots, tab scoreboard rows, position select circles,
/// team select buttons, goal announcements, score HUD, chat username colors,
/// and goal frame meshes. Also handles custom team names in announcements
/// and team select buttons with player counts.
/// </summary>
public static class TeamColorSwapper
{
    public static string ColorToHex(Color color)
    {
        return $"#{ColorUtility.ToHtmlStringRGB(color)}";
    }

    /// <summary>
    /// The user's custom color for a team, or null when custom team colors are
    /// disabled / the team isn't Blue/Red.
    /// </summary>
    public static Color? GetOverrideColor(PlayerTeam team)
    {
        if (ReskinProfileManager.currentProfile == null) return null;
        // After a runtime disable, anything still holding a callback into us (row hover
        // handlers, already-scheduled styling) must fall back to vanilla.
        if (RuntimeRevert.IsTornDown) return null;
        if (!TeamLooks.IsSide(team)) return null;
        TeamLook look = TeamLooks.For(team);
        if (!look.TeamColorEnabled) return null;
        return look.TeamColor;
    }

    /// <summary>Whether the user's custom color is enabled for this team (per-team toggle).</summary>
    public static bool IsEnabled(PlayerTeam team)
    {
        if (!TeamLooks.IsSide(team)) return false;
        return TeamLooks.For(team).TeamColorEnabled;
    }

    private static string SideLabel(PlayerTeam team)
    {
        if (team == PlayerTeam.Blue) return "BLUE SIDE";
        if (team == PlayerTeam.Red) return "RED SIDE";
        return team.ToString().ToUpperInvariant();
    }

    /// <summary>
    /// The game's vanilla team color, parsed from <see cref="PlayerConstants"/>. Use as a
    /// fallback wherever team coloring is wanted but the user's custom colors are off.
    /// </summary>
    public static Color GetDefaultTeamColor(PlayerTeam team)
    {
        string hex = team switch
        {
            PlayerTeam.Blue => PlayerConstants.TEAM_BLUE_COLOR,
            PlayerTeam.Red => PlayerConstants.TEAM_RED_COLOR,
            _ => PlayerConstants.TEAM_SPECTATOR_COLOR
        };
        return ColorUtility.TryParseHtmlString(hex, out var c) ? c : Color.white;
    }

    /// <summary>
    /// Re-applies all team color overrides to currently visible UI elements.
    /// Call this when the user changes their team color settings.
    /// </summary>
    public static void RefreshAll()
    {
        try
        {
            var uiManager = core.GameSingleton<UIManager>.Instance;
            if (uiManager == null) return;

            // Refresh minimap. b1494: views are components on the UIManager object
            // and rows live in KeyedElementLists.
            var minimap = uiManager.GetComponent<UIMinimap>();
            if (minimap != null)
            {
                MinimapSwapper.ForEachPlayerRow(minimap, (body, root) =>
                {
                    if (!body || !body.Player) return;
                    ApplyMinimapPlayerTint(root, body.Player);
                });

                // Minimap sticks — vanilla colors the .minimapStick via a team background-color;
                // override it with the owning player's custom team color (or hand it back on null).
                if (_minimapStickRowsField?.GetValue(minimap) is KeyedElementList<Stick, VisualElement> stickRows)
                {
                    foreach (var kvp in stickRows)
                    {
                        if (!kvp.Key || !kvp.Key.Player || kvp.Value == null) continue;
                        Color? c = GetOverrideColor(kvp.Key.Player.Team);
                        kvp.Value.style.backgroundColor =
                            c != null ? new StyleColor(c.Value) : StyleKeyword.Null;
                    }
                }
            }

            // Refresh tab scoreboard: UpdateAll re-runs ScoreboardRows.UpdateRow (and
            // our postfix) for every row.
            var scoreboard = uiManager.GetComponent<UIScoreboard>();
            if (scoreboard != null && _scoreboardRowsField?.GetValue(scoreboard) is TableRows<Player> playerRows)
                playerRows.UpdateAll();

            // Refresh score HUD text colors
            var gameState = uiManager.GetComponent<UIGameState>();
            if (gameState != null)
            {
                var blueField = typeof(UIGameState).GetField("blueScoreLabel",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var redField = typeof(UIGameState).GetField("redScoreLabel",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                Color? blueColor = GetOverrideColor(PlayerTeam.Blue);
                Color? redColor = GetOverrideColor(PlayerTeam.Red);

                var blueLabel = (Label)blueField?.GetValue(gameState);
                if (blueLabel != null)
                    blueLabel.style.color = blueColor.HasValue ? new StyleColor(blueColor.Value) : StyleKeyword.Null;

                var redLabel = (Label)redField?.GetValue(gameState);
                if (redLabel != null)
                    redLabel.style.color = redColor.HasValue ? new StyleColor(redColor.Value) : StyleKeyword.Null;
            }
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"TeamColorSwapper.RefreshAll error: {e.Message}");
        }
    }

    // ── Runtime disable ──────────────────────────────────────────────────

    private static readonly FieldInfo _positionRowsField = typeof(UIPositionSelect)
        .GetField("positionRows", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo _announcementHeaderLabelField = typeof(UIAnnouncements)
        .GetField("headerLabel", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo _teamSelectBlueButtonField = typeof(UITeamSelect)
        .GetField("blueButton", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo _teamSelectRedButtonField = typeof(UITeamSelect)
        .GetField("redButton", BindingFlags.Instance | BindingFlags.NonPublic);

    // Text the team select UXML ships on the buttons' NameLabel.
    private const string VanillaBlueTeamName = "TEAM BLUE";
    private const string VanillaRedTeamName = "TEAM RED";

    /// <summary>
    /// Clears every inline team color / team name TRL put on the game's UI so the USS
    /// team classes own it again. Run after Harmony is unpatched and after
    /// <see cref="RuntimeRevert.MarkTornDown"/> (so queued callbacks stand down). Minimap
    /// tints are cleared by MinimapSwapper.Teardown. Chat lines already printed keep the
    /// color they were rendered with. Each step is isolated; idempotent.
    /// </summary>
    public static void Teardown()
    {
        var uiManager = core.GameSingleton<UIManager>.Instance;

        RunTeardownStep("scoreboard rows", () =>
        {
            foreach (var weak in _styledScoreboardRows)
            {
                if (!weak.TryGetTarget(out var row) || row == null) continue;
                row.style.borderLeftColor = StyleKeyword.Null;
                row.style.backgroundColor = StyleKeyword.Null;
            }
            _styledScoreboardRows.Clear();
        });

        if (uiManager == null) return;

        RunTeardownStep("score HUD", () =>
        {
            var gameState = uiManager.GetComponent<UIGameState>();
            if (gameState == null) return;
            if (SetScorePatch.BlueScoreLabelField?.GetValue(gameState) is Label blue)
                blue.style.color = StyleKeyword.Null;
            if (SetScorePatch.RedScoreLabelField?.GetValue(gameState) is Label red)
                red.style.color = StyleKeyword.Null;
        });

        RunTeardownStep("team select", () =>
        {
            var teamSelect = uiManager.GetComponent<UITeamSelect>();
            if (teamSelect == null) return;
            if (_teamSelectBlueButtonField?.GetValue(teamSelect) is Button blueBtn)
            {
                blueBtn.style.backgroundColor = StyleKeyword.Null;
                var nameLabel = blueBtn.Q<Label>("NameLabel");
                if (nameLabel != null) nameLabel.text = VanillaBlueTeamName;
            }
            if (_teamSelectRedButtonField?.GetValue(teamSelect) is Button redBtn)
            {
                redBtn.style.backgroundColor = StyleKeyword.Null;
                var nameLabel = redBtn.Q<Label>("NameLabel");
                if (nameLabel != null) nameLabel.text = VanillaRedTeamName;
            }
        });

        RunTeardownStep("position select", () =>
        {
            var positionSelect = uiManager.GetComponent<UIPositionSelect>();
            if (positionSelect == null) return;
            if (_positionRowsField?.GetValue(positionSelect) is not KeyedElementList<PlayerPosition> rows) return;
            foreach (var kvp in rows)
            {
                var posEl = kvp.Value?.Q("Position");
                if (posEl != null) posEl.style.unityBackgroundImageTintColor = StyleKeyword.Null;
            }
        });

        RunTeardownStep("goal announcement", () =>
        {
            var announcements = uiManager.GetComponent<UIAnnouncements>();
            if (announcements == null) return;
            if (_announcementHeaderLabelField?.GetValue(announcements) is Label header)
                header.style.color = StyleKeyword.Null;
        });
    }

    private static void RunTeardownStep(string name, Action step)
    {
        try { step(); }
        catch (Exception e) { Plugin.LogError($"TeamColorSwapper teardown step '{name}' failed: {e.Message}"); }
    }

    // ── Minimap ──────────────────────────────────────────────────────────
    // Structure: Player > Body > Local, NumberLabel
    // The team color is on the Body child, not on Player itself.

    private static readonly FieldInfo _minimapStickRowsField = typeof(UIMinimap)
        .GetField("stickRows", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo _scoreboardRowsField = typeof(UIScoreboard)
        .GetField("playerRows", BindingFlags.Instance | BindingFlags.NonPublic);

    private static void ApplyMinimapPlayerTint(VisualElement root, Player player)
    {
        // Local player icon color is handled by MinimapSwapper
        var profile = ReskinProfileManager.currentProfile;
        if (profile != null && (core.Settings.Current?.localPlayerMinimapIconEnabled ?? false) && player.IsLocalPlayer)
            return;

        // Tint the Body child, which is the actual arrow icon.
        VisualElement bodyEl = root?.Q("Body");
        if (bodyEl == null) return;

        // Blue/Red (override on) get a custom tint; every other case must
        // actively clear our inline tint so vanilla's team class owns the
        // icon again, otherwise a player who left Red/Blue keeps the stale
        // color (inline beats the USS class).
        Color? c = GetOverrideColor(player.Team);
        StyleColor target = c != null
            ? new StyleColor(c.Value)
            : new StyleColor(StyleKeyword.Null);
        bodyEl.schedule.Execute(() =>
        {
            if (RuntimeRevert.IsTornDown) return;
            bodyEl.style.unityBackgroundImageTintColor = target;
        });
    }

    // b1494: UIMinimap.StylePlayer is gone; the private UpdatePlayer(PlayerBody,
    // PlayerRow) runs when a row is added and on every minimap Render. PlayerRow
    // is a private struct, so it is taken as a boxed object.
    [HarmonyPatch(typeof(UIMinimap), "UpdatePlayer")]
    public static class MinimapUpdatePlayerPatch
    {
        static PropertyInfo _rootProp;

        [HarmonyPostfix]
        public static void Postfix(PlayerBody playerBody, object row)
        {
            try
            {
                if (!playerBody || !playerBody.Player || row == null) return;

                _rootProp ??= row.GetType().GetProperty("Root", BindingFlags.Instance | BindingFlags.Public);
                var root = _rootProp?.GetValue(row) as VisualElement;
                ApplyMinimapPlayerTint(root, playerBody.Player);
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.Minimap error: {e.Message}");
            }
        }
    }

    // Minimap sticks: vanilla sets a team class in the private UpdateStick (b1235:
    // AddStick); override with the owning player's custom team color.
    [HarmonyPatch(typeof(UIMinimap), "UpdateStick")]
    public static class MinimapUpdateStickPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Stick stick, VisualElement stickElement)
        {
            try
            {
                if (!stick || !stick.Player || stickElement == null) return;

                // Custom color for Blue/Red, else clear our inline background so
                // vanilla's .minimapStick team class takes back over. Mirrors
                // RefreshAll's null handling.
                Color? c = GetOverrideColor(stick.Player.Team);
                StyleColor target = c != null
                    ? new StyleColor(c.Value)
                    : new StyleColor(StyleKeyword.Null);
                stickElement.schedule.Execute(() =>
                {
                    if (RuntimeRevert.IsTornDown) return;
                    stickElement.style.backgroundColor = target;
                });
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.MinimapStick error: {e.Message}");
            }
        }
    }

    // ── Tab Scoreboard ───────────────────────────────────────────────────
    // b1551: rows are styled by the shared ScoreboardRows.UpdateRow(ScoreboardEntry,
    // VisualElement), which sets the team class from entry.Team (b1494: UIScoreboard.
    // UpdatePlayerRow; b1235: StylePlayer). UIMatchHistory binds the same helper, so
    // its rows take the override too.
    //
    // b1572: the team class no longer colors the row background; it colors a
    // 4px border-left stripe and the row keeps the table's gray. The custom team
    // color therefore goes on borderLeftColor. With
    // scoreboardTeamColorRowBackground on, the row background is also filled
    // with the team color (custom or vanilla), the pre-b1572 look.
    //
    // An inline background beats the USS hover and contextMenuTarget highlights,
    // so the fill is dropped while the row is hovered (interactive tables) or is
    // the right-click menu's target, and put back afterwards.

    private sealed class ScoreboardRowState
    {
        public PlayerTeam Team;
        public bool Hovered;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, ScoreboardRowState>
        _scoreboardRowStates = new();

    // The weak table can't be enumerated, so styled rows are also listed weakly here
    // for the runtime-disable teardown to clear.
    private static readonly List<WeakReference<VisualElement>> _styledScoreboardRows = new();

    private static ScoreboardRowState GetScoreboardRowState(VisualElement row)
    {
        if (_scoreboardRowStates.TryGetValue(row, out var state)) return state;

        state = new ScoreboardRowState();
        _scoreboardRowStates.Add(row, state);
        if (_styledScoreboardRows.Count >= 256)
            _styledScoreboardRows.RemoveAll(w => !w.TryGetTarget(out _));
        _styledScoreboardRows.Add(new WeakReference<VisualElement>(row));
        row.RegisterCallback<PointerEnterEvent>(_ =>
        {
            state.Hovered = true;
            ApplyScoreboardRowStyle(row);
        });
        row.RegisterCallback<PointerLeaveEvent>(_ =>
        {
            state.Hovered = false;
            ApplyScoreboardRowStyle(row);
        });
        return state;
    }

    private static void ApplyScoreboardRowStyle(VisualElement row)
    {
        if (row == null || !_scoreboardRowStates.TryGetValue(row, out var state)) return;

        // Every path sets or clears both inline colors, so a player who moves
        // to Spectator, or an override turned off, hands the row back to the
        // USS team class instead of keeping a stale inline color.
        Color? custom = GetOverrideColor(state.Team);
        row.style.borderLeftColor = custom != null
            ? new StyleColor(custom.Value)
            : new StyleColor(StyleKeyword.Null);

        bool fill = !RuntimeRevert.IsTornDown
            && (core.Settings.Current?.scoreboardTeamColorRowBackground ?? false)
            && PlayerUtils.IsPlayingTeam(state.Team);
        bool highlighted = row.ClassListContains("contextMenuTarget")
            || (state.Hovered && row.ClassListContains("interactive"));
        row.style.backgroundColor = fill && !highlighted
            ? new StyleColor(custom ?? GetDefaultTeamColor(state.Team))
            : new StyleColor(StyleKeyword.Null);
    }

    [HarmonyPatch(typeof(ScoreboardRows), "UpdateRow")]
    public static class ScoreboardUpdatePlayerRowPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ScoreboardEntry entry, VisualElement row)
        {
            try
            {
                if (row == null) return;

                GetScoreboardRowState(row).Team = entry.Team;
                row.schedule.Execute(() =>
                {
                    if (RuntimeRevert.IsTornDown) return;
                    ApplyScoreboardRowStyle(row);
                });
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.Scoreboard error: {e.Message}");
            }
        }
    }

    // Re-style a scoreboard row when it gains or loses the right-click menu's
    // contextMenuTarget class, so the fill gets out of the highlight's way.
    // Rows we never styled are skipped by ApplyScoreboardRowStyle.
    private static readonly FieldInfo _contextMenuTargetField = typeof(UIContextMenu)
        .GetField("target", BindingFlags.Instance | BindingFlags.NonPublic);

    [HarmonyPatch(typeof(UIContextMenu), "Open")]
    public static class ContextMenuOpenPatch
    {
        [HarmonyPostfix]
        public static void Postfix(VisualElement target)
        {
            try { ApplyScoreboardRowStyle(target); }
            catch (Exception e) { Plugin.LogDebug($"TeamColorSwapper.ContextMenuOpen error: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(UIContextMenu), "Close")]
    public static class ContextMenuClosePatch
    {
        [HarmonyPrefix]
        public static void Prefix(UIContextMenu __instance, out VisualElement __state)
        {
            __state = null;
            try { __state = _contextMenuTargetField?.GetValue(__instance) as VisualElement; }
            catch { }
        }

        [HarmonyPostfix]
        public static void Postfix(VisualElement __state)
        {
            try { ApplyScoreboardRowStyle(__state); }
            catch (Exception e) { Plugin.LogDebug($"TeamColorSwapper.ContextMenuClose error: {e.Message}"); }
        }
    }

    // ── Position Select ──────────────────────────────────────────────────
    // The Position element uses a tinted background image (circle sprite).
    // b1494: StylePosition is gone; the private UpdatePosition(PlayerPosition,
    // VisualElement) styles each row when added and on every Render.

    [HarmonyPatch(typeof(UIPositionSelect), "UpdatePosition")]
    public static class PositionSelectUpdatePatch
    {
        [HarmonyPostfix]
        public static void Postfix(PlayerPosition playerPosition, VisualElement visualElement)
        {
            try
            {
                if (playerPosition == null || visualElement == null) return;
                Color? c = GetOverrideColor(playerPosition.Team);
                if (c == null) return;

                VisualElement posEl = visualElement.Q("Position");
                if (posEl == null) return;

                var color = c.Value;
                bool isClaimed = playerPosition.IsClaimed;
                posEl.schedule.Execute(() =>
                {
                    if (RuntimeRevert.IsTornDown) return;
                    if (isClaimed)
                        posEl.style.unityBackgroundImageTintColor = new Color(color.r, color.g, color.b, 0.4f);
                    else
                        posEl.style.unityBackgroundImageTintColor = color;
                });
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.PositionSelect error: {e.Message}");
            }
        }
    }

    // ── Team Select ──────────────────────────────────────────────────────
    // b1494: UIView.Show is gone. UITeamSelect overrides Render (player counts),
    // which runs on show (ApplyVisibility marks the view dirty) and whenever a
    // player spawns/despawns or changes state, so re-apply there.

    [HarmonyPatch(typeof(UITeamSelect), "Render")]
    public static class TeamSelectRenderPatch
    {
        static readonly FieldInfo _blueButtonField = typeof(UITeamSelect)
            .GetField("blueButton", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo _redButtonField = typeof(UITeamSelect)
            .GetField("redButton", BindingFlags.Instance | BindingFlags.NonPublic);

        [HarmonyPostfix]
        public static void Postfix(UITeamSelect __instance)
        {
            try
            {
                var teamSelect = __instance;
                if (teamSelect == null) return;

                var blueBtn = (Button)_blueButtonField?.GetValue(teamSelect);
                var redBtn = (Button)_redButtonField?.GetValue(teamSelect);

                if (TeamLooks.FollowMySide)
                {
                    // These buttons choose a game side, so keep them side-first and stable:
                    // custom identities move with the player and would flip when a side is picked.
                    if (blueBtn != null)
                    {
                        blueBtn.schedule.Execute(() => { blueBtn.style.backgroundColor = StyleKeyword.Null; });
                        var blueNameLabel = blueBtn.Q<Label>("NameLabel");
                        if (blueNameLabel != null) blueNameLabel.text = "TEAM BLUE";
                    }
                    if (redBtn != null)
                    {
                        redBtn.schedule.Execute(() => { redBtn.style.backgroundColor = StyleKeyword.Null; });
                        var redNameLabel = redBtn.Q<Label>("NameLabel");
                        if (redNameLabel != null) redNameLabel.text = "TEAM RED";
                    }
                    return;
                }

                TeamLook blueLook = TeamLooks.ForSlot(PlayerTeam.Blue);
                TeamLook redLook = TeamLooks.ForSlot(PlayerTeam.Red);
                // Player counts on team buttons are native (UITeamSelect.StyleTeamCounts
                // shows a separate CountLabel), so we only override the team name/color.
                //
                // B1153 changed the button node tree: the team name now lives in a child
                // Label named "NameLabel" (alongside "CountLabel"), rather than on the
                // Button's own text. Setting Button.text draws extra text overlapping the
                // NameLabel, so retarget the NameLabel child instead.
                string blueName = !string.IsNullOrEmpty(blueLook.TeamName)
                    ? blueLook.TeamName : "TEAM BLUE";
                string redName = !string.IsNullOrEmpty(redLook.TeamName)
                    ? redLook.TeamName : "TEAM RED";

                if (blueBtn != null)
                {
                    if (blueLook.TeamColorEnabled)
                    {
                        var bc = blueLook.TeamColor;
                        blueBtn.schedule.Execute(() =>
                        {
                            if (RuntimeRevert.IsTornDown) return;
                            blueBtn.style.backgroundColor = bc;
                        });
                    }
                    var blueNameLabel = blueBtn.Q<Label>("NameLabel");
                    if (blueNameLabel != null) blueNameLabel.text = blueName;
                }
                if (redBtn != null)
                {
                    if (redLook.TeamColorEnabled)
                    {
                        var rc = redLook.TeamColor;
                        redBtn.schedule.Execute(() =>
                        {
                            if (RuntimeRevert.IsTornDown) return;
                            redBtn.style.backgroundColor = rc;
                        });
                    }
                    var redNameLabel = redBtn.Q<Label>("NameLabel");
                    if (redNameLabel != null) redNameLabel.text = redName;
                }
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.TeamSelect error: {e.Message}");
            }
        }
    }

    // ── Goal Announcement ────────────────────────────────────────────────

    // b1494: ShowScore(PlayerTeam, Player, Player, Player) is private; it runs from
    // UIAnnouncements.OnGoalScored.
    [HarmonyPatch(typeof(UIAnnouncements), "ShowScore")]
    public static class ShowScorePatch
    {
        static readonly FieldInfo _scoreField = typeof(UIAnnouncements)
            .GetField("score", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo _headerLabelField = typeof(UIAnnouncements)
            .GetField("headerLabel", BindingFlags.Instance | BindingFlags.NonPublic);

        [HarmonyPostfix]
        public static void Postfix(UIAnnouncements __instance, PlayerTeam team)
        {
            try
            {
                var profile = ReskinProfileManager.currentProfile;
                if (profile == null) return;

                // Custom team colors on the announcement header text. Clear our
                // inline color otherwise, or a previous goal's custom color would
                // stick on a team whose override is off.
                Color? c = GetOverrideColor(team);
                var colorLabel = (Label)_headerLabelField?.GetValue(__instance);
                if (colorLabel != null)
                    colorLabel.style.color = c != null ? new StyleColor(c.Value) : StyleKeyword.Null;

                // Custom team name in header
                string customName = null;
                if (TeamLooks.IsSide(team))
                {
                    string identity = TeamLooks.For(team).TeamName;
                    if (!string.IsNullOrEmpty(identity))
                        customName = TeamLooks.FollowMySide
                            ? $"{identity} ({SideLabel(team)})"
                            : identity;
                }

                if (customName != null)
                {
                    var headerLabel = (Label)_headerLabelField?.GetValue(__instance);
                    if (headerLabel != null)
                        headerLabel.text = $"{customName} SCORES!";
                }
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.ShowScore error: {e.Message}");
            }
        }
    }

    // ── Score HUD (top-center score numbers) ─────────────────────────────

    // b1494: SetScore(PlayerTeam, int) is private and runs from UIGameState.Render.
    [HarmonyPatch(typeof(UIGameState), "SetScore")]
    public static class SetScorePatch
    {
        internal static readonly FieldInfo BlueScoreLabelField = typeof(UIGameState)
            .GetField("blueScoreLabel", BindingFlags.Instance | BindingFlags.NonPublic);
        internal static readonly FieldInfo RedScoreLabelField = typeof(UIGameState)
            .GetField("redScoreLabel", BindingFlags.Instance | BindingFlags.NonPublic);

        [HarmonyPostfix]
        public static void Postfix(UIGameState __instance, PlayerTeam team)
        {
            try
            {
                Color? overrideColor = GetOverrideColor(team);
                if (team == PlayerTeam.Blue)
                {
                    var label = (Label)BlueScoreLabelField?.GetValue(__instance);
                    if (label != null)
                        label.style.color = overrideColor.HasValue
                            ? new StyleColor(overrideColor.Value)
                            : StyleKeyword.Null;
                }
                else if (team == PlayerTeam.Red)
                {
                    var label = (Label)RedScoreLabelField?.GetValue(__instance);
                    if (label != null)
                        label.style.color = overrideColor.HasValue
                            ? new StyleColor(overrideColor.Value)
                            : StyleKeyword.Null;
                }
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.SetScore error: {e.Message}");
            }
        }
    }

    // ── Chat ─────────────────────────────────────────────────────────────

    // b1494: WrapInTeamColor moved from StringUtils to PlayerUtils (Puck.dll); the
    // chat prefix (UIChat.GetChatMessagePrefix) still goes through it.
    [HarmonyPatch(typeof(PlayerUtils), nameof(PlayerUtils.WrapInTeamColor))]
    public static class WrapInTeamColorPatch
    {
        [HarmonyPostfix]
        public static void Postfix(ref string __result, string text, PlayerTeam team)
        {
            try
            {
                Color? overrideColor = GetOverrideColor(team);
                if (overrideColor == null) return;

                __result = $"<color={ColorToHex(overrideColor.Value)}>{text}</color>";
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.WrapInTeamColor error: {e.Message}");
            }
        }
    }

    // ── System chat messages (server-sent join/leave/etc) ────────────────
    // These arrive with color tags already baked in using the default hex
    // values. Replace them with the custom team colors.

    private const string DEFAULT_BLUE_HEX = PlayerConstants.TEAM_BLUE_COLOR;
    private const string DEFAULT_RED_HEX = PlayerConstants.TEAM_RED_COLOR;

    [HarmonyPatch(typeof(ChatManager), nameof(ChatManager.AddChatMessage))]
    public static class ChatManagerAddMessagePatch
    {
        [HarmonyPrefix]
        public static void Prefix(ChatMessage chatMessage)
        {
            try
            {
                if (!chatMessage.IsSystem) return;

                Color? blueOverride = GetOverrideColor(PlayerTeam.Blue);
                Color? redOverride = GetOverrideColor(PlayerTeam.Red);
                if (!blueOverride.HasValue && !redOverride.HasValue) return;

                string content = chatMessage.Content.ToString();
                bool changed = false;

                if (blueOverride.HasValue)
                {
                    string blueHex = ColorToHex(blueOverride.Value);
                    if (content.Contains(DEFAULT_BLUE_HEX, StringComparison.OrdinalIgnoreCase) && blueHex != DEFAULT_BLUE_HEX)
                    {
                        content = content.Replace(DEFAULT_BLUE_HEX, blueHex, StringComparison.OrdinalIgnoreCase);
                        changed = true;
                    }
                }
                if (redOverride.HasValue)
                {
                    string redHex = ColorToHex(redOverride.Value);
                    if (content.Contains(DEFAULT_RED_HEX, StringComparison.OrdinalIgnoreCase) && redHex != DEFAULT_RED_HEX)
                    {
                        content = content.Replace(DEFAULT_RED_HEX, redHex, StringComparison.OrdinalIgnoreCase);
                        changed = true;
                    }
                }

                if (changed)
                {
                    chatMessage.Content = new Unity.Collections.FixedString512Bytes(content);
                }
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"TeamColorSwapper.ChatMessage error: {e.Message}");
            }
        }
    }

    // ── Emoji filter bypass ──────────────────────────────────────────

    // b1494: ParseChatContent(string content, bool isSystem) reads Units and
    // FilterChatProfanity itself, and escapes player rich text (EscapeRichText)
    // instead of stripping it. Mirror the non-system branch minus
    // FilterStringSpecialCharacters, so all Unicode (emojis) passes through. The
    // small CHAT_BLACKLIST is still removed when the profanity filter is on, as
    // vanilla does.
    [HarmonyPatch(typeof(UIChat), "ParseChatContent")]
    public static class UIChatParseChatContentPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref string __result, string content, bool isSystem)
        {
            if (!(core.Settings.Current?.chatRenderAllEmojis ?? true)) return true;
            if (isSystem) return true;

            bool filterProfanity = SettingsManager.FilterChatProfanity;
            if (filterProfanity && !string.IsNullOrEmpty(content))
            {
                foreach (var banned in ChatConstants.CHAT_BLACKLIST)
                    content = content.Replace(banned, string.Empty);
                content = ProfanityUtils.CensorProfanity(content);
            }
            __result = StringUtils.EscapeRichText(content);
            return false;
        }
    }
}
