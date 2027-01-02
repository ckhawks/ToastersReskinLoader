using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Steamworks;
using UI;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

using ToasterReskinLoader.ui;

namespace ToasterReskinLoader.social;

/// <summary>
/// Friends list enhancement: rich-presence-aware status labels, status-aware sorting
/// (offline friends included, at the bottom), a username filter, and per-friend Join
/// buttons.
///
/// TODO: the "which server a friend is on" display (server-name lookup) is currently
/// NON-FUNCTIONAL — the rich-presence server data doesn't resolve, so it never shows.
/// What works today: clearer online/offline status and sorting online friends to the top.
/// Don't surface server-location in UI/settings copy until this is fixed.
///
/// b1494: UIFriends is declarative. Its Render reconciles a KeyedElementList of friend
/// rows (friendRows) from SteamIntegrationManager.GetFriendSteamIds and sorts by name;
/// UpdateFriend paints one row. We replace Render (to list offline friends and sort by
/// status) and postfix UpdateFriend (to add the status labels and Join button), so the
/// vanilla row lifecycle stays in charge.
///
/// Toggle via <see cref="Enable"/> / <see cref="Disable"/>. Will eventually be driven
/// by a settings config option; for now the call site in Plugin.cs decides.
/// </summary>
public static class BetterFriendsList
{
    private static readonly Harmony _harmony = new Harmony(Plugin.MOD_GUID + ".bfl");

    // Cached reflection handles. Resolved once via AccessTools and reused so
    // the hot paths (Render prefix, rich-presence flush) don't pay the
    // GetField cost on every call.
    internal static readonly FieldInfo UIFriends_friendRows =
        AccessTools.Field(typeof(UIFriends), "friendRows");
    internal static readonly FieldInfo UIFriends_friendsList =
        AccessTools.Field(typeof(UIFriends), "friendsList");
    private static readonly MethodInfo UIView_MarkDirty =
        AccessTools.Method(typeof(UIView), "MarkDirty");

    // Steam pushes a friend's rich presence asynchronously after
    // RequestFriendRichPresence (or when they change servers). Those arrivals
    // fire FriendRichPresenceUpdate_t — NOT PersonaStateChange — so without
    // this callback we'd only ever see a friend's presence when something else
    // happens to repaint their row.
    private static Callback<FriendRichPresenceUpdate_t> _richPresenceCallback;

    // Puck's own AppID, cached so the rich-presence callback can filter out
    // updates from friends in OTHER games with a plain uint compare instead of
    // a P/Invoke per callback. With 500 friends the vast majority of RP traffic
    // is not Puck, so this early-out is the hot path.
    private static AppId_t _puckAppId;

    // Coalesce a burst of FriendRichPresenceUpdate_t (a playing friend sets ~9
    // keys, each firing separately) into a single refresh per frame. Callbacks
    // run on the main thread during RunCallbacks, so same-frame arrivals collect
    // here and flush once next frame — one re-sort, not one per key.
    private static readonly HashSet<string> _dirtyFriendIds = new HashSet<string>();
    private static bool _flushQueued;

    public static bool IsEnabled { get; private set; }

    // The friends view (a component on the UIManager object), or null before
    // the UI scene exists.
    internal static UIFriends View => GameSingleton<UIManager>.Instance?.GetComponent<UIFriends>();

    public static void Enable()
    {
        if (IsEnabled) return;

        // NOTE: the empty-IP rich-presence fix used to be applied here. It now lives in
        // its own standalone feature (RichPresenceIpFix, toggled in the Fixes section)
        // so it works even when this feature is off.

        var render = AccessTools.Method(typeof(UIFriends), "Render");
        var updateFriend = AccessTools.Method(typeof(UIFriends), "UpdateFriend");
        var handleShown = AccessTools.Method(typeof(UIView), "HandleShown");
        var handleHidden = AccessTools.Method(typeof(UIView), "HandleHidden");
        if (render == null || updateFriend == null || handleShown == null || handleHidden == null
            || UIFriends_friendRows == null || UIFriends_friendsList == null)
        {
            Plugin.LogError("BetterFriendsList: UIFriends members not found, feature unavailable on this build.");
            return;
        }

        try
        {
            _harmony.Patch(render,
                prefix: new HarmonyMethod(typeof(BFL_RenderPatch), nameof(BFL_RenderPatch.Prefix)));
            _harmony.Patch(updateFriend,
                postfix: new HarmonyMethod(typeof(BFL_UpdateFriendPatch), nameof(BFL_UpdateFriendPatch.Postfix)));
            // Mirror the FRIENDS panel's visibility onto a dim backdrop so it
            // reads as the modal it effectively is, and request rich presence
            // when it opens. UIFriends doesn't override HandleShown /
            // HandleHidden, so the base UIView methods run for it; the postfix
            // type-checks and returns immediately for every other view.
            _harmony.Patch(handleShown,
                postfix: new HarmonyMethod(typeof(BFL_FriendsVisibilityPatch), nameof(BFL_FriendsVisibilityPatch.Postfix)));
            _harmony.Patch(handleHidden,
                postfix: new HarmonyMethod(typeof(BFL_FriendsVisibilityPatch), nameof(BFL_FriendsVisibilityPatch.Postfix)));
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BetterFriendsList: patching failed: {ex.Message}");
            _harmony.UnpatchSelf();
            return;
        }

        // Re-read + re-paint a friend as soon as their rich presence actually
        // arrives. Steamworks dispatches this on the main thread during
        // RunCallbacks, so it's safe to touch UI directly.
        if (SteamManager.IsInitialized)
        {
            _puckAppId = SteamUtils.GetAppID();
            _richPresenceCallback = Callback<FriendRichPresenceUpdate_t>.Create(OnFriendRichPresenceUpdate);
        }

        IsEnabled = true;
        Plugin.Log("BetterFriendsList enabled.");

        // Rebuild the rows through our patched Render so every row gets the
        // status labels, not just ones created from now on.
        try
        {
            var view = View;
            FriendsListHelper.ResetRows(view);
            if (view != null && view.IsVisible)
                FriendsListHelper.OnPanelShown(view);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BFL initial refresh failed: {ex.Message}");
        }
    }

