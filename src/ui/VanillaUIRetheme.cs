// VanillaUIRetheme — restyles the dropdown popover (the menu that appears on
// click) with a 2px white border and a faint divider between items, matching
// the treatment TRL uses for its own dropdowns in UITools.StylePopover.
//
// Note (B1117): the game reworked its UI theme to increase input-field contrast
// and restyle dropdowns/scrollbars, so the old global background recolor (which
// forced #262626 onto every Toggle / TextField / DropdownField / Slider) was
// removed — it clobbered the new native look. What remains is the popover border/
// divider (native doesn't do that) plus RecolorTree(), a targeted helper that
// still darkens TRL's OWN injected controls (BetterFriendsList, ModMenuEnhancer).
//
// True runtime USS injection isn't possible from a plugin (StyleSheet is an
// Editor-built asset), so this hooks UIDocument.OnEnable and a per-root
// GeometryChangedEvent to catch dropdowns added lazily.
//
// b1494: the game UI is no longer a UIDocument. UIManager renders through a
// PanelRenderer and exposes its root as UIManager.RootVisualElement, which is
// null until the first UIReady and replaced on every UI reload, so that root is
// hooked on enable (if ready) and again on each UIReady.

using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.ui;

public static class VanillaUIRetheme
{
    // 0x262626 → 38/255 ≈ 0.1490196. Used only by RecolorTree() to darken TRL's
    // own injected controls (no longer applied globally to native elements).
    private static readonly Color DarkBg = new Color(38f / 255f, 38f / 255f, 38f / 255f);

    // Inner-element selectors whose background we override. The "fill" lives
    // on these inner elements (not the outer wrapper) in UI Toolkit's theme.
    private static readonly string[] TargetClasses =
    {
        "unity-base-text-field__input",      // TextField, IntegerField, FloatField inputs
        "unity-toggle__input",               // Toggle (checkbox) box
        "unity-base-popup-field__input",     // DropdownField / EnumField / PopupField input
        "unity-base-slider__tracker",        // Slider bar background
    };

    private const string PopoverHookedClass = "trl-vanilla-popover-hooked";

    private static bool active;
    private static readonly HashSet<VisualElement> hookedRoots = new();

    public static void Enable()
    {
        if (active) return;
        active = true;

        foreach (var doc in UnityEngine.Object.FindObjectsByType<UIDocument>())
            HookDocument(doc);

        EventManager.Subscribe<UIReady>(OnUIReady);
        HookRoot(GameSingleton<UIManager>.Instance?.RootVisualElement);

        Plugin.Log("[VanillaUIRetheme] Enabled");
    }

    public static void Disable()
    {
        if (!active) return;
        active = false;

        EventManager.Unsubscribe<UIReady>(OnUIReady);

        foreach (var root in hookedRoots)
        {
            if (root == null) continue;
            try
            {
                root.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            }
            catch (Exception e) { Plugin.LogError($"[VanillaUIRetheme] Revert failed: {e}"); }
        }
        hookedRoots.Clear();
        UnhookPopoverFields();

        Plugin.Log("[VanillaUIRetheme] Disabled");
    }

    [HarmonyPatch(typeof(UIDocument), "OnEnable")]
    public static class UIDocumentOnEnablePatch
    {
        [HarmonyPostfix]
        public static void Postfix(UIDocument __instance)
        {
            if (!active) return;
            HookDocument(__instance);
        }
    }

    private static void OnUIReady(UIReady message)
    {
        if (!active) return;
        HookRoot(GameSingleton<UIManager>.Instance?.RootVisualElement);
    }

    private static void HookDocument(UIDocument doc)
    {
        if (doc == null) return;
        HookRoot(doc.rootVisualElement);
    }

    private static void HookRoot(VisualElement root)
    {
        if (root == null || !hookedRoots.Add(root)) return;

        // A new root usually means a UI reload; forget fields left behind in the old tree
        // so the map doesn't keep discarded trees alive.
        var detached = new List<VisualElement>();
        foreach (var field in hookedFields.Keys)
            if (field.panel == null) detached.Add(field);
        foreach (var field in detached)
            hookedFields.Remove(field);

        root.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
        HookPopoverFields(root);
    }

    private static void OnGeometryChanged(GeometryChangedEvent evt)
    {
        if (!active) return;
        if (evt.target is VisualElement ve)
        {
            HookPopoverFields(ve);
        }
    }

    // Public so other callers (e.g. controls we inject after the panel's geometry
    // change already fired) can re-apply the dark background on demand.
    public static void RecolorTree(VisualElement root)
    {
        if (root != null) Recolor(root, DarkBg);
    }

