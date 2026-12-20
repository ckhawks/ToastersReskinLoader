// Position of the base-game vote popups (UIVotes).
//
// Vanilla pins #Votes at a fixed top of $chatHeight + $gapSm, so TRL's Chat Height
// slider makes the chat run over them. By default this follows the chat's real
// bottom edge (re-applied on chat geometry changes). With "Place votes below chat"
// off, the user's X/Y percent sliders place it anywhere; the box is shifted by the
// same percent of its own size so 0..100 always stays on screen.
//
// While "Hide when inactive" collapses the chat (display:none), the last known
// chat bottom is kept so the votes don't jump up and down with chat activity.

using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;
using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class VotesPosition
{
    // Vanilla's $gapSm between the chat and the votes.
    private const float GapBelowChat = 16f;

    private static VisualElement _votes;
    private static VisualElement _watchedChat;
    private static float? _lastChatBottom;

    [HarmonyPatch(typeof(UIVotes), "Initialize")]
    private static class Patch_Initialize
    {
        private static void Postfix(UIVotes __instance)
        {
            try
            {
                _votes = __instance.View?.Q<VisualElement>("Votes");
                Apply();
            }
            catch (Exception e)
            {
                Plugin.LogWarning("[Votes] Position init failed: " + e.Message);
            }
        }
    }

    // Plugin-disable revert: stops following the chat and hands the votes box's left /
    // top / translate back to the game's USS (the game sets none of them inline).
    public static void Teardown()
    {
        try
        {
            _watchedChat?.UnregisterCallback<GeometryChangedEvent>(OnChatGeometryChanged);
        }
        catch (Exception e) { Plugin.LogWarning("[Votes] Unhooking chat failed: " + e.Message); }

        try
        {
            var votes = GetVotes();
            if (votes != null)
            {
                votes.style.left = StyleKeyword.Null;
                votes.style.top = StyleKeyword.Null;
                votes.style.translate = StyleKeyword.Null;
            }
        }
        catch (Exception e) { Plugin.LogWarning("[Votes] Reverting position failed: " + e.Message); }

        _votes = null;
        _watchedChat = null;
        _lastChatBottom = null;
    }

    // Called on settings change and after the chat UI is (re)built.
    public static void Apply()
    {
        try
        {
            WatchChat();

            var votes = GetVotes();
            if (votes == null) return;

            var cfg = Settings.Current;
            if (cfg == null || cfg.votesBelowChat)
                ApplyBelowChat(votes);
            else
                ApplyCustom(votes, cfg.votesX, cfg.votesY);
        }
        catch (Exception e)
        {
            Plugin.LogWarning("[Votes] Applying position failed: " + e.Message);
        }
    }

    private static VisualElement GetVotes()
    {
        if (_votes != null && _votes.panel != null) return _votes;
        var view = UnityEngine.Object.FindAnyObjectByType<UIVotes>(FindObjectsInactive.Include);
        _votes = view?.View?.Q<VisualElement>("Votes");
        return _votes;
    }

    private static VisualElement GetChatContainer()
    {
        var chat = ChatViewLocator.Chat;
        if (chat == null) return null;
        return AccessTools.Field(typeof(UIChat), "chat")?.GetValue(chat) as VisualElement;
    }

    private static void WatchChat()
    {
        var chat = GetChatContainer();
        if (chat == null || chat == _watchedChat) return;
        _watchedChat?.UnregisterCallback<GeometryChangedEvent>(OnChatGeometryChanged);
        _watchedChat = chat;
        _lastChatBottom = null;
        chat.RegisterCallback<GeometryChangedEvent>(OnChatGeometryChanged);
    }

    private static void OnChatGeometryChanged(GeometryChangedEvent evt)
    {
        var cfg = Settings.Current;
        if (cfg != null && !cfg.votesBelowChat) return;
        var votes = GetVotes();
        if (votes != null) ApplyBelowChat(votes);
    }

    private static void ApplyBelowChat(VisualElement votes)
    {
        votes.style.left = StyleKeyword.Null;
        votes.style.translate = StyleKeyword.Null;

        var chat = _watchedChat;
        var parent = votes.parent;
        bool chatShown = chat != null
            && chat.panel != null
            && chat.panel == votes.panel
            && chat.resolvedStyle.display != DisplayStyle.None
            && chat.layout.height > 0f
            && !float.IsNaN(chat.layout.height);

        if (chatShown && parent != null)
        {
            float bottom = parent.WorldToLocal(new Vector2(0f, chat.worldBound.yMax)).y;
            // Absolute offsets are measured from inside the parent's border.
            _lastChatBottom = bottom - parent.resolvedStyle.borderTopWidth;
        }

        votes.style.top = _lastChatBottom.HasValue
            ? new StyleLength(_lastChatBottom.Value + GapBelowChat)
            : new StyleLength(StyleKeyword.Null);
    }

    private static void ApplyCustom(VisualElement votes, float x, float y)
    {
        x = Mathf.Clamp(x, 0f, 100f);
        y = Mathf.Clamp(y, 0f, 100f);
        votes.style.left = new StyleLength(new Length(x, LengthUnit.Percent));
        votes.style.top = new StyleLength(new Length(y, LengthUnit.Percent));
        votes.style.translate = new StyleTranslate(new Translate(
            new Length(-x, LengthUnit.Percent),
            new Length(-y, LengthUnit.Percent)));
    }
}
