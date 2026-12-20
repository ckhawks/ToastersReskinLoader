// UiTextShadow — applies a UI Toolkit text-shadow to every
// `TextElement` (the base class for `Label` AND the text-bearing parts
// of `TextField`) under a curated set of in-game UI views.
//
// Scope is intentionally limited to gameplay HUD overlays so menu /
// popup text (Pause Menu, Settings, Mods, Server Browser, popups,
// etc.) stays at vanilla styling. The whitelist:
//
//     UIGameState        — top score / period / clock
//     UIChat             — chat messages + the text-input cursor
//     UIScoreboard       — hold-to-view player list
//     UIHUD              — speed indicator + stamina
//     UIAnnouncements    — goal / assist banner
//     UIUsernames        — floating nameplate text
//
// The minimap is deliberately NOT in this list: its only text is the
// per-player jersey numbers, and a drop-shadow on those little glyphs
// reads as muddy rather than crisp.
//
// Each is found as a component on the UIManager GameObject (b1494: the
// views are no longer UIManager fields), then we walk that view's root
// once for all current TextElements and register a GeometryChangedEvent re-walk callback so labels that
// mount lazily (per-chat message, per-goal banner, etc.) also pick up
// the shadow.
//
// Gated by `cfg.enableUiTextShadow`. `RefreshForCurrentState()` is
// called from the QoL toggle handler so flips re-walk every whitelisted
// view immediately.

