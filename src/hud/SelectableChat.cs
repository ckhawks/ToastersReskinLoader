// Drag-selectable chat text + left-click-copy.
//
// UI Toolkit's TextElement (Label's base) supports selection via the
// `selection` interface (Unity 2023+). Enabling `isSelectable` lets the user
// drag-highlight chat text. We also keep a left-click handler that copies the
// line's plain text to the system clipboard. Right-click is intentionally
// NOT handled so the game's built-in right-click behavior is preserved.
//
// PickingMode.Ignore on an ancestor does NOT block picking on descendants in
// UIToolkit — only the label itself needs pickingMode=Position to receive
// pointer events, so no ancestor walk is required.

using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class SelectableChat
{
    private static bool Enabled =>
        Settings.Current?.enableChatDragSelect ?? true;

    // b1494 removed UIChat.AddChatMessage; every chat row is built by CreateChatMessageRow.
    // The row isn't in the message list yet and its label text is written right after, so
    // the copy handler reads the text when clicked.
    [HarmonyPatch(typeof(UIChat), "CreateChatMessageRow")]
    private static class Chat_MakeSelectable_Postfix
    {
        private static void Postfix(UIChatMessage __result)
        {
            if (!Enabled) return;
            try
            {
                var child = __result?.VisualElement;
                if (child == null) return;

                child.pickingMode = PickingMode.Position;

                var labels = child.Query<Label>().ToList();
                foreach (var lbl in labels)
                {
                    lbl.focusable = true;
                    lbl.pickingMode = PickingMode.Position;
                    try
                    {
                        lbl.selection.isSelectable = true;
                        lbl.selection.doubleClickSelectsWord = true;
                        lbl.selection.tripleClickSelectsLine = true;
                    }
                    catch { }

                    // Left-click copies the whole message line. Right-click
                    // is left alone so the game's own context behavior runs.
                    // A static callback so Teardown can unregister it.
                    lbl.RegisterCallback(CopyOnPointerDown);
                }
            }
            catch (Exception e) { Debug.LogWarning("[QoL] selection-enable failed: " + e.Message); }
        }
    }

    private static readonly EventCallback<PointerDownEvent> CopyOnPointerDown = OnLabelPointerDown;

    private static void OnLabelPointerDown(PointerDownEvent evt)
    {
        try
        {
            if (evt.button != 0) return;
            if (evt.currentTarget is not Label copyTarget) return;
            GUIUtility.systemCopyBuffer = StripRichText(
                ToasterReskinLoader.emotes.EmoteChat.ForCopy(copyTarget, copyTarget.text ?? ""));
            evt.StopPropagation();
        }
        catch { }
    }

    // Plugin-disable revert for the chat rows that exist now: drop the copy handler and
    // turn text selection back off. The game makes the labels focusable and pickable
    // itself (UIChat.CreateChatMessageRow), so those stay.
    public static void Teardown()
    {
        try
        {
            foreach (var message in ChatViewLocator.Rows(ChatViewLocator.Chat))
            {
                var row = message?.VisualElement;
                if (row == null) continue;
                foreach (var lbl in row.Query<Label>().ToList())
                {
                    lbl.UnregisterCallback(CopyOnPointerDown);
                    try { lbl.selection.isSelectable = false; }
                    catch { }
                }
            }
        }
        catch (Exception e) { Debug.LogWarning("[QoL] selectable-chat teardown failed: " + e.Message); }
    }

    private static string StripRichText(string s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        // Quick and good-enough: drop everything inside <...> tags.
        var sb = new System.Text.StringBuilder(s.Length);
        bool inTag = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '<') { inTag = true; continue; }
            if (c == '>') { inTag = false; continue; }
            if (!inTag) sb.Append(c);
        }
        return sb.ToString();
    }
}