    private static void OnFriendRichPresenceUpdate(FriendRichPresenceUpdate_t data)
    {
        if (!IsEnabled)
            return;

        try
        {
            // Cheap early-outs first — this fires for every friend's every RP
            // key change across ALL games, so with 500 friends it must stay
            // near-free for the cases we don't care about.

            // Not Puck? Ignore (friend is in another game / general presence).
            if (data.m_nAppID != _puckAppId)
                return;

            // Panel closed? Nothing to update — the next panel-open render
            // re-reads whatever's current, so defer the work.
            if (!FriendsListHelper.FriendsPanelVisible)
                return;

            // Collect; a single flush next frame handles the whole burst.
            lock (_dirtyFriendIds)
                _dirtyFriendIds.Add(data.m_steamIDFriend.ToString());

            if (!_flushQueued)
            {
                _flushQueued = true;
                MainThread.Run(FlushDirtyFriends);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BFL rich-presence update failed: {ex.Message}");
        }
    }

    private static void FlushDirtyFriends()
    {
        _flushQueued = false;

        List<string> ids;
        lock (_dirtyFriendIds)
        {
            if (_dirtyFriendIds.Count == 0)
                return;
            ids = _dirtyFriendIds.ToList();
            _dirtyFriendIds.Clear();
        }

        var view = View;
        if (view == null || !view.IsInitialized)
            return;
        if (UIFriends_friendRows.GetValue(view) is not KeyedElementList<string> rows)
            return;

        Plugin.LogDebug($"BFL: flushing {ids.Count} rich-presence update(s)");
        foreach (var steamId in ids)
        {
            try
            {
                // Re-runs vanilla UpdateFriend and our postfix for this row
                // only. The postfix only reads presence; it never re-requests
                // it, which would re-trigger this callback.
                rows.Update(steamId);
            }
            catch (Exception ex)
            {
                Plugin.LogError($"BFL flush of {steamId} failed: {ex.Message}");
            }
        }
        rows.Sort(FriendsListHelper.CompareFriends);
    }

    // Also the Plugin.OnDisable teardown entry point: owns its own Harmony
    // instance, so order relative to the main harmony.UnpatchSelf does not
    // matter. Idempotent.
    public static void Disable()
    {
        if (!IsEnabled) return;
        try { _harmony.UnpatchSelf(); }
        catch (Exception ex) { Plugin.LogError($"BFL unpatch failed: {ex.Message}"); }
        try { _richPresenceCallback?.Dispose(); }
        catch (Exception ex) { Plugin.LogError($"BFL callback dispose failed: {ex.Message}"); }
        _richPresenceCallback = null;
        lock (_dirtyFriendIds)
            _dirtyFriendIds.Clear();
        _flushQueued = false;
        FriendsListHelper.FriendsPanelVisible = false;
        FriendsListHelper.FriendInfoCache.Clear();
        FriendsListHelper.RemoveDimOverlay();
        IsEnabled = false;
        Plugin.Log("BetterFriendsList disabled.");

        // Rebuild the friends list using the vanilla flow so the BFL-added
        // status/detail labels, Join buttons and filter disappear immediately.
        try
        {
            var view = View;
            FriendsListHelper.RemoveSearchField(view);
            FriendsListHelper.ResetRows(view);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BFL vanilla rebuild on disable failed: {ex.Message}");
        }
        FriendsListHelper.ResetState();
    }

    internal static void MarkDirty(UIFriends view)
    {
        if (view == null) return;
        try { UIView_MarkDirty?.Invoke(view, null); }
        catch (Exception ex) { Plugin.LogError($"BFL MarkDirty failed: {ex.Message}"); }
    }
}

// Replaces UIFriends.Render: vanilla lists online friends only and sorts by name.
public static class BFL_RenderPatch
{
    public static bool Prefix(UIFriends __instance)
    {
        if (!SteamManager.IsConnected)
            return false;

        if (BetterFriendsList.UIFriends_friendRows.GetValue(__instance) is not KeyedElementList<string> rows)
            return true;

        // Reconcile re-runs UpdateFriend (and our postfix) for every listed
        // friend, so the info cache the sort reads is fresh.
        rows.Reconcile(SteamIntegrationManager.GetFriendSteamIds(true));
        rows.Sort(FriendsListHelper.CompareFriends);

        var friendsList = BetterFriendsList.UIFriends_friendsList.GetValue(__instance) as VisualElement;
        FriendsListHelper.EnsureSearchField(friendsList);
        FriendsListHelper.ApplyFilter(friendsList);
        FriendsListHelper.FetchMissingServerNames();
        return false;
    }
}

// Runs after vanilla painted avatar / username / invite state on a row.
public static class BFL_UpdateFriendPatch
{
    public static void Postfix(string steamId, VisualElement row)
    {
        if (ApplicationManager.IsDedicatedGameServer || string.IsNullOrEmpty(steamId) || row == null)
            return;
        try
        {
            var info = FriendsListHelper.BuildFriendInfo(steamId);
            if (info == null)
                return;
            FriendsListHelper.FriendInfoCache[steamId] = info;

            ServerPreviewData cachedPreview = null;
            if (info.Presence != null && !string.IsNullOrEmpty(info.Presence.PlayerGroup))
                cachedPreview = FriendsListHelper.LookupServerPreview(info.Presence.PlayerGroup);

            FriendsListHelper.UpdateOrAddStatusLabels(row, info, cachedPreview);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BFL UpdateFriend postfix failed for {steamId}: {ex.Message}");
        }
    }
}

public static class BFL_FriendsVisibilityPatch
{
    public static void Postfix(UIView __instance)
    {
        if (__instance is UIFriends f)
        {
            // Cheap flag the RP callback reads to skip work while the panel is
            // closed.
            FriendsListHelper.FriendsPanelVisible = f.IsVisible;
            FriendsListHelper.UpdateDimOverlay(f);
            if (f.IsVisible)
                FriendsListHelper.OnPanelShown(f);
        }
    }
}

public static class FriendsListHelper
{
    private static readonly Dictionary<string, ServerPreviewData> _serverCache = new Dictionary<string, ServerPreviewData>();
    private static readonly Dictionary<ushort, string> _portToEndpointKey = new Dictionary<ushort, string>();
    private static bool _refreshInProgress = false;
    private static VisualElement _dimOverlay;
    private const string SearchContainerName = "trl-bfl-search-container";

