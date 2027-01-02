// Prefix the speaker's jersey number to their name in chat messages.
//
// Three chat delivery / rendering flavors exist in the Puck ecosystem:
//
// 1) Standard `ChatMessage` with Username + Content + IsSystem=false.
//    Vanilla `GetChatMessagePrefix` wraps `chatMessage.Username` in
//    team color and prepends it to Content. Most chat-decorating mods
//    (Toaster's Rink Companion star/EIS/BT suffix, etc.) read Username
//    directly. We mutate Username -> "#NN Amikiir" so every downstream
//    consumer naturally decorates around the number.
//
// 2) Toaster's Rink "rich text" system message — IsSystem=true with
//    the entire formatted line baked into Content
//    ("<noparse>...</noparse>: message"). PoncePlayerInput's
//    ChatRichTextPatch detects this format the same way; we follow
//    suit, find a known player's username inside the noparse block,
//    and splice "#NN " in right before it inside Content.
//
// 3) Ponce tag rewrite (PoncePlayerInput Chat.LiveGradient.cs). When
//    Content contains a `[[N|tagText|...]]` marker, LiveGradient's
//    Postfix REPLACES the chat label with a flex-row container of
//    [tagLabel, restLabel] and DISCARDS whatever was before the
//    marker — including the `<color>#NN Amikiir</color>:` prefix our
//    Username mutation produced. Vanilla rendering and our mutation
//    aren't enough to survive this.
//
//    Fix: stash the resolved Player in our ChatManager Prefix and run
//    a very-late `UIChat.AddChatMessage` Postfix (Priority.Last - 100,
//    after LiveGradient's Priority.Last - 1) that walks the newly-
//    inserted chat row. If LiveGradient transformed it into a flex
//    container, we prepend "#NN " to the rest label's text. If it's
//    still a plain Label, the standard mutation already handled it
//    and we do nothing.
//
// Idempotency: a regex check on Username and a startswith check on
// restLabel.text skip re-injection.
//
// b1494: vanilla UIChat.GetChatMessagePrefix now renders player messages as
// "#NN Name" itself (PlayerUtils.GetDisplayName, using ChatMessage.Number),
// and system content resolves `<player=STEAMID:NUMBER>NAME</player>` tags the
// same way. So flavor (1) no longer mutates Username (that would print the
// number twice); the player is only remembered for the row fix-up. Flavors
// (2) and (3) are kept. UIChat.AddChatMessage is gone: rows are created and
// repainted by the private UIChat.UpdateChatMessageRow(ChatMessage,
// UIChatMessage), which runs on every chat Render, so the late postfix moved
// there and looks the player up per ChatMessage instead of a one-shot slot.
// Players with a hidden identity (HideMyIdentity/HideOthersIdentity) are
// skipped so their real number is never shown.

