using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using ToasterReskinLoader.core;
using ToasterReskinLoader.hud;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.emotes;

// Chat side of emotes. A message's :name: codes resolve for its sender (server set first,
// then the sender's personal set), so CreateChatMessageRow records who sent the message being
// formatted. Each message keeps its raw text so it can be re-rendered when a sender's set
// arrives after the message did, and so copying a line gives back the typed :name: codes.
//
// b1494's UIChat keeps the parsed content on the row (UIChatMessage.Content) and rewrites the
// label from it on every render, so a re-render changes the row's Content, not just the label.
//
// Records live as long as their label does, because they are also how EmoteFeed knows which
// emotes are still on screen: an emote in any live line must keep its atlas cell.
public static class EmoteChat
{
    static readonly Regex spriteIdPattern = new Regex(@"name=""e(\d+)""", RegexOptions.Compiled);

    class Record
    {
        public UIChatMessage Row;
        public Label Label;
        public ScrollView ScrollView;
        public string Sender;
        public string Raw;
        public string Formatted;
        public List<string> Ids = new List<string>();
    }

    static List<string> IdsIn(string formatted)
    {
        var ids = new List<string>();
        foreach (Match m in spriteIdPattern.Matches(formatted))
        {
            ids.Add(m.Groups[1].Value);
        }
        return ids;
    }

    static void Prune()
    {
        for (LinkedListNode<Record> node = records.First; node != null;)
        {
            LinkedListNode<Record> next = node.Next;
            if (node.Value.Label.panel == null)
            {
                records.Remove(node);
            }
            node = next;
        }
    }

    // Emotes shown by any chat line that still exists.
    public static void CollectReferenced(HashSet<string> ids)
    {
        Prune();
        foreach (Record record in records)
        {
            ids.UnionWith(record.Ids);
        }
    }

    // Below this a line is effectively gone, whatever the fade settings.
    const float HIDDEN_OPACITY = 0.05f;

    // Opacity the line is actually drawn at: its own times every ancestor's, or 0 when it or
    // anything above it is display: none (e.g. "Hide when inactive" collapsing the chat).
    // Catches both the vanilla partial fade and mods that fade old lines out entirely.
    static float DrawnOpacity(VisualElement element)
    {
        float opacity = 1f;
        for (VisualElement e = element; e != null; e = e.parent)
        {
            IResolvedStyle style = e.resolvedStyle;
            if (style.display == DisplayStyle.None)
            {
                return 0f;
            }
            opacity *= style.opacity;
        }
        return opacity;
    }

    // Emotes in chat lines that can be seen right now: not hidden or faded to nothing, not
    // scrolled away. Lines faded but still readable keep animating unless the user opts out.
    public static void CollectVisible(HashSet<string> ids)
    {
        bool pauseFaded = Settings.Current?.pauseEmotesWhenChatFaded ?? false;
        foreach (Record record in records)
        {
            if (record.Ids.Count == 0 || record.Label.panel == null)
            {
                continue;
            }
            float opacity = DrawnOpacity(record.Label);
            if (opacity <= HIDDEN_OPACITY)
            {
                continue;
            }
            if (pauseFaded && record.Label.ClassListContains("blurred") && opacity < 0.99f)
            {
                continue;
            }
            VisualElement viewport = record.ScrollView?.contentViewport;
            if (viewport != null && !viewport.worldBound.Overlaps(record.Label.worldBound))
            {
                continue;
            }
            ids.UnionWith(record.Ids);
        }
    }

    // Set by the CreateChatMessageRow prefix for the duration of that call.
    static string currentSender;
    static string currentRaw;
    static string currentFormatted;

    static readonly LinkedList<Record> records = new LinkedList<Record>();

    public static void Setup()
    {
        EmoteFeed.SetsChanged += OnSetsChanged;
    }