    private static void Recolor(VisualElement root, Color color)
    {
        var sc = new StyleColor(color);
        foreach (var cls in TargetClasses)
        {
            foreach (var ve in root.Query(className: cls).Build())
            {
                if (IsInsideChat(ve)) continue;
                ve.style.backgroundColor = sc;
            }
        }
    }

    // The in-game chat input is intentionally a light-gray transparent box —
    // skip any element whose ancestor is UIChat's "ChatView" root.
    private static bool IsInsideChat(VisualElement ve)
    {
        for (var cur = ve; cur != null; cur = cur.parent)
        {
            if (cur.name == "ChatView") return true;
        }
        return false;
    }

    // ── Popover (dropdown menu) styling ──────────────────────────────────────
    //
    // The popover is added to the panel's visual tree only after the user
    // clicks the popup field, so we can't style it up-front. Instead, hook a
    // MouseDownEvent on each popup field; on click, schedule a one-frame-later
    // pass that finds .unity-base-dropdown in the panel and restyles it.

    private static void HookPopoverFields(VisualElement root)
    {
        foreach (var field in root.Query(className: "unity-base-popup-field").Build())
        {
            if (field.ClassListContains(PopoverHookedClass)) continue;
            field.AddToClassList(PopoverHookedClass);

            var popupField = field; // capture for closure
            EventCallback<MouseDownEvent> onMouseDown = _ =>
            {
                if (!active) return;
                popupField.schedule.Execute(() =>
                {
                    if (!active) return;
                    StylePopover(popupField);
                }).ExecuteLater(2);
            };
            popupField.RegisterCallback(onMouseDown);
            hookedFields[popupField] = onMouseDown;
        }
    }

    // Every popup field we hooked, with its callback, so Disable can take the hook and the
    // marker class back off. Fields from a discarded UI tree are just dropped with the map.
    private static readonly Dictionary<VisualElement, EventCallback<MouseDownEvent>> hookedFields = new();

    private static void UnhookPopoverFields()
    {
        foreach (var pair in hookedFields)
        {
            try
            {
                pair.Key.UnregisterCallback(pair.Value);
                pair.Key.RemoveFromClassList(PopoverHookedClass);
            }
            catch (Exception e) { Plugin.LogError($"[VanillaUIRetheme] Unhook failed: {e}"); }
        }
        hookedFields.Clear();
    }

    // Plugin-disable entry point. Same as Disable; named for symmetry with the other
    // teardown hooks.
    public static void Teardown() => Disable();

    private static void StylePopover(VisualElement popupField)
    {
        var panelRoot = popupField.panel?.visualTree;
        if (panelRoot == null) return;

        var dropdown = panelRoot.Q(className: "unity-base-dropdown");
        if (dropdown == null) return;

        var containerInner = dropdown.Q(className: "unity-base-dropdown__container-inner");
        if (containerInner != null)
        {
            containerInner.style.backgroundColor = new Color(47f / 255f, 47f / 255f, 47f / 255f, 0.95f);
            containerInner.style.borderTopWidth = 2;
            containerInner.style.borderBottomWidth = 2;
            containerInner.style.borderLeftWidth = 2;
            containerInner.style.borderRightWidth = 2;
            containerInner.style.borderTopColor = Color.white;
            containerInner.style.borderBottomColor = Color.white;
            containerInner.style.borderLeftColor = Color.white;
            containerInner.style.borderRightColor = Color.white;
        }

        foreach (var item in dropdown.Query(className: "unity-base-dropdown__item").Build())
        {
            item.style.backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.8f);
            item.style.borderBottomWidth = 1;
            item.style.borderBottomColor = new Color(0.3f, 0.3f, 0.3f, 0.5f);
            item.style.paddingTop = 4;
            item.style.paddingBottom = 4;
            item.style.paddingLeft = 12;
            item.style.paddingRight = 12;
            item.style.minHeight = 24;

            var capturedItem = item;
            capturedItem.RegisterCallback<MouseEnterEvent>(_ =>
            {
                capturedItem.style.backgroundColor = Color.white;
                var lbl = capturedItem.Q<Label>(className: "unity-base-dropdown__label");
                if (lbl != null) lbl.style.color = Color.black;
            });
            capturedItem.RegisterCallback<MouseLeaveEvent>(_ =>
            {
                capturedItem.style.backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.8f);
                var lbl = capturedItem.Q<Label>(className: "unity-base-dropdown__label");
                if (lbl != null) lbl.style.color = new Color(0.9f, 0.9f, 0.9f, 1f);
            });

            var label = item.Q<Label>(className: "unity-base-dropdown__label");
            if (label != null)
            {
                label.style.color = new Color(0.9f, 0.9f, 0.9f, 1f);
                label.style.fontSize = 14;
            }
        }
    }
}
