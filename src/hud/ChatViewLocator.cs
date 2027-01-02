// b1494 removed UIManager.Chat and UIChat's public message list. This finds the chat view
// and reads its rows (UIChat.chatMessageRows, a KeyedElementList keyed by ChatMessage).

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ToasterReskinLoader.hud;

internal static class ChatViewLocator
{
    private static UIChat _chat;

    private static readonly FieldInfo _fiRows = AccessTools.Field(typeof(UIChat), "chatMessageRows");
    private static readonly MethodInfo _miMarkDirty = AccessTools.Method(typeof(UIView), "MarkDirty");

    // The chat view, or null before the scene has one.
    public static UIChat Chat
    {
        get
        {
            if (_chat == null)
                _chat = UnityEngine.Object.FindAnyObjectByType<UIChat>(FindObjectsInactive.Include);
            return _chat;
        }
    }

    // Forgets the cached chat view (plugin disable), so a re-enable looks it up fresh.
    public static void Reset()
    {
        _chat = null;
    }

    // Called from the UIChat.Initialize postfix so the lookup never has to scan.
    public static void Remember(UIChat chat)
    {
        if (chat != null) _chat = chat;
    }

    // The chat's current message rows, in no particular order. Empty if not initialized.
    public static IReadOnlyCollection<UIChatMessage> Rows(UIChat chat)
    {
        if (chat == null) return Array.Empty<UIChatMessage>();
        if (_fiRows?.GetValue(chat) is not KeyedElementList<ChatMessage, UIChatMessage> rows)
            return Array.Empty<UIChatMessage>();
        var list = new List<UIChatMessage>(rows.Count);
        foreach (var pair in rows)
            list.Add(pair.Value);
        return list;
    }

    // Asks the chat to repaint its rows from their content on its next render.
    public static void MarkDirty(UIChat chat)
    {
        if (chat == null) return;
        try { _miMarkDirty?.Invoke(chat, null); }
        catch (Exception e) { Plugin.LogWarning("[Chat] MarkDirty failed: " + e.Message); }
    }
}