    // Puts every tracked chat line back to the text vanilla parsed (its
    // :name: codes instead of our <sprite> tags), so lines already in chat
    // don't point at the sprite asset EmoteRuntime.Teardown is about to
    // destroy. Must run before the atlas is destroyed. Idempotent.
    public static void Teardown()
    {
        EmoteFeed.SetsChanged -= OnSetsChanged;
        bool changed = false;
        foreach (Record record in records)
        {
            try
            {
                changed |= RestoreRaw(record);
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Emotes] Restoring a chat line failed: {e.Message}");
            }
        }
        records.Clear();
        currentSender = currentRaw = currentFormatted = null;
        if (changed)
        {
            try
            {
                ChatViewLocator.MarkDirty(ChatViewLocator.Chat);
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Emotes] Chat repaint after restore failed: {e.Message}");
            }
        }
    }

    // The reverse of Rerender: swaps our formatted tail of the row's Content
    // and of the label back to the raw parsed text.
    static bool RestoreRaw(Record record)
    {
        if (record.Formatted == null || record.Raw == null || record.Formatted == record.Raw)
        {
            return false;
        }
        bool changed = false;
        string content = record.Row?.Content;
        if (content != null && content.EndsWith(record.Formatted, StringComparison.Ordinal))
        {
            record.Row.Content = content.Substring(0, content.Length - record.Formatted.Length) + record.Raw;
            changed = true;
        }
        string text = record.Label?.text;
        if (text != null && text.EndsWith(record.Formatted, StringComparison.Ordinal))
        {
            record.Label.text = text.Substring(0, text.Length - record.Formatted.Length) + record.Raw;
            changed = true;
        }
        return changed;
    }

    static string Format(string sender, string raw)
    {
        EmoteFeed feed = EmoteFeed.Instance;
        EmoteAtlas atlas = EmoteRuntime.Atlas;
        if (feed == null || atlas == null)
        {
            return raw;
        }
        return ChatEmoteFormatter.Format(raw, name =>
        {
            EmoteSlot slot = feed.Resolve(sender, name);
            return slot == null ? null : atlas.Tag(slot);
        }, EmoteRuntime.FormatOptions);
    }

    internal static void BeginMessage(ChatMessage chatMessage)
    {
        currentSender = chatMessage.IsSystem ? null : chatMessage.SteamID?.ToString();
        currentRaw = null;
        currentFormatted = null;
    }

    internal static string FormatContent(string raw)
    {
        currentRaw = raw;
        currentFormatted = Format(currentSender, raw);
        return currentFormatted;
    }

    // The row is not in the chat yet and its label has no text: UIChat adds it and writes the
    // label from row.Content right after this returns.
    internal static void EndMessage(UIChatMessage row, ScrollView scrollView)
    {
        string raw = currentRaw;
        string formatted = currentFormatted;
        string sender = currentSender;
        currentSender = currentRaw = currentFormatted = null;
        if (raw == null || row?.VisualElement == null || raw.IndexOf(':') < 0)
        {
            return;
        }
        // Another mod changed the parsed content after us; it isn't ours to track then.
        if (row.Content == null || !row.Content.EndsWith(formatted, StringComparison.Ordinal))
        {
            return;
        }

        Label label = row.VisualElement.Q<Label>();
        if (label == null)
        {
            return;
        }
        records.AddLast(new Record
        {
            Row = row,
            Label = label,
            ScrollView = scrollView,
            Sender = sender,
            Raw = raw,
            Formatted = formatted,
            Ids = IdsIn(formatted),
        });
        if (formatted.Contains("<sprite"))
        {
            EmoteHover.Track(label, scrollView?.contentViewport);
        }
    }

    // Re-renders messages whose emotes may have changed: from these senders, or all of them
    // when the server set changed (steamIds == null).
    static void OnSetsChanged(ICollection<string> steamIds)
    {
        bool changed = false;
        for (LinkedListNode<Record> node = records.First; node != null;)
        {
            LinkedListNode<Record> next = node.Next;
            Record record = node.Value;
            if (record.Label.panel == null)
            {
                records.Remove(node);
            }
            else if (steamIds == null || (record.Sender != null && steamIds.Contains(record.Sender)))
            {
                changed |= Rerender(record);
            }
            node = next;
        }
        // The chat rewrites each label from its row's Content when it renders.
        if (changed)
        {
            ChatViewLocator.MarkDirty(ChatViewLocator.Chat);
        }
    }

    static bool Rerender(Record record)
    {
        string formatted = Format(record.Sender, record.Raw);
        string content = record.Row.Content ?? "";
        if (formatted == record.Formatted || !content.EndsWith(record.Formatted, StringComparison.Ordinal))
        {
            return false;
        }
        record.Row.Content = content.Substring(0, content.Length - record.Formatted.Length) + formatted;
        // Update the label now too; a hidden chat doesn't render until it shows again.
        string text = record.Label.text ?? "";
        if (text.EndsWith(record.Formatted, StringComparison.Ordinal))
        {
            record.Label.text = text.Substring(0, text.Length - record.Formatted.Length) + formatted;
        }
        record.Formatted = formatted;
        record.Ids = IdsIn(formatted);
        if (formatted.Contains("<sprite"))
        {
            EmoteHover.Track(record.Label, record.ScrollView?.contentViewport);
        }
        return true;
    }

    // A chat line's text with emotes turned back into the :name: codes that were typed.
    public static string ForCopy(Label label, string text)
    {
        foreach (Record record in records)
        {
            if (record.Label == label && text.EndsWith(record.Formatted, StringComparison.Ordinal))
            {
                return text.Substring(0, text.Length - record.Formatted.Length) + record.Raw;
            }
        }
        return text;
    }
}

// b1494: UIChat.AddChatMessage is gone. Each new ChatMessage in ChatRegistry gets a row from
// CreateChatMessageRow, which calls ParseChatContent once and stores the result as the row's
// Content.
[HarmonyPatch(typeof(UIChat), "CreateChatMessageRow")]
public static class ChatAddPrefixPatch
{
    [HarmonyPrefix]
    public static void Prefix(ChatMessage chatMessage)
    {
        try
        {
            EmoteChat.BeginMessage(chatMessage);
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Emotes] Chat prefix failed: {e.Message}");
        }
    }
}

// ParseChatContent runs after the game escapes player-typed rich text and filters characters,
// so the sprite tags added here are the only tags in player messages.
[HarmonyPatch(typeof(UIChat), "ParseChatContent")]
public static class ChatParsePatch
{
    [HarmonyPostfix]
    public static void Postfix(ref string __result)
    {
        try
        {
            __result = EmoteChat.FormatContent(__result);
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Emotes] Emote formatting failed: {e.Message}");
        }
    }
}

[HarmonyPatch(typeof(UIChat), "CreateChatMessageRow")]
[HarmonyPriority(Priority.Last - 200)]
public static class ChatAddPostfixPatch
{
    static readonly AccessTools.FieldRef<UIChat, ScrollView> scrollView =
        AccessTools.FieldRefAccess<UIChat, ScrollView>("scrollView");

    [HarmonyPostfix]
    public static void Postfix(UIChat __instance, UIChatMessage __result)
    {
        try
        {
            EmoteChat.EndMessage(__result, scrollView(__instance));
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Emotes] Chat hook failed: {e.Message}");
        }
    }
}