using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class UiTextShadow
{
    // CSS analogue: text-shadow: 1px 1px 2px rgba(0,0,0,0.85).
    private static readonly TextShadow ShadowOn = new TextShadow
    {
        offset = new Vector2(1f, 1f),
        blurRadius = 2f,
        color = new Color(0f, 0f, 0f, 0.85f),
    };

    // View types to walk. Anything not in this list (menus, popups, the
    // matchmaking panel etc.) stays at vanilla shadowing.
    private static readonly Type[] InGameViewTypes =
    {
        typeof(UIGameState),
        typeof(UIChat),
        typeof(UIScoreboard),
        typeof(UIHUD),
        typeof(UIAnnouncements),
        typeof(UIUsernames),
    };

    private static bool Enabled => Settings.Current?.enableUiTextShadow ?? true;

    public static void Initialize()
    {
        try { ApplyAcrossAllInGameViews(); }
        catch (Exception e) { Plugin.LogError("[QoL] UiTextShadow init failed: " + e); }
    }

    // Called from InterfaceSection on toggle flip.
    public static void RefreshForCurrentState()
    {
        try { ApplyAcrossAllInGameViews(); }
        catch (Exception e) { Plugin.LogWarning("[QoL] UiTextShadow refresh failed: " + e.Message); }
    }

    // Apply (or clear) the shadow on a single subtree on demand. For
    // elements created lazily AFTER the per-view walk — e.g. the chat
    // input's "[TEAM]" label, which BaseField only instantiates the first
    // time a non-empty label is set, and which no chat-root
    // GeometryChanged necessarily covers (adding it doesn't resize the
    // root). Honors the on/off state like the regular walk.
    internal static void ApplyToSubtree(VisualElement root)
    {
        if (root == null) return;
        try { WalkAndApply(root); }
        catch (Exception e) { Plugin.LogWarning("[QoL] UiTextShadow ApplyToSubtree failed: " + e.Message); }
    }

    // Plugin-disable revert: unhooks the per-view re-walk and clears the inline shadow we
    // set on every text element in the whitelisted views (the game sets none inline).
    public static void Teardown()
    {
        var ui = GameSingleton<UIManager>.Instance;
        if (ui == null) return;
        foreach (var viewType in InGameViewTypes)
        {
            try
            {
                var view = ui.GetComponent(viewType) as UIView;
                var root = view != null ? view.View : null;
                if (root == null) continue;
                root.UnregisterCallback<GeometryChangedEvent>(OnRootGeometry);
                foreach (var te in root.Query<TextElement>().Build())
                {
                    StyleTextShadow cur = te.style.textShadow;
                    if (cur.keyword == StyleKeyword.Undefined && cur.value.Equals(ShadowOn))
                        te.style.textShadow = StyleKeyword.Null;
                }
            }
            catch (Exception e) { Plugin.LogWarning("[QoL] UiTextShadow teardown failed: " + e.Message); }
        }
    }

    // Catch any in-game view that becomes visible after our initial
    // walk. b1494 has no UIView.Show: UIManager calls the internal,
    // non-virtual UIView.ApplyVisibility on every view every frame, and it
    // flips IsVisible when ShouldBeVisible changes. Detect the hidden ->
    // visible edge and filter by the concrete type. This also covers a UI
    // reload, since Attach resets IsVisible to false on the new root.
    [HarmonyPatch(typeof(UIView), "ApplyVisibility")]
    private static class UIView_ApplyVisibility_Patch
    {
        [HarmonyPrefix]
        private static void Prefix(UIView __instance, out bool __state)
        {
            __state = __instance.IsVisible;
        }

        [HarmonyPostfix]
        private static void Postfix(UIView __instance, bool __state)
        {
            if (__state || !__instance.IsVisible) return;
            if (!IsInGameView(__instance)) return;
            try
            {
                var root = __instance.View;
                if (root != null)
                {
                    WalkAndApply(root);
                    HookGeometryRewalk(root);
                }
            }
            catch { }
        }
    }

    // GeometryChangedEvent re-walks miss some chat messages in
    // practice (the new child's geometry can land between events).
    // Walk each chat row whenever vanilla paints it so the shadow lands on
    // every label consistently. b1494: UIChat.AddChatMessage is gone; rows
    // are painted by the private UpdateChatMessageRow on each chat Render.
    [HarmonyPatch(typeof(UIChat), "UpdateChatMessageRow")]
    private static class UIChat_UpdateChatMessageRow_Postfix
    {
        [HarmonyPostfix]
        private static void Postfix(UIChatMessage uiChatMessage)
        {
            if (!Enabled || uiChatMessage == null) return;
            try
            {
                var root = uiChatMessage.VisualElement;
                if (root != null) WalkAndApply(root);
            }
            catch { }
        }
    }

    // ─────────────────────────── helpers ──────────────────────────────────

    private static bool IsInGameView(UIView v)
    {
        string name = v.GetType().Name;
        switch (name)
        {
            case "UIGameState":
            case "UIChat":
            case "UIScoreboard":
            case "UIHUD":
            case "UIAnnouncements":
            case "UIUsernames":
                return true;
            default:
                return false;
        }
    }

    private static void ApplyAcrossAllInGameViews()
    {
        var ui = GameSingleton<UIManager>.Instance;
        if (ui == null) return;
        foreach (var viewType in InGameViewTypes)
        {
            var view = ui.GetComponent(viewType) as UIView;
            if (view == null) continue;
            var root = view.View;
            if (root == null) continue;
            WalkAndApply(root);
            HookGeometryRewalk(root);
        }
    }

    private static void HookGeometryRewalk(VisualElement root)
    {
        // Re-register every call so we know we're hooked exactly once
        // per root — register without an unregister is harmless but
        // could stack if the same root mounted twice somehow.
        root.UnregisterCallback<GeometryChangedEvent>(OnRootGeometry);
        root.RegisterCallback<GeometryChangedEvent>(OnRootGeometry);
    }

    private static void OnRootGeometry(GeometryChangedEvent evt)
    {
        // When the feature is off there's nothing to add on a geometry
        // change — the one-time clear is handled by RefreshForCurrentState.
        // Bail before the (not-free) TextElement subtree query rather than
        // walk + write Null forever after the first disable.
        if (!Enabled) return;
        if (evt.target is VisualElement ve) WalkAndApply(ve);
    }

    private static void WalkAndApply(VisualElement root)
    {
        bool on = Enabled;
        // TextElement is the base class for Label + the text content
        // of TextField, so one query covers every shadowable element
        // inside the in-game views.
        foreach (var te in root.Query<TextElement>().Build())
        {
            try
            {
                // Assigning style.textShadow always marks the element dirty
                // even when the value is unchanged, which churns layout on
                // the frequent GeometryChanged re-walks (chat especially).
                // Only write when our inline value actually differs.
                // (resolvedStyle doesn't expose textShadow, so we compare
                // against the inline style we previously set.)
                StyleTextShadow cur = te.style.textShadow;
                if (on)
                {
                    bool alreadyOn = cur.keyword == StyleKeyword.Undefined
                                     && cur.value.Equals(ShadowOn);
                    if (!alreadyOn) te.style.textShadow = ShadowOn;
                }
                else if (cur.keyword != StyleKeyword.Null)
                {
                    te.style.textShadow = StyleKeyword.Null;
                }
            }
            catch { }
        }
    }
}