    // Set by BFL_FriendsVisibilityPatch on the FRIENDS panel's show/hide. The
    // rich-presence callback reads this to avoid doing work while the panel
    // is closed.
    public static bool FriendsPanelVisible;

    // Drop every row and let the view rebuild them on its next render, so a
    // toggle takes effect on rows that already exist.
    internal static void ResetRows(UIFriends view)
    {
        if (view == null || !view.IsInitialized) return;
        if (BetterFriendsList.UIFriends_friendRows.GetValue(view) is KeyedElementList<string> rows)
            rows.Clear();
        BetterFriendsList.MarkDirty(view);
    }

    // Ask Steam for the rich presence of every friend currently in Puck, once
    // per panel open. Friends outside Puck have no Puck presence to show, and
    // requesting for all of them would only feed the callback more traffic to
    // filter out. The answers arrive through FriendRichPresenceUpdate_t.
    internal static void OnPanelShown(UIFriends view)
    {
        if (!SteamManager.IsInitialized) return;
        try
        {
            var puckAppId = SteamUtils.GetAppID();
            int friendCount = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < friendCount; i++)
            {
                var steamId = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendGamePlayed(steamId, out var gameInfo)
                    && gameInfo.m_gameID.AppID() == puckAppId)
                    SteamFriends.RequestFriendRichPresence(steamId);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"BFL presence request failed: {ex.Message}");
        }
    }

    public static void UpdateDimOverlay(UIFriends uiFriends)
    {
        if (uiFriends == null) return;
        var view = uiFriends.View;
        if (view == null || view.parent == null) return;

        var host = view.parent;
        if (_dimOverlay == null || _dimOverlay.parent != host)
        {
            _dimOverlay?.RemoveFromHierarchy();
            _dimOverlay = new VisualElement();
            _dimOverlay.name = "trl-bfl-dim";
            _dimOverlay.style.position = Position.Absolute;
            _dimOverlay.style.top = 0;
            _dimOverlay.style.left = 0;
            _dimOverlay.style.right = 0;
            _dimOverlay.style.bottom = 0;
            _dimOverlay.style.backgroundColor = new StyleColor(new Color(0f, 0f, 0f, 0.55f));
            // Insert before FriendsView so it sits underneath in z-order
            // (UI Toolkit stacks later siblings on top). Default pickingMode
            // (Position) absorbs background clicks — matches existing modal
            // behavior of the panel.
            int viewIdx = host.IndexOf(view);
            host.Insert(Math.Max(0, viewIdx), _dimOverlay);
        }

        _dimOverlay.style.display = uiFriends.IsVisible
            ? DisplayStyle.Flex
            : DisplayStyle.None;
    }

    public static void RemoveDimOverlay()
    {
        if (_dimOverlay != null)
        {
            _dimOverlay.RemoveFromHierarchy();
            _dimOverlay = null;
        }
    }

    public static readonly Dictionary<string, FriendInfo> FriendInfoCache = new Dictionary<string, FriendInfo>();

    // Online-in-Puck first, then online, then away/busy, then offline; name
    // within each tier. Friends with no cached info yet go last.
    internal static readonly Comparison<string> CompareFriends = CompareFriendIds;

    private static int CompareFriendIds(string steamIdA, string steamIdB)
    {
        FriendInfo infoA = null, infoB = null;
        if (steamIdA != null) FriendInfoCache.TryGetValue(steamIdA, out infoA);
        if (steamIdB != null) FriendInfoCache.TryGetValue(steamIdB, out infoB);

        if (infoA == null && infoB == null) return 0;
        if (infoA == null) return 1;
        if (infoB == null) return -1;

        int cmp = infoB.IsInPuck.CompareTo(infoA.IsInPuck);
        if (cmp != 0) return cmp;

        bool aOnline = !infoA.IsInOtherGame && infoA.State == EPersonaState.k_EPersonaStateOnline;
        bool bOnline = !infoB.IsInOtherGame && infoB.State == EPersonaState.k_EPersonaStateOnline;
        cmp = bOnline.CompareTo(aOnline);
        if (cmp != 0) return cmp;

        bool aAway = infoA.State == EPersonaState.k_EPersonaStateBusy ||
                     infoA.State == EPersonaState.k_EPersonaStateAway ||
                     infoA.State == EPersonaState.k_EPersonaStateSnooze;
        bool bAway = infoB.State == EPersonaState.k_EPersonaStateBusy ||
                     infoB.State == EPersonaState.k_EPersonaStateAway ||
                     infoB.State == EPersonaState.k_EPersonaStateSnooze;
        cmp = bAway.CompareTo(aAway);
        if (cmp != 0) return cmp;

        bool aOffline = infoA.State == EPersonaState.k_EPersonaStateOffline;
        bool bOffline = infoB.State == EPersonaState.k_EPersonaStateOffline;
        cmp = aOffline.CompareTo(bOffline);
        if (cmp != 0) return cmp;

        return string.Compare(infoA.Username, infoB.Username, StringComparison.OrdinalIgnoreCase);
    }

    // Case-insensitive substring filter on username. Empty string = show all.
    // Persisted across renders so Steam state changes don't drop the filter.
    private static string _searchFilter = "";

    // The FRIENDS title row we switch to a row layout for the search field,
    // with its inline styles from before, so RemoveSearchField can put the
    // vanilla layout back.
    private static VisualElement _restyledTitleHost;
    private static StyleEnum<FlexDirection> _titleHostFlexDirection;
    private static StyleEnum<Align> _titleHostAlignItems;

    // Resets every static this helper keeps, for BetterFriendsList.Disable,
    // so a later Enable starts from a clean slate.
    internal static void ResetState()
    {
        _searchFilter = "";
        _refreshInProgress = false;
        _lastFetchAt = -999f;
        FriendsPanelVisible = false;
        FriendInfoCache.Clear();
        lock (_serverCache)
        {
            _serverCache.Clear();
            _portToEndpointKey.Clear();
        }
        RemoveDimOverlay();
    }

    internal static void EnsureSearchField(VisualElement friendsList)
    {
        if (friendsList == null) return;
        const string containerName = SearchContainerName;

        // Look for the FRIENDS title — search RECURSIVELY in each ancestor's
        // subtree (the title may be a grandchild, not a direct child), starting
        // from the "Friends" container that holds the list.
        Label titleLabel = null;
        VisualElement titleHost = null;
        for (var p = friendsList.parent; p != null && titleLabel == null; p = p.parent)
        {
            foreach (var lbl in p.Query<Label>().ToList())
            {
                if (lbl == null || string.IsNullOrEmpty(lbl.text)) continue;
                // Skip labels that live inside the friends list itself (those
                // are friend rows, not the header).
                bool insideList = false;
                for (var a = lbl.parent; a != null; a = a.parent)
                {
                    if (a == friendsList) { insideList = true; break; }
                }
                if (insideList) continue;

                string t = lbl.text.Trim();
                // Exact-match only — vanilla title is the uppercase word
                // "FRIENDS". Substring/StartsWith matches risk picking up
                // sibling labels like "Friends online: 3".
                if (t.Equals("FRIENDS", StringComparison.Ordinal) ||
                    t.Equals("Friends", StringComparison.Ordinal))
                {
                    titleLabel = lbl;
                    titleHost = lbl.parent;
                    break;
                }
            }
            // Don't walk above the panel root.
            if (p.parent == null) break;
        }

        VisualElement insertParent = titleHost ?? friendsList.parent;
        if (insertParent == null) return;
        if (insertParent.Q<VisualElement>(containerName) != null) return;

        // Mirror the mod menu's "Filter: [ ___ ]" layout: a row container that
        // grows to fill and pushes its contents right.
        var searchContainer = new VisualElement();
        searchContainer.name = containerName;
        searchContainer.style.flexDirection = FlexDirection.Row;
        searchContainer.style.alignItems = Align.Center;
        searchContainer.style.flexGrow = 1;
        searchContainer.style.justifyContent = Justify.FlexEnd;
        searchContainer.style.marginRight = 8;

        var searchLabel = new Label("Filter:");
        searchLabel.style.fontSize = 16;
        searchLabel.style.color = new Color(0.6f, 0.6f, 0.6f);
        searchLabel.style.marginRight = 6;
        searchContainer.Add(searchLabel);

        var field = new TextField();
        field.value = _searchFilter;
        field.style.width = 200;
        field.style.fontSize = 16;
        field.RegisterCallback<AttachToPanelEvent>(_ =>
        {
            ToasterReskinLoader.ui.VanillaUIRetheme.RecolorTree(field);
            var input = field.Q(className: "unity-base-text-field__input");
            if (input != null)
            {
                input.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
                input.style.color = Color.white;
                input.style.paddingLeft = 8;
                input.style.paddingRight = 8;
                input.style.paddingTop = 4;
                input.style.paddingBottom = 4;
            }
        });
        field.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            _searchFilter = evt.newValue ?? "";
            ApplyFilter(friendsList);
        });
        searchContainer.Add(field);

        if (titleLabel != null && titleHost != null)
        {
            // The host might be column-laid-out by vanilla; force it to row so
            // the search container sits next to the FRIENDS label instead of
            // dropping below it. Keep cross-axis centered to vertically align.
            if (_restyledTitleHost != titleHost)
            {
                _restyledTitleHost = titleHost;
                _titleHostFlexDirection = titleHost.style.flexDirection;
                _titleHostAlignItems = titleHost.style.alignItems;
            }
            titleHost.style.flexDirection = FlexDirection.Row;
            titleHost.style.alignItems = Align.Center;
            int titleIdx = titleHost.IndexOf(titleLabel);
            titleHost.Insert(titleIdx + 1, searchContainer);
        }
        else
        {
            int listIdx = insertParent.IndexOf(friendsList);
            insertParent.Insert(Math.Max(0, listIdx), searchContainer);
        }
    }

    internal static void RemoveSearchField(UIFriends view)
    {
        try
        {
            view?.View?.Q<VisualElement>(SearchContainerName)?.RemoveFromHierarchy();
        }
        catch { }
        try
        {
            if (_restyledTitleHost != null)
            {
                _restyledTitleHost.style.flexDirection = _titleHostFlexDirection;
                _restyledTitleHost.style.alignItems = _titleHostAlignItems;
            }
        }
        catch { }
        _restyledTitleHost = null;
    }

    internal static void ApplyFilter(VisualElement friendsList)
    {
        if (friendsList == null) return;
        string q = (_searchFilter ?? "").Trim();
        bool empty = q.Length == 0;
        foreach (var child in friendsList.Children())
        {
            string username = null;
            // Match the username label by name. The status / detail labels we
            // inject also live in the row, so Q<Label>() (first descendant)
            // would drift if the row template ever reorders.
            var lbl = child.Q<Label>("UsernameLabel");
            if (lbl != null) username = lbl.text;
            bool match = empty
                || (!string.IsNullOrEmpty(username)
                    && username.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            child.style.display = match ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }

    // Reads one friend's persona + Puck presence from Steam's local cache.
    // Never requests presence (see OnPanelShown), so it is safe to call from
    // the rich-presence flush.
    internal static FriendInfo BuildFriendInfo(string steamId)
    {
        if (!SteamManager.IsInitialized || !ulong.TryParse(steamId, out var raw))
            return null;

        var puckAppId = SteamUtils.GetAppID();
        var sid = new CSteamID(raw);

        FriendGameInfo_t gameInfo;
        bool isInGame = SteamFriends.GetFriendGamePlayed(sid, out gameInfo);
        bool isInPuck = isInGame && gameInfo.m_gameID.AppID() == puckAppId;

        // Puck's rich presence carries an empty IP (host never sets
        // ServerManager.IpAddress), so probe Steam's own game-server tracking
        // as an alternate IP source. If m_unGameIP is non-zero we can ping it.
        string username = SteamFriends.GetFriendPersonaName(sid);
        if (isInPuck && Plugin.modSettings.DebugLoggingModeEnabled)
            Plugin.LogDebug(
                $"BFL GameInfo {username}: gameIP={FormatSteamGameIp(gameInfo.m_unGameIP)} " +
                $"gamePort={gameInfo.m_usGamePort} queryPort={gameInfo.m_usQueryPort} " +
                $"lobby={gameInfo.m_steamIDLobby}");

        PuckPresence presence = null;
        if (isInPuck)
        {
            presence = new PuckPresence
            {
                Status = SteamFriends.GetFriendRichPresence(sid, "status"),
                Team = SteamFriends.GetFriendRichPresence(sid, "team"),
                Role = SteamFriends.GetFriendRichPresence(sid, "role"),
                Score = SteamFriends.GetFriendRichPresence(sid, "score"),
                Phase = SteamFriends.GetFriendRichPresence(sid, "phase"),
                Connect = SteamFriends.GetFriendRichPresence(sid, "connect"),
                PlayerGroup = SteamFriends.GetFriendRichPresence(sid, "steam_player_group"),
                PlayerGroupSize = SteamFriends.GetFriendRichPresence(sid, "steam_player_group_size"),
            };
        }

        var info = new FriendInfo
        {
            SteamId = steamId,
            Username = username,
            State = SteamFriends.GetFriendPersonaState(sid),
            IsInPuck = isInPuck,
            IsInOtherGame = isInGame && !isInPuck,
            Presence = presence
        };

        if (isInPuck)
            LogPresenceDiagnostics("update", sid, info);

        return info;
    }

    // Ping the servers of in-Puck friends whose server preview we don't have
    // yet, then repaint their detail labels. One fetch in flight at a time,
    // and at most one per FetchIntervalSeconds: Render runs on every persona
    // change while the panel is open, and an unresolvable server would
    // otherwise be re-pinged on each one.
    private const float FetchIntervalSeconds = 10f;
    private static float _lastFetchAt = -999f;

    internal static void FetchMissingServerNames()
    {
        if (_refreshInProgress) return;
        if (Time.realtimeSinceStartup - _lastFetchAt < FetchIntervalSeconds) return;

        bool needsServerNames = false;
        foreach (var kvp in FriendInfoCache)
        {
            var f = kvp.Value;
            if (f.IsInPuck && f.Presence != null &&
                !string.IsNullOrEmpty(f.Presence.PlayerGroup) &&
                LookupServerPreview(f.Presence.PlayerGroup) == null)
            {
                needsServerNames = true;
                break;
            }
        }
        if (!needsServerNames) return;

        _refreshInProgress = true;
        _lastFetchAt = Time.realtimeSinceStartup;
        ServerNameFetcher.FetchServerNames((results) =>
        {
            _refreshInProgress = false;
            // The feature was turned off (or the plugin disabled) while the
            // pings were out; don't repopulate state Disable just cleared.
            if (!BetterFriendsList.IsEnabled)
                return;

            lock (_serverCache)
            {
                foreach (var kvp in results)
                {
                    _serverCache[kvp.Key] = kvp.Value;
                    int colonIdx = kvp.Key.LastIndexOf(':');
                    if (colonIdx > 0)
                    {
                        ushort port;
                        if (ushort.TryParse(kvp.Key.Substring(colonIdx + 1), out port))
                            _portToEndpointKey[port] = kvp.Key;
                    }
                }
            }

            UpdateServerLabels();
        });
    }

    internal static void UpdateOrAddStatusLabels(VisualElement container, FriendInfo friend, ServerPreviewData preview)
    {
        string statusText = GetStatusText(friend);
        Color statusColor = GetStatusColor(friend);
        string detailText = GetDetailText(friend, preview);

        var friendElForMargin = container.Q<Friend>("Friend");
        if (friendElForMargin != null)
            ApplyInviteMargin(friendElForMargin);

        var statusLabel = container.Q<Label>("StatusLabel");
        if (statusLabel != null)
        {
            statusLabel.text = statusText;
            statusLabel.style.color = statusColor;

            var detailLabel = container.Q<Label>("DetailLabel");
            if (friend.IsInPuck)
            {
                if (detailLabel != null)
                {
                    detailLabel.text = detailText ?? "...";
                }
                else
                {
                    var infoColumn = container.Q("InfoColumn");
                    if (infoColumn != null)
                    {
                        var newDetail = new Label(detailText ?? "...");
                        newDetail.name = "DetailLabel";
                        newDetail.style.fontSize = 9;
                        newDetail.style.color = new Color(0.7f, 0.7f, 0.7f);
                        newDetail.style.marginTop = -1;
                        newDetail.style.overflow = Overflow.Visible;
                        infoColumn.Add(newDetail);
                    }
                }
            }
            else if (detailLabel != null)
            {
                detailLabel.RemoveFromHierarchy();
            }

            var friendEl = container.Q<Friend>("Friend");
            if (friendEl != null)
            {
                // The button carries the endpoint it joins; replace it when
                // the friend moved server or left Puck.
                var existingJoin = friendEl.Q("JoinButtonContainer");
                string target = friend.IsInPuck ? friend.Presence?.PlayerGroup : null;
                if (existingJoin != null && existingJoin.userData as string != target)
                    existingJoin.RemoveFromHierarchy();
                if (friend.IsInPuck)
                    AddJoinButton(friendEl, friend);
            }
            return;
        }

        AddStatusLabelsImmediate(container, friend, preview);
    }

    private static void AddStatusLabelsImmediate(VisualElement container, FriendInfo friend, ServerPreviewData preview)
    {
        string statusText = GetStatusText(friend);
        Color statusColor = GetStatusColor(friend);
        string detailText = GetDetailText(friend, preview);

        var friendEl = container.Q<Friend>("Friend");
        if (friendEl == null)
            return;

        ApplyInviteMargin(friendEl);

        var userElement = friendEl.User;
        if (userElement == null)
            userElement = friendEl.Q<User>("User");
        if (userElement == null)
            return;

        var usernameLabel = userElement.Q<Label>("UsernameLabel");
        if (usernameLabel == null || userElement.Q("StatusLabel") != null)
            return;

        var parent = usernameLabel.parent;
        if (parent == null)
            return;

        int idx = parent.IndexOf(usernameLabel);

        var column = new VisualElement();
        column.name = "InfoColumn";
        column.style.flexDirection = FlexDirection.Column;
        column.style.flexGrow = 1;
        column.style.justifyContent = Justify.Center;

        parent.Remove(usernameLabel);
        column.Add(usernameLabel);

        var statusLabel = new Label(statusText);
        statusLabel.name = "StatusLabel";
        statusLabel.style.fontSize = 10;
        statusLabel.style.color = statusColor;
        statusLabel.style.marginTop = -2;
        column.Add(statusLabel);

        if (friend.IsInPuck)
        {
            var detailLabel = new Label(detailText ?? "...");
            detailLabel.name = "DetailLabel";
            detailLabel.style.fontSize = 9;
            detailLabel.style.color = new Color(0.7f, 0.7f, 0.7f);
            detailLabel.style.marginTop = -1;
            detailLabel.style.overflow = Overflow.Visible;
            column.Add(detailLabel);
        }

        parent.Insert(idx, column);

        AddJoinButton(friendEl, friend);

        container.style.height = StyleKeyword.Auto;
        container.style.overflow = Overflow.Visible;
        friendEl.style.height = StyleKeyword.Auto;
        friendEl.style.overflow = Overflow.Visible;

        var userContainer = container.Q("UserContainer");
        if (userContainer != null)
        {
            userContainer.style.height = StyleKeyword.Auto;
            userContainer.style.overflow = Overflow.Visible;
        }

        userElement.style.height = StyleKeyword.Auto;
        userElement.style.overflow = Overflow.Visible;
    }

    private static void ApplyInviteMargin(VisualElement friendEl)
    {
        var invite = friendEl.Q("InviteIconButtonContainer");
        if (invite != null)
            invite.style.marginRight = 16;
    }

    private static void AddJoinButton(VisualElement friendEl, FriendInfo friend)
    {
        if (!friend.IsInPuck || friend.Presence == null)
            return;

        string pg = friend.Presence.PlayerGroup;
        if (string.IsNullOrEmpty(pg))
            return;

        int colonIdx = pg.LastIndexOf(':');
        if (colonIdx <= 0)
            return;

        ushort port;
        if (!ushort.TryParse(pg.Substring(colonIdx + 1), out port))
            return;

        if (friendEl.Q("JoinButtonContainer") != null)
            return;

        var inviteContainer = friendEl.Q("InviteIconButtonContainer");
        if (inviteContainer == null)
            return;

        InsertJoinButton(friendEl, inviteContainer, friend);
    }

    private static void InsertJoinButton(VisualElement friendEl, VisualElement inviteContainer, FriendInfo friend)
    {
        string pg = friend.Presence.PlayerGroup;
        int colonIdx = pg.LastIndexOf(':');
        string ip = pg.Substring(0, colonIdx);
        ushort port;
        if (!ushort.TryParse(pg.Substring(colonIdx + 1), out port))
            return;

        var parent = inviteContainer.parent;
        if (parent == null)
            return;

        var joinBtn = new Button(() =>
        {
            Plugin.Log($"BFL: joining {ip}:{port}");
            EventManager.Trigger(new ServerJoinRequested(ip, port, ""));
        });
        joinBtn.name = "JoinButtonContainer";
        joinBtn.text = "Join";
        joinBtn.userData = pg;

        foreach (var cls in inviteContainer.GetClasses())
            joinBtn.AddToClassList(cls);

        // The copied icon-button classes leave the button transparent — give it
        // a solid "positive action" green so it reads as a real button.
        var idle = new Color(0.20f, 0.52f, 0.30f);
        var hover = new Color(0.26f, 0.62f, 0.37f);
        joinBtn.style.backgroundColor = new StyleColor(idle);
        joinBtn.style.color = Color.white;
        joinBtn.style.paddingLeft = 10;
        joinBtn.style.paddingRight = 10;
        joinBtn.style.paddingTop = 3;
        joinBtn.style.paddingBottom = 3;
        joinBtn.style.borderTopLeftRadius = 3;
        joinBtn.style.borderTopRightRadius = 3;
        joinBtn.style.borderBottomLeftRadius = 3;
        joinBtn.style.borderBottomRightRadius = 3;
        joinBtn.style.marginRight = 4;

        joinBtn.RegisterCallback<MouseEnterEvent>(_ => joinBtn.style.backgroundColor = new StyleColor(hover));
        joinBtn.RegisterCallback<MouseLeaveEvent>(_ => joinBtn.style.backgroundColor = new StyleColor(idle));

        int inviteIdx = parent.IndexOf(inviteContainer);
        parent.Insert(inviteIdx, joinBtn);
    }

    // Passive diagnostic: dump every rich-presence key/value Steam actually
    // hands us for a friend, plus the resolved server preview. Gated behind the
    // Developer "Debug Logging" toggle so it never spams normal users. This is
    // the fast way to see WHICH half is failing (empty steam_player_group vs.
    // TCP ping) instead of guessing.
    // FriendGameInfo_t.m_unGameIP is a uint in host byte order (Steamworks.NET
    // hands it back already flipped). 0 means Steam has no server IP for them.
    internal static string FormatSteamGameIp(uint ip)
    {
        if (ip == 0) return "0.0.0.0";
        return $"{(ip >> 24) & 0xFF}.{(ip >> 16) & 0xFF}.{(ip >> 8) & 0xFF}.{ip & 0xFF}";
    }

    internal static void LogPresenceDiagnostics(string context, CSteamID sid, FriendInfo friend)
    {
        if (!Plugin.modSettings.DebugLoggingModeEnabled)
            return;

        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"BFL RP[{context}] {friend.Username} ({sid}) inPuck={friend.IsInPuck}");

            int keyCount = SteamFriends.GetFriendRichPresenceKeyCount(sid);
            sb.Append($" keys={keyCount}:");
            for (int i = 0; i < keyCount; i++)
            {
                string key = SteamFriends.GetFriendRichPresenceKeyByIndex(sid, i);
                string val = SteamFriends.GetFriendRichPresence(sid, key);
                sb.Append($" [{key}={val}]");
            }

            if (friend.Presence != null && !string.IsNullOrEmpty(friend.Presence.PlayerGroup))
            {
                var preview = LookupServerPreview(friend.Presence.PlayerGroup);
                sb.Append(preview != null
                    ? $" => preview name=\"{preview.name}\" {preview.players}/{preview.maxPlayers}"
                    : $" => preview NOT resolved for group '{friend.Presence.PlayerGroup}'");
            }

            Plugin.LogDebug(sb.ToString());
        }
        catch (Exception ex)
        {
            Plugin.LogDebug($"BFL RP diag failed: {ex.Message}");
        }
    }

    public static ServerPreviewData LookupServerPreview(string playerGroup)
    {
        lock (_serverCache)
        {
            ServerPreviewData preview;
            if (_serverCache.TryGetValue(playerGroup, out preview))
                return preview;

            int colonIdx = playerGroup.LastIndexOf(':');
            if (colonIdx > 0)
            {
                ushort port;
                if (ushort.TryParse(playerGroup.Substring(colonIdx + 1), out port))
                {
                    string endpointKey;
                    if (_portToEndpointKey.TryGetValue(port, out endpointKey))
                    {
                        if (_serverCache.TryGetValue(endpointKey, out preview))
                            return preview;
                    }
                }
            }
        }
        return null;
    }

    // Repaint the detail line of every listed in-Puck friend whose server
    // preview has resolved.
    private static void UpdateServerLabels()
    {
        var view = BetterFriendsList.View;
        if (view == null || !view.IsInitialized)
            return;
        if (BetterFriendsList.UIFriends_friendRows.GetValue(view) is not KeyedElementList<string> rows)
            return;

        foreach (var kvp in rows.Rows)
        {
            if (!FriendInfoCache.TryGetValue(kvp.Key, out var friend))
                continue;
            if (friend.Presence == null || string.IsNullOrEmpty(friend.Presence.PlayerGroup))
                continue;

            var preview = LookupServerPreview(friend.Presence.PlayerGroup);
            if (preview == null)
                continue;

            if (kvp.Value.Q("DetailLabel") is Label label)
                label.text = GetDetailText(friend, preview);
        }
    }

    private static string GetStatusText(FriendInfo friend)
    {
        if (friend.IsInPuck && friend.Presence != null)
        {
            string status = friend.Presence.Status;
            if (!string.IsNullOrEmpty(status))
                return status;
            return "Playing Puck";
        }
        if (friend.IsInOtherGame)
            return "In Other Game";

        switch (friend.State)
        {
            case EPersonaState.k_EPersonaStateOffline: return "Offline";
            case EPersonaState.k_EPersonaStateOnline: return "Online";
            case EPersonaState.k_EPersonaStateBusy: return "Busy";
            case EPersonaState.k_EPersonaStateAway: return "Away";
            case EPersonaState.k_EPersonaStateSnooze: return "Snooze";
            case EPersonaState.k_EPersonaStateLookingToTrade: return "Looking to Trade";
            case EPersonaState.k_EPersonaStateLookingToPlay: return "Looking to Play";
            default: return "Online";
        }
    }

    // Puck server names can embed TMP rich-text size tags (e.g. "<size=12>...</size>")
    // that would render literally in our plain UITK detail label. Strip them.
    private static string StripSizeTags(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        return System.Text.RegularExpressions.Regex.Replace(
            name, "</?size[^>]*>", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static string GetDetailText(FriendInfo friend, ServerPreviewData preview)
    {
        if (!friend.IsInPuck || friend.Presence == null)
            return null;

        var parts = new List<string>();

        if (preview != null && !string.IsNullOrEmpty(preview.name))
        {
            string name = StripSizeTags(preview.name).Trim();
            if (name.Length > 0)
                parts.Add(name);
        }

        string teamRole = "";
        if (!string.IsNullOrEmpty(friend.Presence.Team))
            teamRole += friend.Presence.Team;
        if (!string.IsNullOrEmpty(friend.Presence.Role))
        {
            if (teamRole.Length > 0) teamRole += " ";
            teamRole += friend.Presence.Role;
        }
        if (teamRole.Length > 0)
            parts.Add(teamRole);

        if (!string.IsNullOrEmpty(friend.Presence.Score))
        {
            string score = friend.Presence.Score.Trim().TrimStart('|').Trim();
            if (score.Length > 0)
                parts.Add(score);
        }

        if (preview != null)
            parts.Add($"{preview.players}/{preview.maxPlayers}");
        else if (!string.IsNullOrEmpty(friend.Presence.PlayerGroupSize))
            parts.Add(friend.Presence.PlayerGroupSize + (friend.Presence.PlayerGroupSize == "1" ? " player" : " players"));

        if (parts.Count == 0)
            return null;

        return string.Join(" | ", parts);
    }

    private static Color GetStatusColor(FriendInfo friend)
    {
        if (friend.IsInPuck) return new Color(0.4f, 0.9f, 0.4f);
        if (friend.IsInOtherGame) return new Color(0.6f, 0.8f, 0.6f);
        switch (friend.State)
        {
            case EPersonaState.k_EPersonaStateOffline: return new Color(0.5f, 0.5f, 0.5f);
            case EPersonaState.k_EPersonaStateOnline: return new Color(0.35f, 0.7f, 1f);
            case EPersonaState.k_EPersonaStateBusy: return new Color(1f, 0.5f, 0.5f);
            case EPersonaState.k_EPersonaStateAway:
            case EPersonaState.k_EPersonaStateSnooze: return new Color(1f, 0.8f, 0.3f);
            default: return new Color(0.35f, 0.7f, 1f);
        }
    }

    public class FriendInfo
    {
        public string SteamId;
        public string Username;
        public EPersonaState State;
        public bool IsInPuck;
        public bool IsInOtherGame;
        public PuckPresence Presence;
    }

    public class PuckPresence
    {
        public string Status;
        public string Team;
        public string Role;
        public string Score;
        public string Phase;
        public string Connect;
        public string PlayerGroup;
        public string PlayerGroupSize;
    }
}


/// <summary>
/// Fetches server names by directly TCP pinging the server addresses from friends' rich presence.
/// The game's TCP preview server runs on the same port as the game server.
/// </summary>
public static class ServerNameFetcher
{
    // Max simultaneous preview pings. Bounds socket use while keeping resolution
    // fast when friends are spread across many servers.
    private const int PingConcurrency = 8;

    public static void FetchServerNames(Action<Dictionary<string, ServerPreviewData>> callback)
    {
        // Capture the callback in the closures below rather than a shared static field, so two
        // overlapping FetchServerNames calls (e.g. back-to-back refreshes) don't clobber each
        // other's callback — each invocation keeps its own.
        var endpoints = new HashSet<string>();
        foreach (var kvp in FriendsListHelper.FriendInfoCache)
        {
            var info = kvp.Value;
            if (info.IsInPuck && info.Presence != null && !string.IsNullOrEmpty(info.Presence.PlayerGroup))
            {
                string pg = info.Presence.PlayerGroup;
                int colonIdx = pg.LastIndexOf(':');
                if (colonIdx > 0)
                    endpoints.Add(pg);
            }
        }

        FetchServerNames(endpoints, callback);
    }

    /// Ping an explicit set of "ip:port" endpoints for their server preview.
    /// Used by FriendsBoard, which builds its own endpoint set independent of
    /// FriendInfoCache. Endpoints with an empty IP (vanilla friends: ":30611")
    /// are skipped — nothing to ping.
    public static void FetchServerNames(ICollection<string> endpointSet, Action<Dictionary<string, ServerPreviewData>> callback)
    {
        var endpoints = new HashSet<string>();
        if (endpointSet != null)
        {
            foreach (var addr in endpointSet)
            {
                if (string.IsNullOrEmpty(addr)) continue;
                int colonIdx = addr.LastIndexOf(':');
                // colonIdx > 0 also rejects ":30611" (empty IP), where colonIdx == 0.
                if (colonIdx > 0)
                    endpoints.Add(addr);
            }
        }

        if (endpoints.Count == 0)
        {
            callback?.Invoke(new Dictionary<string, ServerPreviewData>());
            return;
        }

        Task.Run(async () =>
        {
            // Ping concurrently with a bounded number of in-flight pings, the
            // same way the game's server browser does: a sequential loop would
            // take ages when many friends are spread across many servers (or
            // some are unreachable).
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, ServerPreviewData>();
            try
            {
                await TaskUtils.RunConcurrentlyAsync(endpoints, PingConcurrency,
                    addr => PingOneAsync(addr, results), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Plugin.LogDebug($"BFL ping wave failed: {ex.Message}");
            }

            var final = new Dictionary<string, ServerPreviewData>(results);
            MainThread.Run(() => callback?.Invoke(final));
        });
    }

    // One preview ping through the game's ServerPinger (the server browser's
    // own TCP preview ping). It reports every improved sample; the last wins.
    private static async Task PingOneAsync(string addr, System.Collections.Concurrent.ConcurrentDictionary<string, ServerPreviewData> results)
    {
        try
        {
            int colonIdx = addr.LastIndexOf(':');
            string ip = addr.Substring(0, colonIdx);
            if (!ushort.TryParse(addr.Substring(colonIdx + 1), out var port))
                return;

            ServerPreviewData preview = null;
            bool ok = await ServerPinger.PingAsync(new EndPoint(ip, port), data => preview = data,
                CancellationToken.None).ConfigureAwait(false);
            if (ok && preview != null)
            {
                results[addr] = preview;
                Plugin.LogDebug($"BFL ping OK {addr} => \"{preview.name}\" {preview.players}/{preview.maxPlayers}");
            }
            else
            {
                Plugin.LogDebug($"BFL ping {addr} returned no preview");
            }
        }
        catch (Exception ex)
        {
            Plugin.LogDebug($"BFL ping failed for {addr}: {ex.Message}");
        }
    }
}
