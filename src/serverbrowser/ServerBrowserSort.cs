// Server browser tweaks:
//   * Repurpose the vanilla PLAYERS column: rename its header to
//     PLAYERS% and override its sort comparator to use the
//     players / maxPlayers ratio (capped at GameplayFullCap) instead of
//     absolute player count. (b1494 already opens the browser sorted
//     Players-descending, so no reset-on-open is needed.)
//   * Saved-password indicator: rows that match an entry in
//     SavedServerPasswords have the vanilla "passwordProtected" USS class
//     stripped (suppressing the default lock icon) and get a GREEN lock
//     label inserted at the front of the row's icon strip, right before the
//     wrench (modded) icon. Green padlock = "locked, but your saved
//     password auto-fills"; the vanilla lock still means "locked, no saved
//     password".
//   * Favorites: ★ button at the start of every favorited row. Clicking it
//     removes the ip:port from cfg.favoriteServers; adding happens from the
//     right-click menu (with the friendly name cached so the QoL management
//     UI can render it offline). Favorited rows always sort above
//     non-favorites regardless of the active column.
//   * Row hover tooltip: when the row has the modded wrench icon, the
//     tooltip shows a "Required Mods" title and lists each required mod
//     with its install status (so a quick hover answers "can I join
//     this?"). Password state is left out of the tooltip — the lock
//     badge already conveys it. The green saved-password badge keeps its
//     own more-specific tooltip, so hovering precisely on it still shows
//     the badge text.
//
// b1494 rebuilt the browser on a generic Table / TableRows<EndPoint>: rows
// are keyed by EndPoint, previews live in UIServerBrowser's private
// endPointPreviewDataMap, and the row hooks are private methods we postfix:
// UpdateServerRow (per-row styling), IsServerShown (filter predicate) and
// ComparePlayers / ComparePing / CompareServerNames (the bound sort
// comparisons, so both a header click and a re-sort go through them).
//
// The baseline sort/ratio tweaks (ratio-based PLAYERS% column) ride on
// cfg.enableServerBrowserSortTweaks, which defaults ON — so the "populated
// servers float to the top" QoL works out of the box. The favorites/blocks
// extras are gated separately: cfg.enableServerFavorites (★ button +
// favorites-first tier) and cfg.enableServerBlocks (right-click block +
// hide blocked rows).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class ServerBrowserSort
{
    private const string UnlockBadgeName  = "ToasterSavedPwUnlock";
    private const string FavStarName      = "ToasterFavoriteStar";
    private const string ContextMenuName  = "ToasterServerContextMenu";
    private const string TooltipMarkerCls = "toaster-row-tt-hooked";
    private const string HoverTooltipName = "ToasterServerHoverTooltip";

    // Unicode BLACK STAR / WHITE STAR plus U+FE0E (VS-15) — forces text
    // presentation so the OS-font fallback picks Segoe UI Symbol's flat
    // glyph instead of Segoe UI Emoji's color emoji. Without VS-15 the
    // emoji presentation wins and the star renders as a yellow
    // pictograph that ignores style.color tinting.
    private const string GlyphStarFilled = "★︎";
    private const string GlyphStarEmpty  = "☆︎";
    // Saved-password indicator. A green padlock (closed) reads as
    // "locked, but you're cleared" — clearer than an open-padlock emoji.
    // The trailing U+FE0E (VS-15) forces text presentation so the OS-font
    // fallback uses Segoe UI Symbol's flat glyph, which respects our green
    // style.color tint (the color-emoji presentation would ignore it).
    private const string GlyphLockSaved = "🔒︎";

    private static bool FavoritesEnabled =>
        Settings.Current?.enableServerFavorites ?? false;
    private static bool BlocksEnabled =>
        Settings.Current?.enableServerBlocks ?? false;
    // The saved-password lock badge rides on its own independent toggle —
    // it must be able to render even when favorites and blocks are both
    // off (which is the default config, where savedServerPasswords is on).
    private static bool SavedPasswordsEnabled =>
        Settings.Current?.enableSavedServerPasswords ?? false;
    // The baseline sort/ratio tweaks — the ratio-based PLAYERS% column —
    // ride on their OWN default-on flag, independent of the favorites/blocks
    // stores layered on top.
    private static bool SortTweaksEnabled =>
        Settings.Current?.enableServerBrowserSortTweaks ?? true;
    // The favorites/blocks scaffolding: ★ button, right-click context
    // menu, block-row hiding. The finer-grained gates inside (star button
    // visibility, block-row hiding) check FavoritesEnabled / BlocksEnabled
    // directly.
    private static bool Enabled => FavoritesEnabled || BlocksEnabled;

    // Mod-title cache so the row tooltip can list required mods by
    // name instead of bare Steam Workshop IDs. Populated lazily:
    //   * Installed mods already carry their SteamWorkshopItem.Details
    //     because vanilla resolved them at Mod.Initialize.
    //   * For mods the user doesn't have, we kick off
    //     SteamWorkshopManager.GetItemDetails on the first hover and
    //     listen for SteamWorkshopItemDetailsReceived to backfill.
    //     Next hover will show the resolved title.
    private static readonly Dictionary<string, string> _modTitleCache = new Dictionary<string, string>();
    private static readonly HashSet<string> _modDetailsRequested = new HashSet<string>();
    private static bool _initialized;

    // Called once by Plugin.OnEnable.
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            EventManager.Subscribe<SteamWorkshopItemDetailsReceived>(OnSteamWorkshopItemDetails);
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] ServerBrowserSort init failed: " + e.Message); }

        // The Initialize postfix only runs on a UI (re)load. When the plugin
        // is enabled with the browser already built (a re-enable from the
        // Mods menu), hook the live instance now.
        try
        {
            var browser = CurrentBrowser();
            if (browser != null && browser.IsInitialized)
                HookBrowser(browser);
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] ServerBrowserSort live hook failed: " + e.Message); }
    }

    // Reverts everything this file did to the live server browser and resets
    // its statics, for Plugin.OnDisable. Must run AFTER the main Harmony
    // instance is unpatched: the closing re-style / re-filter / re-sort pass
    // goes through vanilla UpdateServerRow / IsServerShown / Compare*, and with
    // our postfixes still attached it would just re-add the badges and the
    // favorites tier. Idempotent and safe if Initialize never ran.
    internal static void Teardown()
    {
        try { EventManager.Unsubscribe<SteamWorkshopItemDetailsReceived>(OnSteamWorkshopItemDetails); }
        catch { }
        _initialized = false;

        try { CloseContextMenu(); }
        catch { }
        try { _hoverTooltip?.RemoveFromHierarchy(); }
        catch { }
        _hoverTooltip = null;

        try
        {
            if (_hookedRows != null)
                _hookedRows.RowContextClicked -= OnRowContextClicked;
        }
        catch { }
        _hookedRows = null;

        try
        {
            var browser = CurrentBrowser();
            if (browser != null && browser.IsInitialized)
            {
                SetPlayersTitle(browser, percent: false);
                foreach (var kv in SnapshotRows(browser))
                    StripRow(kv.Value);
                // Vanilla UpdateServerRow puts back the passwordProtected class
                // we stripped for saved-password rows; vanilla filter + sort
                // drop the block / treat-12-as-full hides and the favorites
                // tier from the row order.
                UpdateAllRows(browser);
                FilterServers(browser);
                SortServers(browser);
            }
        }
        catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks teardown failed: " + e.Message); }

        _table = null;
        _modTitleCache.Clear();
        _modDetailsRequested.Clear();
    }

    // Removes this file's per-row injections: the favorite star, the green
    // saved-password lock and the hover-tooltip hooks.
    private static void StripRow(VisualElement row)
    {
        if (row == null) return;
        try
        {
            row.Q<Button>(FavStarName)?.RemoveFromHierarchy();
            row.Q<Label>(UnlockBadgeName)?.RemoveFromHierarchy();
            row.UnregisterCallback(RowMouseMoveHandler);
            row.UnregisterCallback(RowMouseLeaveHandler);
            row.RemoveFromClassList(TooltipMarkerCls);
            _rowTooltipText.Remove(row);
        }
        catch { }
    }

    private static void OnSteamWorkshopItemDetails(SteamWorkshopItemDetailsReceived msg)
    {
        try
        {
            if (!string.IsNullOrEmpty(msg.Id) && !string.IsNullOrEmpty(msg.Title))
                _modTitleCache[msg.Id] = msg.Title;
        }
        catch { }
    }

    // Returns the resolved title for a mod id, or null if not yet
    // known. First call for an unknown id kicks off the workshop
    // details request so the next hover gets the real name.
    private static string GetModTitle(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (_modTitleCache.TryGetValue(id, out string cached)) return cached;
        try
        {
            foreach (var m in ModManager.Mods)
            {
                if (m == null || m.Id != id) continue;
                string t = m.SteamWorkshopItem?.Details?.Title;
                if (!string.IsNullOrEmpty(t))
                {
                    _modTitleCache[id] = t;
                    return t;
                }
                break;
            }
        }
        catch { }
        if (_modDetailsRequested.Add(id))
        {
            try { SteamWorkshopManager.GetItemDetails(id); } catch { }
        }
        return null;
    }

    // ──────────────────── favorites / blocks shared store ─────────────────
    //
    // Favorites and blocks are mechanically identical key→cached-name
    // dictionaries on the config. ServerKeyStore wraps one (resolved live
    // each call so it tracks config reloads) with the shared
    // contains/snapshot/name/remove/clear ops; the public APIs below
    // delegate so the two can't drift. Mutations persist via
    // Settings.Save.
    private sealed class ServerKeyStore
    {
        private readonly Func<Dictionary<string, string>> _resolve;
        internal ServerKeyStore(Func<Dictionary<string, string>> resolve) { _resolve = resolve; }

        // The live backing dictionary (or null when no config yet). Exposed
        // for callers with extra cross-store logic (ToggleBlock clears the
        // favorite at the same time).
        internal Dictionary<string, string> Raw => _resolve();

        internal bool Contains(string key)
        {
            var s = _resolve();
            return s != null && !string.IsNullOrEmpty(key) && s.ContainsKey(key);
        }

        internal List<string> SnapshotKeys()
        {
            var s = _resolve();
            if (s == null) return new List<string>();
            var list = new List<string>(s.Keys);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        internal string GetCachedName(string key)
        {
            var s = _resolve();
            return (s != null && !string.IsNullOrEmpty(key) && s.TryGetValue(key, out var n)) ? n : null;
        }

        internal bool Remove(string key)
        {
            var s = _resolve();
            return s != null && !string.IsNullOrEmpty(key) && s.Remove(key);
        }

        internal bool Clear()
        {
            var s = _resolve();
            if (s == null || s.Count == 0) return false;
            s.Clear();
            return true;
        }
    }

    private static readonly ServerKeyStore _favorites =
        new ServerKeyStore(() => Settings.Current?.favoriteServers);
    private static readonly ServerKeyStore _blocked =
        new ServerKeyStore(() => Settings.Current?.blockedServers);

    // ──────────────────────────── favorites API ───────────────────────────

    public static bool IsFavorite(string key) => _favorites.Contains(key);

    // Toggle a key in/out of favorites and persist. The friendly name is
    // cached on add so the QoL management UI can show it even when the
    // server isn't in the current browser listing (e.g. offline).
    public static void ToggleFavorite(string key, string cachedName)
    {
        if (string.IsNullOrEmpty(key)) return;
        var s = _favorites.Raw;
        if (s == null) return;
        if (s.ContainsKey(key)) s.Remove(key);
        else                    s[key] = cachedName ?? "";
        Settings.Save();
    }

    public static List<string> SnapshotFavoriteKeys() => _favorites.SnapshotKeys();

    public static string GetFavoriteCachedName(string key) => _favorites.GetCachedName(key);

    public static void RemoveFavorite(string key)
    {
        if (_favorites.Remove(key)) Settings.Save();
    }

    public static void RemoveAllFavorites()
    {
        if (_favorites.Clear()) Settings.Save();
    }

    // ──────────────────────────── blocking API ────────────────────────────

    public static bool IsBlocked(string key) => _blocked.Contains(key);

    // Toggle a key in/out of the block list. Blocking removes the key
    // from favorites at the same time — keeping both states would be
    // confusing ("favorited but hidden from list").
    public static void ToggleBlock(string key, string cachedName)
    {
        if (string.IsNullOrEmpty(key)) return;
        var b = _blocked.Raw;
        if (b == null) return;
        if (b.ContainsKey(key))
        {
            b.Remove(key);
        }
        else
        {
            b[key] = cachedName ?? "";
            _favorites.Raw?.Remove(key);
        }
        Settings.Save();
    }

    public static List<string> SnapshotBlockedKeys() => _blocked.SnapshotKeys();

    public static string GetBlockedCachedName(string key) => _blocked.GetCachedName(key);

    public static void RemoveBlock(string key)
    {
        if (_blocked.Remove(key)) Settings.Save();
    }

    public static void RemoveAllBlocks()
    {
        if (_blocked.Clear()) Settings.Save();
    }

    // ─────────────────────────── reflection helpers ───────────────────────

    private static readonly FieldInfo PreviewMapField =
        AccessTools.Field(typeof(UIServerBrowser), "endPointPreviewDataMap");
    private static readonly FieldInfo RowsField =
        AccessTools.Field(typeof(UIServerBrowser), "serverRows");
    private static readonly FieldInfo TableField =
        AccessTools.Field(typeof(UIServerBrowser), "serverTable");
    private static readonly FieldInfo ShowFullToggleField =
        AccessTools.Field(typeof(UIServerBrowser), "showFullToggle");
    private static readonly MethodInfo FilterServersMethod =
        AccessTools.Method(typeof(UIServerBrowser), "FilterServers");
    private static readonly MethodInfo SortServersMethod =
        AccessTools.Method(typeof(UIServerBrowser), "SortServers");
    // TableRows<EndPoint>.Rows is not public; its row map is the
    // KeyedElementList in the private `rows` field.
    private static readonly FieldInfo RowListField =
        AccessTools.Field(typeof(TableRows<EndPoint>), "rows");

    // The server browser view (a component on the UIManager object), or
    // null before the UI scene exists.
    internal static UIServerBrowser CurrentBrowser()
        => GameSingleton<UIManager>.Instance?.GetComponent<UIServerBrowser>();

    internal static Dictionary<EndPoint, ServerPreviewData> GetPreviewMap(UIServerBrowser ui)
        => ui == null ? null : PreviewMapField?.GetValue(ui) as Dictionary<EndPoint, ServerPreviewData>;

    internal static ServerPreviewData GetPreview(UIServerBrowser ui, EndPoint ep)
    {
        var map = GetPreviewMap(ui);
        if (map == null || ep == null) return null;
        return map.TryGetValue(ep, out var pd) ? pd : null;
    }

    internal static TableRows<EndPoint> GetRows(UIServerBrowser ui)
        => ui == null ? null : RowsField?.GetValue(ui) as TableRows<EndPoint>;

    // Every (endpoint, row) pair currently in the table.
    internal static List<KeyValuePair<EndPoint, VisualElement>> SnapshotRows(UIServerBrowser ui)
    {
        var result = new List<KeyValuePair<EndPoint, VisualElement>>();
        var rows = GetRows(ui);
        if (rows == null) return result;
        if (RowListField?.GetValue(rows) is not KeyedElementList<EndPoint> list) return result;
        foreach (var kv in list.Rows)
            result.Add(kv);
        return result;
    }

    // Re-run vanilla's row styling (and so every UpdateServerRow postfix)
    // for one row / all rows.
    internal static void UpdateRow(UIServerBrowser ui, EndPoint ep)
    {
        try { GetRows(ui)?.Update(ep); }
        catch (Exception e) { Debug.LogWarning("[QoL] server row update failed: " + e.Message); }
    }

    internal static void UpdateAllRows(UIServerBrowser ui)
    {
        try { GetRows(ui)?.UpdateAll(); }
        catch (Exception e) { Debug.LogWarning("[QoL] server rows update failed: " + e.Message); }
    }

    internal static void FilterServers(UIServerBrowser ui)
    {
        if (ui == null || !ui.IsInitialized) return;
        try { FilterServersMethod?.Invoke(ui, null); }
        catch (Exception e) { Debug.LogWarning("[QoL] FilterServers failed: " + e.Message); }
    }

    internal static void SortServers(UIServerBrowser ui)
    {
        if (ui == null || !ui.IsInitialized) return;
        try { SortServersMethod?.Invoke(ui, null); }
        catch (Exception e) { Debug.LogWarning("[QoL] SortServers failed: " + e.Message); }
    }

    // Row layout (b1494): a ".table-row" element with one cell per column,
    // named after the column ("Name", "Players", "Ping"). The Name cell is
    // a flex row of NameLabel (grows) followed by "Config", which holds the
    // PasswordProtectedIcon / ModdedIcon that the row's USS classes reveal.
    internal static VisualElement NameCell(VisualElement row) => row?.Q<VisualElement>("Name");

    internal static string MakeKey(EndPoint ep)
        => ep == null ? null : ep.ipAddress + ":" + ep.port;

    // ─────────────────────────── live toggle refresh ──────────────────────
    //
    // The QoL settings rows flip cfg.enableServerFavorites / cfg.enableServerBlocks, but
    // the patched methods only apply on the *next* row update. If the
    // browser is already open the user sees the prior frame's mutations
    // (PLAYERS% header, badges, stripped passwordProtected class) until
    // something else triggers a re-render. This method drives that
    // re-render explicitly: every row is re-styled (vanilla UpdateServerRow
    // + our postfixes), then re-filtered and re-sorted.
    public static void RefreshForCurrentBrowser()
    {
        try
        {
            var browser = CurrentBrowser();
            if (browser == null || !browser.IsInitialized) return;

            // Strip the ★ button and any open context menu when disabled —
            // the UpdateServerRow postfix only removes the star from rows it
            // sees, so clear them all explicitly here.
            if (!Enabled)
            {
                CloseContextMenu();
                foreach (var kv in SnapshotRows(browser))
                    kv.Value?.Q<Button>(FavStarName)?.RemoveFromHierarchy();
            }
            if (!Enabled && !SavedPasswordsEnabled && !OfficialServerBadges.Enabled)
            {
                _hoverTooltip?.RemoveFromHierarchy();
                _hoverTooltip = null;
            }

            ApplyPlayersTitle(browser);
            UpdateAllRows(browser);
            FilterServers(browser);
            SortServers(browser);
        }
        catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks refresh failed: " + e.Message); }
    }

    // ─────────────────────────── Initialize: hooks ────────────────────────

    // Initialize re-runs after every UI reload against a fresh table and a
    // fresh TableRows, so the per-instance hooks are re-attached each time.
    [HarmonyPatch(typeof(UIServerBrowser), "Initialize")]
    private static class Initialize_Hooks_Postfix
    {
        private static void Postfix(UIServerBrowser __instance)
        {
            try { HookBrowser(__instance); }
            catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks Initialize postfix failed: " + e.Message); }
        }
    }

    private static void HookBrowser(UIServerBrowser browser)
    {
        _table = TableField?.GetValue(browser) as UI.Table;
        ApplyPlayersTitle(browser);

        // A named handler rather than a lambda so Teardown can detach it
        // again. The previous TableRows is dropped by a UI reload, but unhook
        // it anyway so only one table ever reports to us.
        var rows = GetRows(browser);
        if (rows != null)
        {
            if (_hookedRows != null)
                _hookedRows.RowContextClicked -= OnRowContextClicked;
            rows.RowContextClicked -= OnRowContextClicked;
            rows.RowContextClicked += OnRowContextClicked;
            _hookedRows = rows;
        }
    }

    // The TableRows our context-menu handler is attached to.
    private static TableRows<EndPoint> _hookedRows;

    private static void OnRowContextClicked(EndPoint endPoint, VisualElement row, Vector2 position)
    {
        if (!Enabled) return;
        var browser = CurrentBrowser();
        if (browser == null) return;
        ShowContextMenu(browser, endPoint, row, position);
    }

    // The table the comparators read the sort direction from.
    private static UI.Table _table;

    // Vanilla titles the column "PLAYERS"; sort arrows are drawn separately
    // by the table, so the title is a plain word swap.
    private static void ApplyPlayersTitle(UIServerBrowser ui)
        => SetPlayersTitle(ui, SortTweaksEnabled);

    private static void SetPlayersTitle(UIServerBrowser ui, bool percent)
    {
        try
        {
            var table = TableField?.GetValue(ui) as UI.Table;
            if (table == null) return;
            foreach (var column in table.GetColumns())
            {
                if (column == null || column.name != "Players") continue;
                string title = column.Title ?? "";
                if (percent && !title.Contains("PLAYERS%"))
                    column.Title = title.Replace("PLAYERS", "PLAYERS%");
                else if (!percent && title.Contains("PLAYERS%"))
                    column.Title = title.Replace("PLAYERS%", "PLAYERS");
            }
        }
        catch { }
    }

    // ─────────────────────────── HandleShown: re-apply ────────────────────

    [HarmonyPatch(typeof(UIServerBrowser), "HandleShown")]
    private static class HandleShown_Reapply_Postfix
    {
        private static void Postfix(UIServerBrowser __instance)
        {
            if (!SortTweaksEnabled && !Enabled && !SavedPasswordsEnabled) return;
            if (__instance == null || !__instance.IsInitialized) return;
            try
            {
                // Re-style every row so badges show up retroactively when a
                // feature was enabled while the browser already had data,
                // then re-filter / re-sort so the visible set matches the
                // current toggle state (BrowserFilterPersistence may have
                // just written saved filter values).
                UpdateAllRows(__instance);
                FilterServers(__instance);
                SortServers(__instance);
            }
            catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks HandleShown postfix failed: " + e.Message); }
        }
    }

    // The "full enough for gameplay" cap — Puck's hard limit on active
    // skaters. Two features read it:
    //   * the PLAYERS% ratio, which caps both numerator and denominator
    //     before dividing (12/12, 12/14, 12/62 → all 100%; 6/anything →
    //     50%), because a 6v6 server with 12 players is just as joinable
    //     as a 30-slot server holding 12; and
    //   * the opt-in "treat 12+ as full" filter below.
    internal const int GameplayFullCap = 12;

    // ─────────────────────────── sort comparators ─────────────────────────
    //
    // TableRows sorts with the comparison bound to the active column and
    // negates it for a descending column, then falls back to the
    // CompareServerNames tie-breaker. We postfix all three comparators:
    //   * ComparePlayers → our capped ratio instead of absolute count.
    //   * every comparator → favorites first. The tier is applied before
    //     the table's negation, so we pre-negate it for a descending
    //     column; it is never reached as a tie-breaker, because the primary
    //     comparison already returned non-zero for a favorite mismatch.

    [HarmonyPatch(typeof(UIServerBrowser), "ComparePlayers")]
    private static class ComparePlayers_Ratio_Postfix
    {
        private static void Postfix(UIServerBrowser __instance, EndPoint endPointA, EndPoint endPointB, ref int __result)
        {
            if (!SortTweaksEnabled) return;
            try
            {
                var map = GetPreviewMap(__instance);
                if (map == null) return;
                float ra = ComputeRatio(map.TryGetValue(endPointA, out var a) ? a : null);
                float rb = ComputeRatio(map.TryGetValue(endPointB, out var b) ? b : null);
                __result = ra.CompareTo(rb);
                ApplyFavoriteTier(endPointA, endPointB, ref __result);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(UIServerBrowser), "ComparePing")]
    private static class ComparePing_Favorites_Postfix
    {
        private static void Postfix(EndPoint endPointA, EndPoint endPointB, ref int __result)
        {
            if (!SortTweaksEnabled) return;
            ApplyFavoriteTier(endPointA, endPointB, ref __result);
        }
    }

    [HarmonyPatch(typeof(UIServerBrowser), "CompareServerNames")]
    private static class CompareServerNames_Favorites_Postfix
    {
        private static void Postfix(EndPoint endPointA, EndPoint endPointB, ref int __result)
        {
            if (!SortTweaksEnabled) return;
            ApplyFavoriteTier(endPointA, endPointB, ref __result);
        }
    }

    private static void ApplyFavoriteTier(EndPoint a, EndPoint b, ref int result)
    {
        if (!FavoritesEnabled) return;
        bool fa = IsFavorite(MakeKey(a));
        bool fb = IsFavorite(MakeKey(b));
        if (fa == fb) return;
        int tier = fa ? -1 : 1;
        bool descending = _table != null && _table.SortDirection == UI.TableSortDirection.Descending;
        result = descending ? -tier : tier;
    }

    // min(players, cap) / min(maxPlayers, cap). Returns -1 for missing
    // previewData so unpinged rows sort to the bottom in descending mode
    // (same behavior as the previous uncapped implementation).
    private static float ComputeRatio(ServerPreviewData pd)
    {
        if (pd == null || pd.maxPlayers <= 0) return -1f;
        int p = Math.Min(pd.players, GameplayFullCap);
        int m = Math.Min(pd.maxPlayers, GameplayFullCap);
        return m <= 0 ? -1f : (float)p / m;
    }

    // ─────────────────────────── IsServerShown postfix: extra hides ──────
    //
    // Vanilla IsServerShown is the table's filter predicate. We layer on
    // top, forcing "hidden" regardless of vanilla's decision, for two cases:
    //   1. the user blocked this ip:port; or
    //   2. "treat 12+ as full" is on, the vanilla "show full servers"
    //      toggle is off, and the row is at or over GameplayFullCap.
    // Both are hide-only — neither ever un-hides a row vanilla rejected.
    [HarmonyPatch(typeof(UIServerBrowser), "IsServerShown")]
    private static class IsServerShown_HideExtra_Postfix
    {
        private static void Postfix(UIServerBrowser __instance, EndPoint endPoint, ref bool __result)
        {
            if (!__result || endPoint == null) return;
            if (!BlocksEnabled && !Treat12AsFullEnabled) return;
            try
            {
                if (BlocksEnabled && IsBlocked(MakeKey(endPoint)))
                {
                    __result = false;
                    return;
                }

                if (Treat12AsFullEnabled && !ShowFullServers(__instance))
                {
                    var pd = GetPreview(__instance, endPoint);
                    // players == 0 also means "not pinged yet" for
                    // cache-seeded rows, so an unknown row is never hidden
                    // by this filter — it only ever hides on a real count.
                    if (pd != null && pd.players >= GameplayFullCap)
                        __result = false;
                }
            }
            catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks IsServerShown postfix failed: " + e.Message); }
        }
    }

    private static bool Treat12AsFullEnabled =>
        Settings.Current?.enableBrowserTreat12AsFull ?? false;

    // The live state of vanilla's "show full servers" toggle. Read off the
    // control rather than cfg.browserShowFull: the saved value only tracks
    // the control while filter persistence is on, and the user can flip the
    // toggle mid-session either way. Falls back to the saved value, then to
    // vanilla's default (true = show them), so a reflection miss can never
    // hide rows the user didn't ask to hide.
    private static bool ShowFullServers(UIServerBrowser ui)
    {
        try
        {
            if (ShowFullToggleField?.GetValue(ui) is Toggle toggle) return toggle.value;
        }
        catch { }
        return Settings.Current?.browserShowFull ?? true;
    }

    // Re-run vanilla's filter pass over the open browser. Used when the
    // "treat 12+ as full" toggle flips in the settings menu: vanilla
    // FilterServers re-evaluates every row through IsServerShown, so our
    // postfix re-applies (or no longer applies) the extra hides in both
    // directions without tracking which rows we hid.
    public static void RefreshFiltersForCurrentBrowser()
    {
        try
        {
            var browser = CurrentBrowser();
            if (browser == null || !browser.IsInitialized) return;
            FilterServers(browser);
            SortServers(browser);
        }
        catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks filter refresh failed: " + e.Message); }
    }

    // Width of the favorite star button, sized to its glyph.
    private const int StarWidth = 22;

    // Keeps the front of the Name cell in a fixed order: favorite star,
    // then the official-community badge, then NameLabel. Both this file's
    // UpdateServerRow postfix and OfficialServerBadges insert into the
    // cell, so whichever runs last still lands on the same order. The cell
    // is a flex row in b1494, so plain flex children sit in front of the
    // name without any margin bookkeeping.
    internal static void OrderNameCell(VisualElement nameCell)
    {
        if (nameCell == null) return;
        int idx = 0;
        var star = nameCell.Q<Button>(FavStarName);
        if (star != null && star.parent == nameCell)
        {
            if (nameCell.IndexOf(star) != idx) { star.RemoveFromHierarchy(); nameCell.Insert(idx, star); }
            idx++;
        }
        var badge = OfficialServerBadges.BadgeOn(nameCell);
        if (badge != null && badge.parent == nameCell)
        {
            if (nameCell.IndexOf(badge) != idx) { badge.RemoveFromHierarchy(); nameCell.Insert(idx, badge); }
        }
    }

    // ─────────────────────────── UpdateServerRow postfix: badges ──────────
    //
    // Two injections:
    //   1. ★ favorite button — ONLY rendered on rows that are already
    //      favorited. Clicking it un-favorites. Adding a NEW favorite
    //      happens via the right-click context menu (hooked in Initialize).
    //   2. Green lock saved-password indicator (when we have a saved entry
    //      for this ip:port), placed at the front of the Config icon strip
    //      so it sits directly left of the wrench (modded) icon. We also
    //      strip the "passwordProtected" USS class for those rows to
    //      suppress the vanilla lock so they don't double up.
    [HarmonyPatch(typeof(UIServerBrowser), "UpdateServerRow")]
    private static class UpdateServerRow_AddBadges_Postfix
    {
        private static void Postfix(UIServerBrowser __instance, EndPoint endPoint, VisualElement row)
        {
            // Run when favorites/blocks are on (★ + context menu + tooltip)
            // OR when saved passwords are on (lock badge only). The favorites
            // star and hover tooltip below each check Enabled /
            // FavoritesEnabled independently, so a saved-passwords-only pass
            // falls through to just the lock badge.
            if (!Enabled && !SavedPasswordsEnabled && !OfficialServerBadges.Enabled)
            {
                row?.Q<Label>(UnlockBadgeName)?.RemoveFromHierarchy();
                return;
            }
            if (__instance == null || endPoint == null || row == null) return;
            try
            {
                var nameCell = NameCell(row);
                if (nameCell == null) return;
                string key = MakeKey(endPoint);
                var previewData = GetPreview(__instance, endPoint);

                // Favorite ★ — only present on favorited rows.
                var existingStar = nameCell.Q<Button>(FavStarName);
                if (FavoritesEnabled && IsFavorite(key))
                {
                    if (existingStar == null)
                    {
                        var browserRef = __instance;
                        var star = new Button(() =>
                        {
                            string cachedName = GetPreview(browserRef, endPoint)?.name ?? "";
                            ToggleFavorite(key, cachedName);
                            // Restyle the row on the next frame so the
                            // now-unfavorited star vanishes cleanly (the
                            // postfix adds/removes the ★), then re-sort.
                            // Mutating the hierarchy in our own click handler
                            // would race the click pipeline, hence the
                            // deferred execute.
                            row.schedule.Execute(() =>
                            {
                                UpdateRow(browserRef, endPoint);
                                SortServers(browserRef);
                            }).ExecuteLater(0);
                        })
                        {
                            name = FavStarName,
                            text = GlyphStarFilled,
                        };
                        star.tooltip = "Unfavorite";
                        // The whole row is clickable (TableRows joins the
                        // server on a ClickEvent that bubbles up to the row),
                        // so keep the star's click from reaching it — clicking
                        // the star should only unfavorite, never connect.
                        star.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
                        // Pin the star to its glyph: a Button with no explicit
                        // size can stretch over the row and swallow its clicks.
                        star.style.width = StarWidth;
                        star.style.flexShrink = 0;
                        star.style.alignSelf = Align.Center;
                        star.style.marginLeft = 0;
                        star.style.marginRight = 0;
                        star.style.paddingLeft = 0;
                        star.style.paddingRight = 0;
                        star.style.paddingTop = 0;
                        star.style.paddingBottom = 0;
                        star.style.color = new Color(1f, 0.85f, 0.3f);
                        star.style.unityFontStyleAndWeight = FontStyle.Bold;
                        star.style.backgroundColor = new Color(0, 0, 0, 0);
                        star.style.borderTopWidth = 0;
                        star.style.borderRightWidth = 0;
                        star.style.borderBottomWidth = 0;
                        star.style.borderLeftWidth = 0;
                        nameCell.Insert(0, star);
                    }
                }
                else
                {
                    existingStar?.RemoveFromHierarchy();
                }
                OrderNameCell(nameCell);

                // Refresh the favorite's cached name when we see the
                // server again with a fresh previewData — server owners
                // rename rooms; without this the management UI would
                // keep showing the name from when the user first
                // starred the row.
                if (previewData != null && !string.IsNullOrEmpty(previewData.name) && IsFavorite(key))
                {
                    var s = Settings.Current?.favoriteServers;
                    if (s != null && (!s.TryGetValue(key, out var cur) || cur != previewData.name))
                    {
                        s[key] = previewData.name;
                        // No SaveAndRefresh here — name refresh is best-
                        // effort cosmetic. Next intentional config save
                        // flushes it to disk.
                    }
                }

                // Saved-password indicator: replace the vanilla lock with a
                // green one at the front of the Config icon strip, directly
                // left of the wrench.
                bool willAutoFill = SavedPasswordsEnabled && HasSavedPasswordFor(key);
                var config = nameCell.Q<VisualElement>("Config");
                var unlock = row.Q<Label>(UnlockBadgeName);
                if (willAutoFill)
                {
                    if (row.ClassListContains("passwordProtected"))
                        row.RemoveFromClassList("passwordProtected");

                    if (unlock == null)
                    {
                        unlock = new Label(GlyphLockSaved)
                        {
                            name = UnlockBadgeName,
                        };
                        unlock.style.color = new Color(0.4f, 0.9f, 0.4f);
                        unlock.style.unityFontStyleAndWeight = FontStyle.Bold;
                        unlock.style.unityTextAlign = TextAnchor.MiddleCenter;
                        unlock.tooltip = "Saved password — auto-fills on join.";
                    }

                    var host = config ?? nameCell;
                    if (unlock.parent != host || host.IndexOf(unlock) != 0)
                    {
                        unlock.RemoveFromHierarchy();
                        host.Insert(0, unlock);
                    }
                }
                else if (unlock != null)
                {
                    unlock.RemoveFromHierarchy();
                }

                // Row tooltip: required-mods / community info. Driven by our
                // own floating label (MouseMove over the icon strip) rather
                // than the UIToolkit tooltip property, which the row's
                // interactive children absorb.
                var browser = __instance;
                AttachHoverTooltip(row, () => ComputeRowTooltip(GetPreview(browser, endPoint), key));
            }
            catch (Exception e) { Debug.LogWarning("[QoL] sort-tweaks UpdateServerRow postfix failed: " + e.Message); }
        }
    }

    private static bool HasSavedPasswordFor(string key)
    {
        var store = Settings.Current?.savedServerPasswords;
        return store != null && !string.IsNullOrEmpty(key) && store.ContainsKey(key);
    }

    // ─────────────────────────── hover tooltip ────────────────────────────

    // Singleton floating Label attached to the panel root, reused across
    // rows. We toggle text + position on MouseEnter and hide on
    // MouseLeave. `pickingMode = Ignore` so the tooltip itself never
    // catches the mouse — otherwise hovering over the tooltip would
    // re-trigger leave events on the row and flicker.
    private static Label _hoverTooltip;

    // Per-row tooltip text source, read by the shared handlers below. The
    // handlers are static delegates (not per-row lambdas) so Teardown can
    // unregister them from every row.
    private static readonly ConditionalWeakTable<VisualElement, Func<string>> _rowTooltipText = new();
    private static readonly EventCallback<MouseMoveEvent> RowMouseMoveHandler = OnRowMouseMove;
    private static readonly EventCallback<MouseLeaveEvent> RowMouseLeaveHandler = OnRowMouseLeave;

    private static void AttachHoverTooltip(VisualElement row, Func<string> textFn)
    {
        if (row == null) return;
        _rowTooltipText.Remove(row);
        _rowTooltipText.Add(row, textFn);
        if (row.ClassListContains(TooltipMarkerCls)) return;
        row.AddToClassList(TooltipMarkerCls);

        // Tooltip should only appear when the cursor is over the wrench
        // / lock icon strip — not the whole row. The icons render in the
        // Name cell's "Config" strip after NameLabel, so we use NameLabel's
        // right edge and the Name cell's right edge as a live hit region.
        // MouseMove drives show/hide so the tooltip appears or vanishes
        // as the cursor crosses the icon band, even within one hover.
        row.RegisterCallback(RowMouseMoveHandler);

        // MouseLeave is the only reliable way to know the cursor left
        // the row entirely (mouse-move stops firing as soon as the
        // pointer moves out). Without this the tooltip lingers when
        // the user moves off the row through the icon strip side.
        row.RegisterCallback(RowMouseLeaveHandler);
    }

    private static void OnRowMouseMove(MouseMoveEvent evt)
    {
        // Show whenever the row scaffolding is active — same condition
        // UpdateServerRow used to attach this handler. Gating on Enabled
        // alone hid the "Required Mods" tooltip in the default config
        // (saved passwords on, favorites/blocks off).
        if (!Enabled && !SavedPasswordsEnabled && !OfficialServerBadges.Enabled) { HideHoverTooltip(); return; }
        try
        {
            if (evt.currentTarget is not VisualElement row) return;
            if (!IsMouseInIconStrip(row, evt.mousePosition))
            {
                HideHoverTooltip();
                return;
            }
            string text = _rowTooltipText.TryGetValue(row, out var textFn) ? textFn?.Invoke() : null;
            if (string.IsNullOrEmpty(text)) { HideHoverTooltip(); return; }
            var tooltip = EnsureHoverTooltip(row);
            if (tooltip == null) return;
            tooltip.text = text;
            tooltip.style.display = DisplayStyle.Flex;
            PositionTooltip(tooltip, evt.mousePosition);
        }
        catch (Exception e) { Debug.LogWarning("[QoL] tooltip move failed: " + e.Message); }
    }

    private static void OnRowMouseLeave(MouseLeaveEvent evt) => HideHoverTooltip();

    // Hit region: between NameLabel's right edge and the Name cell's
    // right edge (the Config icon strip), both queried live so any layout
    // change (panel resize, user changes USS, etc.) is honored. A 2px
    // outward fudge on both sides covers anti-alias slop.
    private static bool IsMouseInIconStrip(VisualElement row, Vector2 mousePos)
    {
        try
        {
            var nameCell = NameCell(row);
            // The community badge sits outside the icon strip but
            // carries the same tooltip line, so hovering it counts too.
            var badge = OfficialServerBadges.BadgeOn(nameCell);
            if (badge != null && badge.resolvedStyle.display != DisplayStyle.None
                && badge.worldBound.Contains(mousePos))
                return true;

            var nameLabel = nameCell?.Q<Label>("NameLabel");
            if (nameLabel == null) return false;
            float left  = nameLabel.worldBound.xMax - 2;
            float right = nameCell.worldBound.xMax + 2;
            if (right <= left) return false;
            return mousePos.x >= left && mousePos.x <= right
                && mousePos.y >= row.worldBound.yMin
                && mousePos.y <= row.worldBound.yMax;
        }
        catch { return false; }
    }

    private static void HideHoverTooltip()
    {
        try { if (_hoverTooltip != null) _hoverTooltip.style.display = DisplayStyle.None; }
        catch { }
    }

    private static Label EnsureHoverTooltip(VisualElement rowForPanel)
    {
        if (_hoverTooltip != null && _hoverTooltip.parent != null) return _hoverTooltip;

        var panelRoot = rowForPanel?.panel?.visualTree;
        if (panelRoot == null) return null;

        var lbl = new Label { name = HoverTooltipName };
        lbl.pickingMode = PickingMode.Ignore;
        lbl.style.position = Position.Absolute;
        lbl.style.backgroundColor = new Color(0.10f, 0.10f, 0.10f, 0.97f);
        lbl.style.color = Color.white;
        lbl.style.fontSize = 13;
        lbl.style.paddingLeft = 8;
        lbl.style.paddingRight = 8;
        lbl.style.paddingTop = 4;
        lbl.style.paddingBottom = 4;
        lbl.style.borderTopWidth = 1;
        lbl.style.borderBottomWidth = 1;
        lbl.style.borderLeftWidth = 1;
        lbl.style.borderRightWidth = 1;
        lbl.style.borderTopColor = new Color(0.4f, 0.4f, 0.4f);
        lbl.style.borderBottomColor = new Color(0.4f, 0.4f, 0.4f);
        lbl.style.borderLeftColor = new Color(0.4f, 0.4f, 0.4f);
        lbl.style.borderRightColor = new Color(0.4f, 0.4f, 0.4f);
        lbl.style.borderTopLeftRadius = 4;
        lbl.style.borderTopRightRadius = 4;
        lbl.style.borderBottomLeftRadius = 4;
        lbl.style.borderBottomRightRadius = 4;
        lbl.style.whiteSpace = WhiteSpace.Normal;
        lbl.style.maxWidth = 480;
        lbl.style.display = DisplayStyle.None;
        panelRoot.Add(lbl);
        _hoverTooltip = lbl;
        return _hoverTooltip;
    }

    private static void PositionTooltip(VisualElement tooltip, Vector2 mousePos)
    {
        // Offset slightly down-right of the cursor so it doesn't sit
        // under the pointer (and flicker as the cursor moves).
        tooltip.style.left = mousePos.x + 14;
        tooltip.style.top  = mousePos.y + 18;
    }

    // Builds the hover tooltip for a server row from its preview data.
    // Modded rows get a "Required Mods" title plus one line per required
    // mod showing status (✓ enabled / ⚠ not enabled / ✗ missing) and the
    // workshop title (resolved lazily, see GetModTitle). Password state is
    // intentionally left out — the green lock badge already conveys
    // "saved password", and the vanilla lock conveys "locked". Returns
    // null for plain unmodded rows (they get no tooltip).
    private static string ComputeRowTooltip(ServerPreviewData pd, string key)
    {
        var lines = new List<string>();

        string community = OfficialServerBadges.CommunityNameFor(key);
        if (community != null)
            lines.Add($"<b>Official {community} server</b>");

        if (pd == null) return lines.Count > 0 ? string.Join("\n", lines) : null;

        var required = pd.clientRequiredModIds ?? Array.Empty<string>();
        if (required.Length > 0)
            BuildModListLines(required, lines);

        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    private static void BuildModListLines(string[] requiredIds, List<string> outLines)
    {
        // Bold title instead of the old 🛠 wrench summary line.
        outLines.Add("<b>Required Mods</b>");

        HashSet<string> enabled, ready;
        try
        {
            enabled = new HashSet<string>();
            foreach (var m in ModManager.GetEnabledMods())
                if (m != null && !string.IsNullOrEmpty(m.Id)) enabled.Add(m.Id);
            ready = new HashSet<string>();
            foreach (var m in ModManager.GetReadyMods())
                if (m != null && !string.IsNullOrEmpty(m.Id)) ready.Add(m.Id);
        }
        catch
        {
            // Mod manager not queryable — fall back to a bare count line.
            outLines.Add($"  {requiredIds.Length} required mod{(requiredIds.Length == 1 ? "" : "s")}");
            return;
        }

        // Detail lines: one per mod, with status marker + resolved
        // title (id when title isn't cached yet — the next hover will
        // upgrade once Steam returns details).
        foreach (var id in requiredIds)
        {
            string marker;
            string suffix;
            if (enabled.Contains(id))      { marker = "✓"; suffix = string.Empty; }
            else if (ready.Contains(id))   { marker = "⚠"; suffix = " (not enabled)"; }
            else                            { marker = "✗"; suffix = " (missing)"; }

            string title = GetModTitle(id);
            string display = string.IsNullOrEmpty(title) ? id : title;
            outLines.Add($"  {marker} {display}{suffix}");
        }
    }
    // ─────────────────────────── context menu ─────────────────────────────
    //
    // Floating popup attached to the panel root. Vanilla doesn't ship a
    // contextual-menu styling we can latch onto, so we build the menu
    // from scratch with the same dark palette as the QoL menu (matches
    // UITools.StyleConfigButton). Click-outside closes via a one-shot
    // PointerDown handler registered on the panel root.

    // Holds the currently-open menu (if any) and the close-on-outside
    // handler reference so we can deregister cleanly.
    private static VisualElement _openMenu;
    private static VisualElement _openMenuRoot;
    private static EventCallback<PointerDownEvent> _openMenuOutsideHandler;

    private static void CloseContextMenu()
    {
        try
        {
            if (_openMenuRoot != null && _openMenuOutsideHandler != null)
                // Must match the TrickleDown phase the handler was
                // registered with in ShowContextMenu — UnregisterCallback
                // keys on phase, so the default (NoTrickleDown) would leave
                // the handler attached and leak one per context-menu open.
                _openMenuRoot.UnregisterCallback(_openMenuOutsideHandler, TrickleDown.TrickleDown);
            _openMenu?.RemoveFromHierarchy();
        }
        catch { }
        _openMenu = null;
        _openMenuRoot = null;
        _openMenuOutsideHandler = null;
    }

    private static void ShowContextMenu(UIServerBrowser browser, EndPoint endPoint, VisualElement row, Vector2 pointerPos)
    {
        CloseContextMenu();
        if (row?.panel?.visualTree == null) return;
        string key = MakeKey(endPoint);
        if (string.IsNullOrEmpty(key)) return;

        var pd = GetPreview(browser, endPoint);
        string serverName = !string.IsNullOrEmpty(pd?.name) ? pd.name : key;

        var menu = new VisualElement { name = ContextMenuName };
        menu.style.position = Position.Absolute;
        menu.style.backgroundColor = new Color(0.18f, 0.18f, 0.18f, 0.97f);
        menu.style.borderTopWidth = 1;
        menu.style.borderBottomWidth = 1;
        menu.style.borderLeftWidth = 1;
        menu.style.borderRightWidth = 1;
        menu.style.borderTopColor = new Color(0.4f, 0.4f, 0.4f);
        menu.style.borderBottomColor = new Color(0.4f, 0.4f, 0.4f);
        menu.style.borderLeftColor = new Color(0.4f, 0.4f, 0.4f);
        menu.style.borderRightColor = new Color(0.4f, 0.4f, 0.4f);
        menu.style.borderTopLeftRadius = 4;
        menu.style.borderTopRightRadius = 4;
        menu.style.borderBottomLeftRadius = 4;
        menu.style.borderBottomRightRadius = 4;
        menu.style.paddingTop = 4;
        menu.style.paddingBottom = 4;
        menu.style.paddingLeft = 4;
        menu.style.paddingRight = 4;
        menu.style.minWidth = 220;

        // Header — server name in muted gray so it reads as context, not an action.
        var header = new Label(serverName);
        header.style.color = new Color(0.7f, 0.7f, 0.7f);
        header.style.fontSize = 12;
        header.style.paddingLeft = 8;
        header.style.paddingTop = 2;
        header.style.paddingBottom = 4;
        header.style.whiteSpace = WhiteSpace.NoWrap;
        header.style.overflow = Overflow.Hidden;
        header.style.textOverflow = TextOverflow.Ellipsis;
        menu.Add(header);

        bool fav = IsFavorite(key);
        AddContextMenuItem(menu, fav ? GlyphStarFilled + " Remove from favorites" : GlyphStarEmpty + " Add to favorites", () =>
        {
            ToggleFavorite(key, pd?.name ?? "");
            // Re-style the row so the ★ is added/removed immediately — the
            // UpdateServerRow postfix is the single source of truth for the
            // badge's presence — then re-sort for the favorites tier.
            UpdateRow(browser, endPoint);
            SortServers(browser);
            CloseContextMenu();
        });

        bool blocked = IsBlocked(key);
        AddContextMenuItem(menu, blocked ? "Unblock server" : "Block server", () =>
        {
            ToggleBlock(key, pd?.name ?? "");
            // Blocking also clears the favorite (ToggleBlock does that), so
            // restyle the row to drop any stale ★ before re-filtering hides
            // (block) or re-shows (unblock) it.
            UpdateRow(browser, endPoint);
            FilterServers(browser);
            CloseContextMenu();
        });

        AddContextMenuItem(menu, "Copy ip:port", () =>
        {
            try { GUIUtility.systemCopyBuffer = key; } catch { }
            CloseContextMenu();
        });

        var rootForMenu = row.panel.visualTree;

        // Position at the pointer. pointerPos is in panel-local coordinates
        // for the root, so it can be used directly as left/top.
        menu.style.left = pointerPos.x;
        menu.style.top = pointerPos.y;

        rootForMenu.Add(menu);

        // Click outside the menu closes it. Use TrickleDown so we receive
        // the event before the row's own handlers fire.
        EventCallback<PointerDownEvent> outsideHandler = null;
        outsideHandler = evt =>
        {
            if (_openMenu == null) return;
            if (_openMenu.worldBound.Contains(evt.position)) return;
            CloseContextMenu();
        };
        rootForMenu.RegisterCallback(outsideHandler, TrickleDown.TrickleDown);

        _openMenu = menu;
        _openMenuRoot = rootForMenu;
        _openMenuOutsideHandler = outsideHandler;
    }

    private static void AddContextMenuItem(VisualElement menu, string text, Action onClick)
    {
        var item = new Button(() => onClick?.Invoke()) { text = text };
        item.style.backgroundColor = new Color(0.22f, 0.22f, 0.22f);
        item.style.color = Color.white;
        item.style.unityTextAlign = TextAnchor.MiddleLeft;
        item.style.paddingLeft = 12;
        item.style.paddingRight = 12;
        item.style.paddingTop = 6;
        item.style.paddingBottom = 6;
        item.style.marginTop = 2;
        item.style.borderTopWidth = 0;
        item.style.borderBottomWidth = 0;
        item.style.borderLeftWidth = 0;
        item.style.borderRightWidth = 0;
        item.style.borderTopLeftRadius = 2;
        item.style.borderTopRightRadius = 2;
        item.style.borderBottomLeftRadius = 2;
        item.style.borderBottomRightRadius = 2;
        item.RegisterCallback<MouseEnterEvent>(_ =>
        {
            item.style.backgroundColor = Color.white;
            item.style.color = Color.black;
        });
        item.RegisterCallback<MouseLeaveEvent>(_ =>
        {
            item.style.backgroundColor = new Color(0.22f, 0.22f, 0.22f);
            item.style.color = Color.white;
        });
        menu.Add(item);
    }
}
