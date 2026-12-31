// Player flags — shows each player's chosen helmet flag as a small icon to
// the left of their name in chat and on the TAB scoreboard.
// Toggle: cfg.showPlayerFlags. Experimental; may be removed.
//
// Data: the flag is the cosmetic the player picked in the locker room, not a
// geolocation. Player.FlagID is replicated in PlayerCustomizationState, so
// every client already has it; -1 means no flag. The textures live in the
// serialized PlayerHead.flags list (Flag { ID, Texture }) on the player head
// prefab, so any PlayerHead in memory gives the full table.
//
// Chat: UIChat.UpdateChatMessageRow postfix. The flag goes on the row
// container (not the inner Label) so mods that swap the Label out for a flex
// row (LiveGradient) don't drop it. The flag is absolutely positioned on the
// first line, over an invisible gap (<space=NNpx>) at the start of the text, so
// wrapped lines run underneath it. The row's own layout isn't touched. If another
// mod drops the gap from the text, the row gets left padding instead, and wrapped
// lines indent.
// Players who already left keep their flag through a steamId -> flagId cache.
//
// Scoreboard: UIScoreboard.Render postfix walks the TableRows<Player> rows and
// puts the flag inside the "Username" cell just before the SupporterIcon crown.
//
// Players with no flag, hidden identity (the game's Hide My/Others Identity
// settings), or unknown senders: nothing in chat; on the scoreboard an
// invisible flag-sized gap so names still line up.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class PlayerFlags
{
    private const string FlagElementName = "TRLPlayerFlag";

    private static readonly FieldInfo _fiHeadFlags =
        AccessTools.Field(typeof(PlayerHead), "flags");
    private static readonly FieldInfo _fiScoreboardRows =
        AccessTools.Field(typeof(UIScoreboard), "playerRows");
    private static readonly MethodInfo _miMarkDirty =
        AccessTools.Method(typeof(UIView), "MarkDirty");

    private static Dictionary<int, Texture2D> _textures;
    private static readonly Dictionary<string, int> _lastKnownFlag = new Dictionary<string, int>();

    // Chat rows we padded, with the inline padding they had before. Not readonly so
    // Teardown can drop it (a ConditionalWeakTable can't be enumerated or cleared).
    private static ConditionalWeakTableBox _paddedRows = new ConditionalWeakTableBox();

    // Bumped by Teardown. The GeometryChanged callbacks registered on chat and scoreboard
    // labels outlive the Harmony patches; each captures the generation it was made in and
    // goes inert once it has moved on, so a disabled plugin never re-adds a flag.
    private static int _generation;

    private static bool Enabled => Settings.Current?.showPlayerFlags ?? false;

    // -- Flag lookup ---------------------------------------------------

    private static Texture2D GetTexture(int flagId)
    {
        if (flagId < 0) return null;
        if (_textures == null || _textures.Count == 0)
            _textures = LoadTextures();
        return _textures.TryGetValue(flagId, out var tex) ? tex : null;
    }

    private static Dictionary<int, Texture2D> LoadTextures()
    {
        var map = new Dictionary<int, Texture2D>();
        if (_fiHeadFlags == null) return map;
        try
        {
            foreach (var head in Resources.FindObjectsOfTypeAll<PlayerHead>())
            {
                if (_fiHeadFlags.GetValue(head) is not List<Flag> flags || flags.Count == 0) continue;
                foreach (var flag in flags)
                {
                    if (flag?.Texture != null)
                        map[flag.ID] = flag.Texture;
                }
                if (map.Count > 0)
                {
                    foreach (var tex in map.Values)
                    {
                        Plugin.Log($"[PlayerFlags] loaded {map.Count} flags, texture size {tex.width}x{tex.height}");
                        break;
                    }
                    break;
                }
            }
        }
        catch (Exception e) { Plugin.LogWarning("[PlayerFlags] loading flag textures failed: " + e.Message); }
        return map;
    }

    // Flag for a steamId; null when there is none to show (no flag picked,
    // identity hidden, or a sender who left before we saw them).
    private static Texture2D GetFlagFor(string steamId)
    {
        if (string.IsNullOrEmpty(steamId)) return null;
        if (PlayerUtils.IsIdentityHidden(steamId)) return null;

        var player = PlayerRegistry.GetPlayerBySteamId(steamId);
        int flagId;
        if (player != null)
        {
            flagId = player.FlagID;
            _lastKnownFlag[steamId] = flagId;
        }
        else if (!_lastKnownFlag.TryGetValue(steamId, out flagId))
        {
            return null;
        }
        return GetTexture(flagId);
    }

    // Every flag is drawn from a 640x480 SVG (flag-icons set), but the game
    // imports them as 256px textures that may not keep that shape, so the
    // texture's own width/height can't be trusted. All flags use the
    // source 4:3.
    private const float FlagAspect = 4f / 3f;

    private static VisualElement GetOrCreateFlagElement(VisualElement parent, int insertIndex)
    {
        var el = parent.Q<VisualElement>(FlagElementName);
        if (el != null && el.parent == parent) return el;
        el = new VisualElement { name = FlagElementName, pickingMode = PickingMode.Ignore };
        el.style.flexShrink = 0;
        // Element is sized to the texture's aspect (SizeFlag), so stretching
        // doesn't distort and leaves no gap inside the border.
        el.style.backgroundSize = new StyleBackgroundSize(
            new BackgroundSize(Length.Percent(100), Length.Percent(100)));
        var borderColor = new Color(0f, 0f, 0f, 0.6f);
        el.style.borderTopWidth = 1f;
        el.style.borderRightWidth = 1f;
        el.style.borderBottomWidth = 1f;
        el.style.borderLeftWidth = 1f;
        el.style.borderTopColor = borderColor;
        el.style.borderRightColor = borderColor;
        el.style.borderBottomColor = borderColor;
        el.style.borderLeftColor = borderColor;
        if (insertIndex >= 0 && insertIndex <= parent.childCount) parent.Insert(insertIndex, el);
        else parent.Add(el);
        return el;
    }

    private static void HideFlagElement(VisualElement parent)
    {
        var el = parent?.Q<VisualElement>(FlagElementName);
        if (el != null) el.style.display = DisplayStyle.None;
    }

    // Flag size from the text's font size: about cap height, 4:3. A null
    // texture keeps the space but draws nothing (scoreboard alignment).
    private static void SizeFlag(VisualElement el, Texture2D tex, float fontSize, out float width, out float height)
    {
        if (fontSize <= 0f || float.IsNaN(fontSize)) fontSize = 18f;
        height = Mathf.Round(fontSize * 0.75f);
        width = Mathf.Round(height * FlagAspect);
        // 1px border on each side, outside the image.
        width += 2f;
        height += 2f;
        el.style.width = width;
        el.style.height = height;
        if (tex != null)
        {
            el.style.backgroundImage = new StyleBackground(tex);
            el.style.visibility = Visibility.Visible;
        }
        else
        {
            el.style.backgroundImage = new StyleBackground(StyleKeyword.None);
            el.style.visibility = Visibility.Hidden;
        }
        el.style.display = DisplayStyle.Flex;
    }

    // -- Chat ----------------------------------------------------------

    private const float ChatFlagGap = 4f;

    // The gaps at the very start of a line: ours, and Companion's for its match star.
    private static readonly Regex _leadingGaps = new Regex(@"^(?:<space=(\d+)px>)+", RegexOptions.Compiled);

    // The gap tag each message's text carries while its flag sits in one.
    private static ConditionalWeakTable<ChatMessage, string> _gapTags =
        new ConditionalWeakTable<ChatMessage, string>();

    private static bool HasGap(string text, string tag) =>
        _leadingGaps.Match(text ?? "").Value.Contains(tag);

    // Gives the message's text this gap (null: none) in place of the one it had, and says
    // whether the text has it now. Only a repaint adds a missing gap: if another mod took it
    // out since, putting it straight back could go back and forth forever.
    private static bool SetGap(ChatMessage chatMessage, Label label, string tag, bool repaint)
    {
        _gapTags.TryGetValue(chatMessage, out string old);
        bool hadOld = old != null && HasGap(label.text, old);
        if (old != tag)
        {
            _gapTags.Remove(chatMessage);
            if (tag != null) _gapTags.Add(chatMessage, tag);
            if (hadOld)
                label.text = label.text.Remove(label.text.IndexOf(old, StringComparison.Ordinal), old.Length);
        }
        if (tag == null) return false;
        if (HasGap(label.text, tag)) return true;
        if (!repaint && !hadOld) return false;
        label.text = tag + label.text;
        return true;
    }

    // Width of the gaps at the start of the text that aren't ours.
    private static float OtherGaps(string text, float ownGap)
    {
        float total = -ownGap;
        foreach (Capture gap in _leadingGaps.Match(text).Groups[1].Captures)
            total += int.Parse(gap.Value);
        return total;
    }

    private static void ApplyToChatRow(ChatMessage chatMessage, UIChatMessage uiChatMessage, bool repaint)
    {
        var row = uiChatMessage?.VisualElement;
        if (row == null) return;

        string steamId = chatMessage?.SteamID?.ToString();
        bool show = Enabled && chatMessage != null && !chatMessage.IsSystem && !string.IsNullOrEmpty(steamId);
        Texture2D tex = show ? GetFlagFor(steamId) : null;
        var label = row as Label ?? row.Q<Label>();

        // No flag: chat shows nothing and the line keeps its normal indent.
        if (!show || tex == null)
        {
            HideFlagElement(row);
            RestoreRowPadding(row);
            if (label != null && chatMessage != null) SetGap(chatMessage, label, null, repaint);
            return;
        }

        float fontSize = label != null ? label.resolvedStyle.fontSize : 0f;
        float labelPadLeft = label != null ? label.resolvedStyle.paddingLeft : 0f;
        float labelPadTop = label != null ? label.resolvedStyle.paddingTop : 0f;
        if (float.IsNaN(labelPadLeft)) labelPadLeft = 0f;
        if (float.IsNaN(labelPadTop)) labelPadTop = 0f;
        float lineHeight = (fontSize > 0f && !float.IsNaN(fontSize) ? fontSize : 18f) * 1.25f;

        // Two layouts:
        //   * In-flow: another mod turned the label's parent into a horizontal
        //     row (LiveGradient splits the label into [tag, rest], and Companion
        //     3.0 put its match star before the label). The flag joins that row
        //     directly before the label, so anything those mods put first stays
        //     left of the flag.
        //   * Absolute: vanilla column row. The flag sits over a gap at the start
        //     of the text, or in left padding on the row if the gap is gone.
        var container = label?.parent;
        bool inFlow = label != null && container != null && container != row.parent
            && (container.style.flexDirection.value == FlexDirection.Row
                || container.resolvedStyle.flexDirection == FlexDirection.Row);

        var el = row.Q<VisualElement>(FlagElementName);
        VisualElement wantParent = inFlow ? container : row;
        if (el != null && el.parent != wantParent) el.RemoveFromHierarchy();
        if (inFlow)
        {
            el = GetOrCreateFlagElement(container, container.IndexOf(label));
            if (container.IndexOf(el) != container.IndexOf(label) - 1)
            {
                el.RemoveFromHierarchy();
                container.Insert(container.IndexOf(label), el);
            }
        }
        else
        {
            el = GetOrCreateFlagElement(row, 0);
        }
        SizeFlag(el, tex, fontSize, out float width, out float height);
        float top = labelPadTop + Mathf.Max(0f, (lineHeight - height) * 0.5f);

        if (inFlow)
        {
            RestoreRowPadding(row);
            SetGap(chatMessage, label, null, repaint);
            el.style.position = Position.Relative;
            el.style.left = StyleKeyword.Null;
            el.style.top = StyleKeyword.Null;
            // First text line, not the middle of a wrapped message.
            el.style.alignSelf = Align.FlexStart;
            el.style.marginTop = top;
            el.style.marginLeft = labelPadLeft;
            el.style.marginRight = 0f;
        }
        else
        {
            float gap = width + ChatFlagGap;
            float left = labelPadLeft;
            if (label != null && SetGap(chatMessage, label, $"<space={gap:0}px>", repaint))
            {
                RestoreRowPadding(row);
                // Where the text starts, wherever another mod has put the label.
                float labelLeft = label.ChangeCoordinatesTo(row, label.contentRect.position).x;
                if (!float.IsNaN(labelLeft)) left = labelLeft;
                left += OtherGaps(label.text, gap);
            }
            else
            {
                if (!_paddedRows.Contains(row))
                    _paddedRows.Add(row, row.style.paddingLeft);
                row.style.paddingLeft = gap;
            }

            el.style.position = Position.Absolute;
            el.style.alignSelf = StyleKeyword.Null;
            el.style.marginTop = StyleKeyword.Null;
            el.style.marginLeft = StyleKeyword.Null;
            el.style.marginRight = StyleKeyword.Null;
            el.style.left = left;
            el.style.top = top;
        }

        // Font size / padding are only resolved after the first layout pass,
        // and other mods may restructure the row after us; re-run once the
        // label has real geometry. Re-applying is idempotent.
        if (label != null && label.userData is not FlagLayoutHook)
        {
            label.userData ??= new FlagLayoutHook();
            if (label.userData is FlagLayoutHook)
            {
                int generation = _generation;
                void Reapply()
                {
                    if (generation != _generation || !Enabled) return;
                    ApplyToChatRow(chatMessage, uiChatMessage, repaint: false);
                }
                label.RegisterCallback<GeometryChangedEvent>(_ => Reapply());
                label.RegisterCallback<ChangeEvent<string>>(_ => Reapply());
            }
        }
    }

    private static void RestoreRowPadding(VisualElement row)
    {
        if (!_paddedRows.TryGet(row, out var original)) return;
        row.style.paddingLeft = original;
        _paddedRows.Remove(row);
    }

    private sealed class FlagLayoutHook { }

    [HarmonyPatch(typeof(UIChat), "UpdateChatMessageRow")]
    internal static class UIChat_UpdateChatMessageRow_Postfix
    {
        // On the method: Harmony drops a priority set on the class.
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ChatMessage chatMessage, UIChatMessage uiChatMessage)
        {
            try { ApplyToChatRow(chatMessage, uiChatMessage, repaint: true); }
            catch (Exception e) { Plugin.LogWarning("[PlayerFlags] chat row failed: " + e.Message); }
        }
    }

    // The game rewrites every line on each repaint. Putting the gap in with the prefix, after
    // every other mod's changes to it, keeps that text the same, so lines aren't laid out again.
    [HarmonyPatch(typeof(UIChat), "GetChatMessagePrefix")]
    internal static class UIChat_GetChatMessagePrefix_Postfix
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ChatMessage chatMessage, ref string __result)
        {
            if (chatMessage != null && _gapTags.TryGetValue(chatMessage, out string tag))
                __result = tag + __result;
        }
    }

    // -- Scoreboard ----------------------------------------------------

    private static void ApplyToScoreboard(UIScoreboard scoreboard)
    {
        if (_fiScoreboardRows?.GetValue(scoreboard) is not TableRows<Player> rows) return;
        bool enabled = Enabled;

        foreach (var player in PlayerRegistry.GetPlayers(false))
        {
            if (player == null || !rows.TryGetRow(player, out var row) || row == null) continue;
            var cell = row.Q<VisualElement>("Username");
            if (cell == null) continue;

            if (!enabled)
            {
                HideFlagElement(cell);
                continue;
            }

            var label = cell.Q<Label>("UsernameLabel");
            // Left of the supporter crown; fall back to the name if the crown is missing.
            var anchor = cell.Q<VisualElement>("SupporterIcon") ?? label;
            if (anchor != null && anchor.parent != cell) anchor = null;
            int index = anchor != null ? cell.IndexOf(anchor) : -1;
            var el = GetOrCreateFlagElement(cell, index);
            // Keep it directly before the anchor if something reordered the cell.
            if (anchor != null && cell.IndexOf(el) != cell.IndexOf(anchor) - 1)
            {
                el.RemoveFromHierarchy();
                cell.Insert(cell.IndexOf(anchor), el);
            }
            el.style.alignSelf = Align.Center;
            SizeFlag(el, GetFlagFor(player.SteamId), label != null ? label.resolvedStyle.fontSize : 0f, out _, out _);
            if (label != null) HookScoreboardResize(label, el, player);
        }
    }

    // The scoreboard's first Render runs before its styles resolve, so the
    // name label reports a smaller default font size and the flag came out
    // small until the next open. Re-size once the label has real geometry.
    // Keyed by label (rows are reused), holding the player it shows now.
    private static System.Runtime.CompilerServices.ConditionalWeakTable<Label, Player> _scoreboardHooks =
        new System.Runtime.CompilerServices.ConditionalWeakTable<Label, Player>();

    private static void HookScoreboardResize(Label label, VisualElement el, Player player)
    {
        bool hooked = _scoreboardHooks.TryGetValue(label, out _);
        _scoreboardHooks.Remove(label);
        _scoreboardHooks.Add(label, player);
        if (hooked) return;

        int generation = _generation;
        label.RegisterCallback<GeometryChangedEvent>(evt =>
        {
            try
            {
                if (generation != _generation) return;
                if (!Enabled || el.parent == null || el.style.display.value == DisplayStyle.None) return;
                if (!_scoreboardHooks.TryGetValue(label, out var p) || p == null) return;
                SizeFlag(el, GetFlagFor(p.SteamId), label.resolvedStyle.fontSize, out _, out _);
            }
            catch (Exception e) { Plugin.LogWarning("[PlayerFlags] scoreboard resize failed: " + e.Message); }
        });
    }

    [HarmonyPatch(typeof(UIScoreboard), "Render")]
    internal static class UIScoreboard_Render_Postfix
    {
        private static void Postfix(UIScoreboard __instance)
        {
            try { ApplyToScoreboard(__instance); }
            catch (Exception e) { Plugin.LogWarning("[PlayerFlags] scoreboard failed: " + e.Message); }
        }
    }

    // -- Teardown ------------------------------------------------------

    // Plugin-disable revert: removes every flag element from chat and the scoreboard,
    // restores the left padding of the chat rows we indented, retires the layout callbacks
    // and drops the caches. A later re-enable starts from empty tables and re-hooks.
    public static void Teardown()
    {
        _generation++;

        try
        {
            var chat = ChatViewLocator.Chat;
            foreach (var message in ChatViewLocator.Rows(chat))
            {
                var row = message?.VisualElement;
                if (row == null) continue;
                RestoreRowPadding(row);
                if (message.ChatMessage != null && row.Q<Label>() is Label text)
                    SetGap(message.ChatMessage, text, null, repaint: false);
                foreach (var label in row.Query<Label>().ToList())
                {
                    if (label.userData is FlagLayoutHook) label.userData = null;
                }
            }
            RemoveFlagElements(chat != null ? chat.View : null);
        }
        catch (Exception e) { Plugin.LogWarning("[PlayerFlags] chat teardown failed: " + e.Message); }

        try
        {
            var scoreboard = UnityEngine.Object.FindAnyObjectByType<UIScoreboard>(FindObjectsInactive.Include);
            RemoveFlagElements(scoreboard != null ? scoreboard.View : null);
        }
        catch (Exception e) { Plugin.LogWarning("[PlayerFlags] scoreboard teardown failed: " + e.Message); }

        _paddedRows = new ConditionalWeakTableBox();
        _gapTags = new ConditionalWeakTable<ChatMessage, string>();
        _scoreboardHooks = new System.Runtime.CompilerServices.ConditionalWeakTable<Label, Player>();
        _lastKnownFlag.Clear();
        _textures = null;
    }

    private static void RemoveFlagElements(VisualElement root)
    {
        if (root == null) return;
        foreach (var el in root.Query<VisualElement>(FlagElementName).ToList())
            el.RemoveFromHierarchy();
    }

    // -- Settings hook -------------------------------------------------

    // Repaint chat and scoreboard after the toggle flips.
    public static void Refresh()
    {
        try
        {
            ChatViewLocator.MarkDirty(ChatViewLocator.Chat);
            var scoreboard = UnityEngine.Object.FindAnyObjectByType<UIScoreboard>(FindObjectsInactive.Include);
            if (scoreboard != null) _miMarkDirty?.Invoke(scoreboard, null);
        }
        catch (Exception e) { Plugin.LogWarning("[PlayerFlags] refresh failed: " + e.Message); }
    }

    // ConditionalWeakTable needs a reference type value; box the StyleLength.
    private sealed class ConditionalWeakTableBox
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, Box> _table =
            new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, Box>();

        private sealed class Box { public StyleLength Value; }

        public bool Contains(VisualElement key) => _table.TryGetValue(key, out _);

        public void Add(VisualElement key, StyleLength value) => _table.Add(key, new Box { Value = value });

        public bool TryGet(VisualElement key, out StyleLength value)
        {
            if (_table.TryGetValue(key, out var box)) { value = box.Value; return true; }
            value = default;
            return false;
        }

        public void Remove(VisualElement key) => _table.Remove(key);
    }
}