using System;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HarmonyLib;
using Unity.Collections;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class NumberedNames
{
    // Matches "#-12 " or "#62 " etc. at the start of a string — the
    // shape we ourselves produce.
    private static readonly Regex _alreadyPrefixed =
        new Regex(@"^#-?\d+ ", RegexOptions.Compiled);

    // Captures the text inside the first `<noparse>...</noparse>` block
    // — PHL/CompTweaks-style servers wrap the decorated username here.
    private static readonly Regex _noparseUsername =
        new Regex(@"<noparse>(?<u>.*?)</noparse>", RegexOptions.Compiled);

    // FixedString512Bytes holds 510 UTF-8 bytes.
    private const int FixedString512MaxChars = 510;

    // Set by the ChatManager.AddChatMessage Prefix and read by the late
    // UIChat.UpdateChatMessageRow Postfix, which runs again on every chat
    // repaint. Keyed by the ChatMessage instance (UIChat keys its rows by
    // reference too); entries go away with the message.
    // Not readonly: Teardown swaps in an empty table (net4.8's ConditionalWeakTable has
    // no Clear).
    private static ConditionalWeakTable<ChatMessage, Player> _messagePlayers =
        new ConditionalWeakTable<ChatMessage, Player>();

    // Plugin-disable revert. Forgets every remembered message and asks the chat to repaint,
    // so vanilla UpdateChatMessageRow rewrites each row's label from its ChatMessage without
    // our "#NN " row fix-up. System messages whose Content we already rewrote keep the
    // number: that text is the message itself and the original isn't kept.
    public static void Teardown()
    {
        _messagePlayers = new ConditionalWeakTable<ChatMessage, Player>();
        try { ChatViewLocator.MarkDirty(ChatViewLocator.Chat); }
        catch (Exception e) { Debug.LogWarning("[QoL] numbered chat names teardown failed: " + e.Message); }
    }

    private static void Remember(ChatMessage chatMessage, Player player)
    {
        _messagePlayers.Remove(chatMessage);
        _messagePlayers.Add(chatMessage, player);
    }

    // -- Upstream prefix: mutates Username / Content ------------------

    [HarmonyPatch(typeof(ChatManager), nameof(ChatManager.AddChatMessage))]
    [HarmonyPriority(Priority.First)]
    internal static class ChatManager_AddChatMessage_Prefix
    {
        private static void Prefix(ChatMessage chatMessage)
        {
            if (!(Settings.Current?.enableNumberedNames ?? false)) return;
            try
            {
                if (chatMessage == null) return;

                if (chatMessage.IsSystem)
                    TryHandleSystemMessage(chatMessage);
                else
                    TryHandlePlayerMessage(chatMessage);
            }
            catch (Exception e) { Debug.LogWarning("[QoL] numbered chat names failed: " + e.Message); }
        }
    }

    // -- Late postfix: fixes up the rendered row when LiveGradient
    //    swapped our prefix out --------------------------------------

    [HarmonyPatch(typeof(UIChat), "UpdateChatMessageRow")]
    [HarmonyPriority(Priority.Last - 100)]
    internal static class UIChat_UpdateChatMessageRow_Postfix
    {
        private static void Postfix(ChatMessage chatMessage, UIChatMessage uiChatMessage)
        {
            if (!(Settings.Current?.enableNumberedNames ?? false)) return;
            if (chatMessage == null || uiChatMessage == null) return;
            if (!_messagePlayers.TryGetValue(chatMessage, out var player)) return;
            if (player == null) return;
            if (PlayerUtils.IsIdentityHidden(player.SteamId)) return;

            try
            {
                var lastRow = uiChatMessage.VisualElement;
                if (lastRow == null) return;

                // Player messages: use the number vanilla rendered (sent with
                // the message), so a later number change can't double up.
                int number = chatMessage.IsSystem ? player.Number : chatMessage.Number;
                string injection = $"#{number} ";
                string canonicalName = player.Username;
                string numberedName = injection + canonicalName;

                // Case A: LiveGradient replaced the original Label with
                // a flex-row container [tagLabel, restLabel] — our
                // mutated chat prefix was discarded. Inject at the
                // start of the rest label. Other mods also make flex rows
                // (Companion's match-star sits beside the untouched vanilla
                // label), so skip when the vanilla "#NN Name" survived.
                var flexContainer = FindNeonFlexContainer(lastRow);
                if (flexContainer != null && flexContainer.childCount >= 2
                    && flexContainer[flexContainer.childCount - 1] is Label restLabel)
                {
                    string current = restLabel.text ?? string.Empty;
                    if (current.IndexOf(numberedName, StringComparison.Ordinal) < 0
                        && !current.StartsWith(injection, StringComparison.Ordinal)
                        && !_alreadyPrefixed.IsMatch(current.TrimStart()))
                    {
                        // Preserve any single leading space LiveGradient
                        // adds so the tag and the rest aren't flush.
                        int i = 0;
                        while (i < current.Length && current[i] == ' ') i++;
                        restLabel.text = current.Substring(0, i) + injection + current.Substring(i);
                    }
                    return;
                }

                // Case B: Plain Label, but some other Postfix (e.g.
                // Companion's ChatFormatting roster lookup) rewrote
                // label.text using the player's canonical username
                // instead of the one we mutated in ChatManager — our
                // "#NN " never made it into the final string. Locate
                // the canonical username inside the label text and
                // splice "#NN " in front of it.
                Label plainLabel = lastRow as Label ?? lastRow.Q<Label>();
                if (plainLabel == null || string.IsNullOrEmpty(canonicalName)) return;

                string txt = plainLabel.text ?? string.Empty;
                // Already has our prefix somewhere — leave it.
                if (txt.IndexOf(numberedName, StringComparison.Ordinal) >= 0) return;
                int nameIdx = txt.IndexOf(canonicalName, StringComparison.Ordinal);
                if (nameIdx < 0) return;

                plainLabel.text = txt.Substring(0, nameIdx) + injection + txt.Substring(nameIdx);
            }
            catch (Exception e) { Debug.LogWarning("[QoL] numbered chat names post failed: " + e.Message); }
        }
    }

    // -- Internals -----------------------------------------------------

    // Standard path: mutate Username so downstream decorators see #NN.
    private static void TryHandlePlayerMessage(ChatMessage chatMessage)
    {
        if (!chatMessage.Username.HasValue) return;

        string current = chatMessage.Username.Value.ToString();
        if (string.IsNullOrEmpty(current)) return;
        if (_alreadyPrefixed.IsMatch(current)) return;

        Player player = ResolvePlayer(chatMessage, current);
        if (player == null) return;

        // Vanilla b1494 already prefixes "#NN " to the rendered name, so
        // Username is left alone; only the row fix-up needs the player.
        Remember(chatMessage, player);
    }

    // System-message path: PHL / CompTweaks / TagMod servers bake the
    // whole chat line into Content with IsSystem=true. Two flavors:
    //   (a) `<noparse>username</noparse>: msg` (older PHL format)
    //   (b) `<rich>[[G|tag|...|...]]<rich2><color>username</color>: msg`
    //       (TagMod gradient/neon, no noparse) — the LiveGradient
    //       Postfix keeps the suffix around `[[G|...]]` markers, so
    //       splicing `#NN ` before the username inside Content survives
    //       the render. (Neon `[[N|...]]` markers discard the prefix
    //       but keep the suffix too; the username sits in the suffix
    //       portion, so the same splice works.)
    private static void TryHandleSystemMessage(ChatMessage chatMessage)
    {
        string content = chatMessage.Content.ToString();
        if (string.IsNullOrEmpty(content)) return;
        // Vanilla resolves <player=...> tags to "#NN Name" itself.
        if (content.IndexOf("<player=", StringComparison.Ordinal) >= 0) return;

        // Must look like a chat line. Eliminates join/leave/MOTD/etc.
        int colonIdx = content.IndexOf(": ", StringComparison.Ordinal);
        if (colonIdx < 0) return;

        // Branch (a): noparse block — splice inside it (preserves rank
        // tags that some servers also bake into the noparse text).
        var noparseMatch = _noparseUsername.Match(content);
        if (noparseMatch.Success)
        {
            string decoratedName = noparseMatch.Groups["u"].Value;
            if (string.IsNullOrEmpty(decoratedName)) return;
            if (_alreadyPrefixed.IsMatch(decoratedName)) return;

            Player playerA = FindPlayerByUsernameMatch(decoratedName);
            if (playerA == null) return;
            if (PlayerUtils.IsIdentityHidden(playerA.SteamId)) return;
            string pnameA = playerA.Username;
            if (string.IsNullOrEmpty(pnameA)) return;
            int idxA = decoratedName.IndexOf(pnameA, StringComparison.Ordinal);
            if (idxA < 0) return;

            string insertionA = $"#{playerA.Number} ";
            string newDecorated = decoratedName.Insert(idxA, insertionA);
            string newContentA = content.Substring(0, noparseMatch.Index)
                + "<noparse>" + newDecorated + "</noparse>"
                + content.Substring(noparseMatch.Index + noparseMatch.Length);
            if (newContentA.Length > FixedString512MaxChars)
                newContentA = newContentA.Substring(0, FixedString512MaxChars);
            chatMessage.Content = new FixedString512Bytes(newContentA);
            Remember(chatMessage, playerA);
            return;
        }

        // Branch (b): generic system-message chat (e.g. TagMod
        // `[[G|...]]` / `[[N|...]]` markers). Locate any known
        // player's canonical username in the content *before* the
        // first ': ' and splice "#NN " in front of it.
        string prefixPart = content.Substring(0, colonIdx);
        Player player = FindPlayerByUsernameMatch(prefixPart);
        if (player == null) return;
        if (PlayerUtils.IsIdentityHidden(player.SteamId)) return;
        string pname = player.Username;
        if (string.IsNullOrEmpty(pname)) return;

        int nameIdx = prefixPart.IndexOf(pname, StringComparison.Ordinal);
        if (nameIdx < 0) return;
        // Already has our prefix immediately before the name? Skip.
        if (nameIdx >= 4)
        {
            // crude check: look back ~12 chars for a "#NN " pattern
            int look = Math.Min(12, nameIdx);
            string look0 = prefixPart.Substring(nameIdx - look, look);
            if (_alreadyPrefixed.IsMatch(look0 + pname)) return;
        }

        string insertion = $"#{player.Number} ";
        string newContent = content.Substring(0, nameIdx) + insertion + content.Substring(nameIdx);
        if (newContent.Length > FixedString512MaxChars)
            newContent = newContent.Substring(0, FixedString512MaxChars);
        chatMessage.Content = new FixedString512Bytes(newContent);
        Remember(chatMessage, player);
    }

    private static Player ResolvePlayer(ChatMessage chatMessage, string usernameHint)
    {
        if (chatMessage.SteamID.HasValue)
        {
            var byId = PlayerRegistry.GetPlayerBySteamId(chatMessage.SteamID.Value.ToString());
            if (byId != null) return byId;
        }
        return FindPlayerByUsernameMatch(usernameHint);
    }

    private static Player FindPlayerByUsernameMatch(string haystack)
    {
        var all = PlayerRegistry.GetPlayers();
        if (all == null) return null;
        Player best = null;
        int bestLen = 0;
        foreach (var p in all)
        {
            if (p == null) continue;
            string pname = p.Username;
            if (string.IsNullOrEmpty(pname)) continue;
            // Prefer the longest matching username so "Amikiir" wins
            // over a short username that happens to be a substring.
            if (haystack.IndexOf(pname, StringComparison.Ordinal) >= 0 && pname.Length > bestLen)
            {
                best = p;
                bestLen = pname.Length;
            }
            else if (pname.IndexOf(haystack, StringComparison.Ordinal) >= 0 && pname.Length > bestLen)
            {
                best = p;
                bestLen = pname.Length;
            }
        }
        return best;
    }

    // Walks down the chat row and returns the first flex-row container
    // that has ≥2 children (the [tagLabel, restLabel] shape produced by
    // LiveGradient's Neon handler). Returns null if the row still
    // contains a plain Label — meaning vanilla rendering kept our
    // Username-mutation #NN and no post-fix is needed.
    private static VisualElement FindNeonFlexContainer(VisualElement element)
    {
        if (element == null) return null;
        if (!(element is Label) && element.childCount >= 2
            && element.style.flexDirection.value == FlexDirection.Row)
            return element;
        for (int i = 0; i < element.childCount; i++)
        {
            var found = FindNeonFlexContainer(element[i]);
            if (found != null) return found;
        }
        return null;
    }
}
