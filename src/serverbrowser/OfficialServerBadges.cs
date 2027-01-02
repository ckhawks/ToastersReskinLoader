// Official community server badges.
//
// puckstats.io publishes which servers belong to which community
// (GET /api/server-list/official — contract in puckstats'
// docs/official-servers.md). Rows whose ip:port is in that map get the
// community's logo in front of the server name, and the row's hover
// tooltip names the community. The point is impersonation: anyone can
// name a server "Toaster's Rink #3", but only the community (or a
// puckstats admin) can put an ip:port on this list.
//
// Freshness: communities that scale on demand register a server within
// seconds of provisioning it. The feed is fetched once at startup and
// again whenever a server-list refresh is requested (browser open, REFRESH,
// Quick Join) — before the endpoint list comes back — so it is usually in
// hand by the time the
// rows exist. That is the same moment a new server first appears in the
// list at all, so no polling is needed. Throttled to one fetch per
// MinFetchInterval to match the server's own 10s memo.
//
// Every logo in the feed is downloaded as soon as the feed arrives, not
// when a row first needs it, so rows created afterwards get their logo
// on creation. Logos are kept for the session: paths are immutable on
// the puckstats side (a new logo gets a new key), so a path never goes
// stale. Failures are NOT cached permanently — a transient error retries
// after LogoRetryAfter.

using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

