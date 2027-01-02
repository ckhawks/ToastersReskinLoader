using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.emotes;

// Quick chat entries can be ":name:" codes (e.g. Quick Chat Plus slots bound to emotes).
// They are sent as the local player, so the menu shows them the way they'll arrive.
//
// b1494 renders the menu declaratively: UIChat.RenderQuickChat reconciles one row per entry of
// ChatRegistry.OpenQuickChats and UpdateQuickChatRow rewrites each row's text on every render,
// so the rows are formatted after each update rather than once when the menu opens.
public static class EmoteQuickChatMenu
{
    static readonly Regex spriteIdPattern = new Regex(@"name=""e(\d+)""", RegexOptions.Compiled);

    // Rows of the open menu: the text element and its unformatted text.
    static readonly List<(TextElement label, string raw)> rows = new List<(TextElement, string)>();

    static bool MenuOpen => ChatRegistry.OpenQuickChatCategory != null;

    static readonly EmoteFormatOptions menuOptions = new EmoteFormatOptions();

    public static void Setup()
    {
        EmoteFeed.SetsChanged += OnSetsChanged;
    }

    // Puts the open menu's rows back to their plain :name: text, so they
    // don't keep <sprite> tags for an atlas that is about to be destroyed.
    // Must run before the atlas is destroyed. Idempotent.
    public static void Teardown()
    {
        EmoteFeed.SetsChanged -= OnSetsChanged;
        foreach (var (label, raw) in rows)
        {
            try
            {
                if (label != null && label.text != raw)
                {
                    label.text = raw;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Emotes] Restoring a quick chat row failed: {e.Message}");
            }
        }
        rows.Clear();
    }

    // Called after vanilla wrote the row's plain text.
    internal static void OnRowUpdated(VisualElement row)
    {
        rows.RemoveAll(r => r.label.panel == null);
        TextElement label = row?.Q<TextElement>();
        if (label == null)
        {
            return;
        }
        rows.RemoveAll(r => r.label == label);
        if (label.text == null || label.text.IndexOf(':') < 0)
        {
            return;
        }
        rows.Add((label, label.text));
        Render(label, label.text);
    }

    static void RenderAll()
    {
        foreach (var (label, raw) in rows)
        {
            Render(label, raw);
        }
    }

    static void Render(TextElement label, string raw)
    {
        EmoteFeed feed = EmoteFeed.Instance;
        EmoteAtlas atlas = EmoteRuntime.Atlas;
        if (feed == null || atlas == null)
        {
            return;
        }
        // Hidden emotes stay as their names here whatever the chat setting, so a row never
        // turns blank.
        menuOptions.Render = EmoteRuntime.Enabled;
        menuOptions.WhenHidden = HiddenEmoteMode.ShowName;
        menuOptions.Jumbo = false;
        label.text = ChatEmoteFormatter.Format(raw, name =>
        {
            EmoteSlot slot = feed.Resolve(feed.LocalSteamId, name);
            return slot == null ? null : atlas.Tag(slot);
        }, menuOptions);
    }

    static void OnSetsChanged(ICollection<string> steamIds)
    {
        if (rows.Count > 0 && MenuOpen)
        {
            RenderAll();
        }
    }

    // Emotes in the open menu keep animating.
    public static void CollectVisible(HashSet<string> ids)
    {
        if (!MenuOpen)
        {
            return;
        }
        foreach (var (label, _) in rows)
        {
            if (label.panel == null || label.text == null)
            {
                continue;
            }
            foreach (Match m in spriteIdPattern.Matches(label.text))
            {
                ids.Add(m.Groups[1].Value);
            }
        }
    }
}

// b1235 patched UIChat.ShowQuickChat; b1494 writes each row in UpdateQuickChatRow.
[HarmonyPatch(typeof(UIChat), "UpdateQuickChatRow")]
[HarmonyPriority(Priority.Last)]
public static class QuickChatShowPatch
{
    [HarmonyPostfix]
    public static void Postfix(VisualElement row)
    {
        try
        {
            EmoteQuickChatMenu.OnRowUpdated(row);
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Emotes] Quick chat menu formatting failed: {e.Message}");
        }
    }
}
