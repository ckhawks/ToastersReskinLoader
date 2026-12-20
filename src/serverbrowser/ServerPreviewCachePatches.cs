// Server browser preview cache — Harmony hooks.
//
// Flow per refresh (b1494):
//   1. ServerBrowserManager fetches the endpoint list and raises
//      ServerBrowserEndPointsReceived, then pings every endpoint (32 at a
//      time) and raises ServerPreviewReceived per result (null = no reply),
//      then ServerBrowserPingsCompleted.
//   2. UIServerBrowser.OnServerBrowserEndPointsReceived reconciles the
//      table: rows for endpoints it already had keep their last preview,
//      new rows render as the "unreachable" IP:port placeholder. Our
//      postfix seeds each new row that has a cache hit with a synthetic
//      ServerPreviewData (cached name/maxPlayers/flags + cached ping for
//      sort), then re-runs filter/sort so the list shows cached rows in
//      the right order immediately.
//   3. Our GetPlayersText / GetPingText postfixes mask the players count to
//      "?/maxPlayers" and ping to "?" while the row is still "stale" (no
//      live response yet) — the cached ping is used for internal sort but
//      never displayed.
//   4. As live pings come in, UIServerBrowser.OnServerPreviewReceived stores
//      the data. Our postfix removes the endpoint from the stale set and
//      upserts the cache on success / evicts on null. Cache flushes to disk
//      on a 2s throttle so a refresh wave produces a handful of writes, not
//      hundreds.
//
// The old "fast scan" (our own parallel ping wave replacing vanilla's
// sequential one) is gone: b1494's ServerBrowserManager already pings
// concurrently with 1s step timeouts. The refresh-progress text on the
// REFRESH button is kept, driven off the same events.
//
// Eviction model: dead servers fall out of the master server's endpoint
// list, so cache entries for them simply stop being referenced; ping
// failures evict explicitly so a momentarily-down server's stale data
// stops appearing in subsequent sessions.

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class ServerPreviewCachePatches
{
    private static bool Enabled =>
        Settings.Current?.enableServerPreviewCache ?? false;

    // Endpoints currently showing cached-only data (no live ping response
    // received yet this refresh wave). Populated by the endpoints postfix,
    // cleared per-endpoint by the preview postfix. Main thread only (both
    // events are raised on the main thread).
    private static readonly HashSet<EndPoint> _staleEndpoints = new();

    private static DateTime _lastFlush = DateTime.MinValue;
    private static readonly TimeSpan FlushThrottle = TimeSpan.FromSeconds(2);

    private static readonly FieldInfo RefreshButtonField =
        AccessTools.Field(typeof(UIServerBrowser), "refreshButton");
    private static readonly FieldInfo FiltersField =
        AccessTools.Field(typeof(UIServerBrowser), "filters");

    // Refresh-progress state: every endpoint's first ServerPreviewReceived
    // (success OR null) ticks _refreshDone; the endpoints postfix resets
    // the wave. Button text + enabled state mirror that ratio. We remember
    // the original label so we can restore it cleanly.
    private static readonly HashSet<EndPoint> _waveEndpoints = new();
    private static readonly HashSet<EndPoint> _waveAnswered = new();
    private static Button _refreshButton;
    private static string _refreshButtonOriginalText;

    // True while a cached-only row has had no live answer yet. Quick Join
    // skips these: their player count is a placeholder.
    internal static bool IsStale(EndPoint ep) => ep != null && _staleEndpoints.Contains(ep);

    private static readonly MethodInfo MarkDirtyMethod =
        AccessTools.Method(typeof(UIView), "MarkDirty");

    // Reverts the cache's effect on the live browser for Plugin.OnDisable,
    // then flushes and resets the cache. Run AFTER harmony.UnpatchSelf (so
    // the re-styled rows use vanilla GetPlayersText / GetPingText and the
    // repaint uses vanilla UpdateResultCount) and BEFORE
    // ServerBrowserSort.Teardown, whose final filter / sort pass should see
    // the vanilla preview map. Idempotent and safe if nothing was seeded.
    internal static void Teardown()
    {
        try
        {
            var browser = ServerBrowserSort.CurrentBrowser();
            if (browser != null && browser.IsInitialized)
            {
                // Rows still showing only cached data hold a synthetic
                // preview we planted (players 0, cached ping). Vanilla would
                // show those as the unreachable IP:port placeholder until the
                // live ping lands, so drop the synthetic entry and re-style.
                var previews = ServerBrowserSort.GetPreviewMap(browser);
                if (previews != null)
                {
                    foreach (var ep in new List<EndPoint>(_staleEndpoints))
                    {
                        previews.Remove(ep);
                        ServerBrowserSort.UpdateRow(browser, ep);
                    }
                }
                // Repaint so the footer loses the "· N CACHED" suffix.
                MarkDirtyMethod?.Invoke(browser, null);
            }
        }
        catch (Exception e) { Plugin.LogError($"ServerPreviewCache teardown failed: {e.Message}"); }

        RestoreRefreshButton();
        _refreshButton = null;
        _refreshButtonOriginalText = null;
        _staleEndpoints.Clear();
        _waveEndpoints.Clear();
        _waveAnswered.Clear();
        _lastFlush = DateTime.MinValue;
        ServerPreviewCache.Teardown();
    }

    [HarmonyPatch(typeof(UIServerBrowser), "OnServerBrowserEndPointsReceived")]
    private static class Patch_EndPointsReceived
    {
        [HarmonyPostfix]
        static void Postfix(UIServerBrowser __instance, ServerBrowserEndPointsReceived message)
        {
            if (!Enabled || message.EndPoints == null) return;
            try { SeedFromCache(__instance, message.EndPoints); }
            catch (Exception e) { Plugin.LogError($"ServerPreviewCache endpoints postfix failed: {e}"); }
        }
    }

    // Cache bookkeeping + seed for a fresh endpoint list.
    private static void SeedFromCache(UIServerBrowser instance, EndPoint[] endPoints)
    {
        _staleEndpoints.Clear();

        _waveEndpoints.Clear();
        _waveAnswered.Clear();
        foreach (var ep in endPoints)
            if (ep != null) _waveEndpoints.Add(ep);
        CaptureRefreshButton(instance);
        UpdateRefreshButton();

        var keepKeys = new HashSet<string>();
        foreach (var ep in endPoints)
        {
            if (ep == null) continue;
            keepKeys.Add(ServerPreviewCache.Key(ep));
        }
        int evicted = ServerPreviewCache.RetainOnly(keepKeys);
        if (evicted > 0)
        {
            MaybeFlush();
            Plugin.LogDebug($"ServerPreviewCache: evicted {evicted} stale entries (no longer in master list)");
        }

        // Only rows with no preview yet are seeded: since b1494 reconciles
        // instead of rebuilding, a row kept from the previous refresh still
        // shows its last live data until the new ping lands.
        var previews = ServerBrowserSort.GetPreviewMap(instance);
        var rows = ServerBrowserSort.GetRows(instance);
        if (previews == null || rows == null) return;

        int hits = 0;
        foreach (var ep in endPoints)
        {
            if (ep == null) continue;
            if (previews.TryGetValue(ep, out var existing) && existing != null) continue;
            if (!rows.Contains(ep)) continue;
            if (!ServerPreviewCache.TryGet(ep, out var cached)) continue;

            previews[ep] = new ServerPreviewData
            {
                name = cached.name,
                players = 0,
                maxPlayers = cached.maxPlayers,
                isPasswordProtected = cached.isPasswordProtected,
                clientRequiredModIds = cached.clientRequiredModIds ?? Array.Empty<string>(),
                ping = cached.lastPingMs,
            };
            _staleEndpoints.Add(ep);
            rows.Update(ep);
            hits++;
        }

        if (hits > 0)
        {
            ServerBrowserSort.FilterServers(instance);
            ServerBrowserSort.SortServers(instance);
        }

        Plugin.LogDebug($"ServerPreviewCache: seeded {hits}/{endPoints.Length} rows from cache");
    }

    // Runs after vanilla stored the preview and refreshed the row. Also
    // runs for previews of endpoints the browser no longer lists (vanilla
    // ignores those); the cache still learns from them.
    [HarmonyPatch(typeof(UIServerBrowser), "OnServerPreviewReceived")]
    private static class Patch_ServerPreviewReceived
    {
        [HarmonyPostfix]
        static void Postfix(UIServerBrowser __instance, ServerPreviewReceived message)
        {
            if (!Enabled || message.EndPoint == null) return;
            try
            {
                var endPoint = message.EndPoint;
                var previewData = message.PreviewData;
                bool wasStale = _staleEndpoints.Remove(endPoint);

                if (previewData != null)
                {
                    ServerPreviewCache.Upsert(endPoint, previewData);
                    MaybeFlush();
                }
                else if (wasStale)
                {
                    // Live ping confirmed unreachable — drop the cache so we
                    // don't keep showing it on subsequent opens.
                    ServerPreviewCache.Evict(endPoint);
                    MaybeFlush();
                }

                // The first answer for a row that was masked: vanilla already
                // re-rendered it, but our text postfixes ran while it was
                // still stale.
                if (wasStale) ServerBrowserSort.UpdateRow(__instance, endPoint);

                if (_waveEndpoints.Contains(endPoint) && _waveAnswered.Add(endPoint))
                    UpdateRefreshButton();
            }
            catch (Exception e)
            {
                Plugin.LogError($"ServerPreviewCache preview postfix failed: {e}");
            }
        }
    }

    // Vanilla re-enables REFRESH here; restore our label with it.
    [HarmonyPatch(typeof(UIServerBrowser), "OnServerBrowserPingsCompleted")]
    private static class Patch_PingsCompleted
    {
        [HarmonyPostfix]
        static void Postfix()
        {
            if (!Enabled) return;
            _waveEndpoints.Clear();
            _waveAnswered.Clear();
            RestoreRefreshButton();
            ServerPreviewCache.FlushIfDirty();
        }
    }

    // Stale rows show the cached player cap but no live count or ping.
    [HarmonyPatch(typeof(UIServerBrowser), "GetPlayersText")]
    private static class Patch_GetPlayersText
    {
        [HarmonyPostfix]
        static void Postfix(EndPoint endPoint, ref string __result)
        {
            if (!Enabled || !IsStale(endPoint)) return;
            if (ServerPreviewCache.TryGet(endPoint, out var cached))
                __result = $"?/{cached.maxPlayers}";
        }
    }

    [HarmonyPatch(typeof(UIServerBrowser), "GetPingText")]
    private static class Patch_GetPingText
    {
        [HarmonyPostfix]
        static void Postfix(EndPoint endPoint, ref string __result)
        {
            if (!Enabled || !IsStale(endPoint)) return;
            __result = "?";
        }
    }

    // The filters window footer reads "SHOWING x / y SERVERS"; append the
    // cache size there instead of adding a label to the layout.
    [HarmonyPatch(typeof(UIServerBrowser), "UpdateResultCount")]
    private static class Patch_UpdateResultCount
    {
        [HarmonyPostfix]
        static void Postfix(UIServerBrowser __instance)
        {
            if (!Enabled) return;
            try
            {
                if (FiltersField?.GetValue(__instance) is not UI.Window filters) return;
                int n = ServerPreviewCache.Count;
                filters.Detail = $"{filters.Detail} · {n} CACHED";
            }
            catch (Exception e) { Plugin.LogError($"ServerPreviewCache UpdateResultCount postfix failed: {e.Message}"); }
        }
    }

    private static void CaptureRefreshButton(UIServerBrowser instance)
    {
        try
        {
            if (RefreshButtonField?.GetValue(instance) is not Button btn) return;
            if (!ReferenceEquals(_refreshButton, btn))
            {
                _refreshButton = btn;
                _refreshButtonOriginalText = btn.text;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"ServerPreviewCache CaptureRefreshButton failed: {e}");
        }
    }

    private static void UpdateRefreshButton()
    {
        var btn = _refreshButton;
        if (btn == null) return;
        int total = _waveEndpoints.Count;
        int done = _waveAnswered.Count;
        if (total == 0 || done >= total) return;
        try
        {
            // Vanilla disables the button for the wave; we only relabel it.
            btn.text = $"REFRESHING {done}/{total}...";
            btn.style.fontSize = 14;
        }
        catch (Exception e)
        {
            Plugin.LogError($"ServerPreviewCache UpdateRefreshButton failed: {e}");
        }
    }

    private static void RestoreRefreshButton()
    {
        var btn = _refreshButton;
        if (btn == null) return;
        try
        {
            btn.text = _refreshButtonOriginalText ?? "REFRESH";
            btn.style.fontSize = StyleKeyword.Null;
        }
        catch (Exception e)
        {
            Plugin.LogError($"ServerPreviewCache RestoreRefreshButton failed: {e}");
        }
    }

    private static void MaybeFlush()
    {
        var now = DateTime.UtcNow;
        if (now - _lastFlush < FlushThrottle) return;
        _lastFlush = now;
        ServerPreviewCache.FlushIfDirty();
    }
}