using ToasterReskinLoader.api;
using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class OfficialServerBadges
{
    private const string FeedPath = "/api/server-list/official";
    internal const string BadgeName = "ToasterCommunityBadge";
    private const float MinFetchInterval = 10f;
    private const float LogoRetryAfter = 60f;
    private const int BadgeSize = 32;

    private sealed class Community
    {
        public string name;
        public string logoPath;
        public string logoSmallPath;
    }

    // ip:port → community. Replaced wholesale on each successful fetch;
    // a failed fetch keeps the last good map.
    private static Dictionary<string, Community> _byServer = new();
    private static string _lastFeedText;
    private static float _lastFetchAt = -999f;
    private static bool _fetching;

    // Keyed by the primary (small) logo path.
    private static readonly Dictionary<string, Texture2D> _logos = new();
    private static readonly Dictionary<string, float> _logoFailedAt = new();
    private static readonly Dictionary<string, List<Action<Texture2D>>> _logoPending = new();

    internal static bool Enabled =>
        Settings.Current?.enableOfficialServerBadges ?? true;

    /// <summary>Community name for a row's ip:port, or null.</summary>
    internal static string CommunityNameFor(string key)
    {
        if (!Enabled || string.IsNullOrEmpty(key)) return null;
        return _byServer.TryGetValue(key, out var c) ? c.name : null;
    }

    private static bool _initialized;

    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            // Raised for every list refresh (browser open, REFRESH click,
            // Quick Join) before the endpoint list is requested, so the feed
            // races the master-server round trip instead of following it.
            EventManager.Subscribe<ServerBrowserRefreshRequested>(OnServerBrowserRefreshRequested);
        }
        catch (Exception e) { Plugin.LogWarning("[OfficialBadges] event hook failed: " + e.Message); }
        RequestFeed();
    }

    // Bumped by Teardown. Feed / logo coroutines run on the shared
    // AppearanceAPI runner (UIManager), which outlives the plugin, so instead
    // of stopping them mid-request (which would skip the `using` disposal of
    // their UnityWebRequest) each one captures the generation it started in
    // and drops its result if the plugin was disabled meanwhile.
    private static int _generation;

    // Reverts this feature for Plugin.OnDisable: removes every community
    // badge from the live browser, frees the downloaded logo textures and
    // resets all statics so a later Initialize starts from scratch. Run AFTER
    // harmony.UnpatchSelf so no UpdateServerRow postfix re-adds a badge.
    // Idempotent and safe if Initialize never ran.
    internal static void Teardown()
    {
        try { EventManager.Unsubscribe<ServerBrowserRefreshRequested>(OnServerBrowserRefreshRequested); }
        catch { }
        _initialized = false;
        _generation++;

        try
        {
            var browser = ServerBrowserSort.CurrentBrowser();
            if (browser != null && browser.IsInitialized)
            {
                foreach (var kv in ServerBrowserSort.SnapshotRows(browser))
                    BadgeOn(ServerBrowserSort.NameCell(kv.Value))?.RemoveFromHierarchy();
            }
        }
        catch (Exception e) { Plugin.LogWarning("[OfficialBadges] teardown row cleanup failed: " + e.Message); }

        foreach (var tex in _logos.Values)
        {
            try { if (tex != null) UnityEngine.Object.Destroy(tex); }
            catch { }
        }
        _logos.Clear();
        _logoFailedAt.Clear();
        _logoPending.Clear();
        _byServer = new Dictionary<string, Community>();
        _lastFeedText = null;
        _lastFetchAt = -999f;
        _fetching = false;
    }

    private static void OnServerBrowserRefreshRequested(ServerBrowserRefreshRequested _) => RequestFeed();

    // Called by the QoL toggle so the badges appear / vanish on an open
    // browser without waiting for the next refresh.
    internal static void RefreshForCurrentBrowser()
    {
        try
        {
            _lastFetchAt = -999f;
            ApplyToAllRows();
            RequestFeed();
        }
        catch (Exception e) { Plugin.LogWarning("[OfficialBadges] refresh failed: " + e.Message); }
    }

    // ─────────────────────────── patches ──────────────────────────────────

    [HarmonyPatch(typeof(UIServerBrowser), "UpdateServerRow")]
    private static class Patch_UpdateServerRow
    {
        // UpdateServerRow re-runs whenever a row is created or re-styled
        // (ping result, identity toggle), so re-applying here keeps the
        // badge on every row.
        [HarmonyPostfix]
        static void Postfix(EndPoint endPoint, VisualElement row)
        {
            if (endPoint == null || row == null) return;
            try { ApplyToRow(endPoint, row); }
            catch (Exception e) { Plugin.LogWarning("[OfficialBadges] UpdateServerRow postfix failed: " + e.Message); }
        }
    }

    // ─────────────────────────── feed ─────────────────────────────────────

    private static void RequestFeed()
    {
        if (!Enabled || _fetching) return;
        if (Time.realtimeSinceStartup - _lastFetchAt < MinFetchInterval) return;
        var runner = AppearanceAPI.Runner;
        if (runner == null) return;

        _fetching = true;
        _lastFetchAt = Time.realtimeSinceStartup;
        runner.StartCoroutine(FetchFeed());
    }

    private static IEnumerator FetchFeed()
    {
        int generation = _generation;
        using var request = UnityWebRequest.Get(AppearanceAPI.BaseUrl + FeedPath);
        request.timeout = 10;
        yield return request.SendWebRequest();
        // Disabled while the request was in flight: Teardown already reset
        // _fetching, and a later Initialize may own it now.
        if (generation != _generation) yield break;
        _fetching = false;

        if (request.result != UnityWebRequest.Result.Success)
        {
            Plugin.LogWarning($"[OfficialBadges] feed fetch failed: {request.error}");
            yield break;
        }

        string text = request.downloadHandler.text;
        if (text == _lastFeedText) yield break;

        try
        {
            _byServer = ParseFeed(text);
            _lastFeedText = text;
        }
        catch (Exception e)
        {
            Plugin.LogWarning("[OfficialBadges] feed parse failed: " + e.Message);
            yield break;
        }

        PrefetchLogos();
        ApplyToAllRows();
    }

    // Start every logo download now. Rows that need one before it lands
    // register their own callback in GetLogo and fill in when it does.
    private static void PrefetchLogos()
    {
        var seen = new HashSet<string>();
        foreach (var c in _byServer.Values)
        {
            string path = c.logoSmallPath ?? c.logoPath;
            if (path != null && seen.Add(path))
                GetLogo(path, c.logoPath, _ => { });
        }
    }

    private static Dictionary<string, Community> ParseFeed(string text)
    {
        var root = JObject.Parse(text);
        var communities = new Dictionary<string, Community>();
        if (root["communities"] is JObject cs)
        {
            foreach (var kv in cs)
            {
                if (kv.Value is not JObject o) continue;
                communities[kv.Key] = new Community
                {
                    name          = (string)o["name"],
                    logoPath      = (string)o["logoPath"],
                    logoSmallPath = (string)o["logoSmallPath"],
                };
            }
        }

        var byServer = new Dictionary<string, Community>();
        if (root["servers"] is JObject ss)
        {
            foreach (var kv in ss)
            {
                string id = kv.Value?.ToString();
                if (id != null && communities.TryGetValue(id, out var c))
                    byServer[kv.Key] = c;
            }
        }
        return byServer;
    }

    // ─────────────────────────── rows ─────────────────────────────────────

    private static void ApplyToAllRows()
    {
        var browser = ServerBrowserSort.CurrentBrowser();
        if (browser == null || !browser.IsInitialized) return;
        foreach (var kv in ServerBrowserSort.SnapshotRows(browser))
        {
            try { ApplyToRow(kv.Key, kv.Value); }
            catch (Exception e) { Plugin.LogWarning("[OfficialBadges] row apply failed: " + e.Message); }
        }
    }

    private static void ApplyToRow(EndPoint endPoint, VisualElement row)
    {
        var nameCell = ServerBrowserSort.NameCell(row);
        if (nameCell == null) return;
        var badge = BadgeOn(nameCell) as Image;

        Community community = null;
        if (Enabled) _byServer.TryGetValue(ServerBrowserSort.MakeKey(endPoint), out community);
        string path = community?.logoSmallPath ?? community?.logoPath;
        if (path == null)
        {
            badge?.RemoveFromHierarchy();
            return;
        }

        if (badge == null)
        {
            badge = new Image
            {
                name = BadgeName,
                scaleMode = ScaleMode.ScaleToFit,
                // Not a Button and not pickable: the whole row is the click
                // target that joins the server, and a pickable element would
                // eat clicks meant for it.
                pickingMode = PickingMode.Ignore,
            };
            // The Name cell is a flex row, so the badge is a plain flex
            // child in front of NameLabel (after the favorite star, see
            // ServerBrowserSort.OrderNameCell). ScaleToFit keeps the logo
            // square and centred.
            badge.style.width = BadgeSize;
            badge.style.height = BadgeSize;
            badge.style.flexShrink = 0;
            badge.style.alignSelf = Align.Center;
        }

        if (badge.parent != nameCell) nameCell.Insert(0, badge);
        ServerBrowserSort.OrderNameCell(nameCell);

        // userData pins which logo this element is waiting for, so a late
        // download for a row that has since changed community is dropped.
        badge.userData = path;
        if (_logos.TryGetValue(path, out var cached) && cached != null)
        {
            badge.image = cached;
            badge.style.display = DisplayStyle.Flex;
            return;
        }

        // Hidden until the texture arrives, so a slow or failed download
        // leaves no empty gap beside the name.
        badge.style.display = DisplayStyle.None;
        var badgeRef = badge;
        GetLogo(path, community.logoPath, tex =>
        {
            if (tex == null || badgeRef.userData as string != path) return;
            badgeRef.image = tex;
            badgeRef.style.display = DisplayStyle.Flex;
        });
    }

    /// <summary>The badge element in a row's Name cell, if any.</summary>
    internal static VisualElement BadgeOn(VisualElement nameCell)
        => nameCell?.Q<Image>(BadgeName);

    // ─────────────────────────── logos ────────────────────────────────────

    private static void GetLogo(string path, string fallbackPath, Action<Texture2D> onDone)
    {
        if (_logos.TryGetValue(path, out var tex)) { onDone(tex); return; }
        if (_logoFailedAt.TryGetValue(path, out var failedAt)
            && Time.realtimeSinceStartup - failedAt < LogoRetryAfter)
        {
            onDone(null);
            return;
        }
        if (_logoPending.TryGetValue(path, out var waiting)) { waiting.Add(onDone); return; }

        var runner = AppearanceAPI.Runner;
        if (runner == null) { onDone(null); return; }
        _logoPending[path] = new List<Action<Texture2D>> { onDone };
        runner.StartCoroutine(DownloadLogo(path, fallbackPath));
    }

    private static IEnumerator DownloadLogo(string path, string fallbackPath)
    {
        int generation = _generation;
        byte[] bytes = null;
        long status = 0;
        using (var request = UnityWebRequest.Get(AppearanceAPI.BaseUrl + path))
        {
            request.timeout = 15;
            yield return request.SendWebRequest();
            status = request.responseCode;
            if (request.result == UnityWebRequest.Result.Success)
                bytes = request.downloadHandler.data;
        }

        // A logo uploaded before puckstats started writing 64px copies may
        // have no small file. Use the full-size one instead.
        if (bytes == null && status == 404 && fallbackPath != null && fallbackPath != path)
        {
            using var fallback = UnityWebRequest.Get(AppearanceAPI.BaseUrl + fallbackPath);
            fallback.timeout = 15;
            yield return fallback.SendWebRequest();
            if (fallback.result == UnityWebRequest.Result.Success)
                bytes = fallback.downloadHandler.data;
        }

        // Disabled mid-download: Teardown cleared the pending callbacks, so
        // decoding now would only leak a texture nothing owns.
        if (generation != _generation) yield break;

        Texture2D tex = null;
        if (bytes != null)
        {
            try
            {
                // Mip chain on: the 64px source is drawn at 32px, and
                // without mips the downscale aliases badly.
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                t.wrapMode = TextureWrapMode.Clamp;
                t.filterMode = FilterMode.Trilinear;
                if (t.LoadImage(bytes, true)) tex = t;
                else UnityEngine.Object.Destroy(t);
            }
            catch (Exception e) { Plugin.LogWarning("[OfficialBadges] logo decode failed: " + e.Message); }
        }

        if (tex != null)
        {
            _logos[path] = tex;
            _logoFailedAt.Remove(path);
        }
        else
        {
            _logoFailedAt[path] = Time.realtimeSinceStartup;
            Plugin.LogWarning($"[OfficialBadges] logo unavailable: {path} (HTTP {status})");
        }

        if (_logoPending.TryGetValue(path, out var callbacks))
        {
            _logoPending.Remove(path);
            foreach (var cb in callbacks)
            {
                try { cb(tex); }
                catch (Exception e) { Plugin.LogWarning("[OfficialBadges] logo callback failed: " + e.Message); }
            }
        }
    }
}
