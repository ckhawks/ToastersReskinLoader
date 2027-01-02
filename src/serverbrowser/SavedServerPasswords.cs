// Remember server passwords across sessions.
//
// Vanilla flow (b1494, ConnectionManager + ReconnectionCoordinator +
// UIPopups):
//   1) ServerJoinRequested(ip, port, password) — password may be empty.
//      ConnectionManager.Client_StartClient starts the join.
//   2) Server rejects with ConnectionRejectionCode.MissingPassword or
//      InvalidPassword. ConnectionManager stores the attempt in its private
//      lastConnection and raises ConnectionRejected.
//   3) ReconnectionCoordinator sets ReconnectionState to AwaitingPassword and
//      raises ReconnectionPasswordRequired; UIPopups shows the "PASSWORD
//      REQUIRED" popup (PopupMissingPasswordContent).
//   4) User types a password; OK raises ReconnectWithPasswordRequested.
//      The coordinator ends the flow (ReconnectionEnded hides the popup) and
//      raises ReconnectRequested, which restarts the client against
//      lastConnection with the typed password.
//
// What we add:
//   * On ConnectionRejected, if we have a saved password for the last
//     connection's ip:port AND we haven't already tried it this top-level
//     join attempt, raise ReconnectWithPasswordRequested with it ourselves
//     (one frame later, once the coordinator is in AwaitingPassword). The
//     popup flashes briefly but the user is never asked to type.
//   * On ClientConnected we save (or overwrite) the password the server just
//     accepted, keyed by ip:port — unless the user opted out by unchecking
//     the Remember box on the popup.
//   * If the auto-filled password is rejected (InvalidPassword), the
//     per-attempt flag prevents a loop: we let the popup stay up and the
//     user type the new password. On success we overwrite the saved entry.
//
// Per-attempt state is cleared on ServerJoinRequested (every join: main
// menu, server browser, direct connect) and MatchJoinRequested, so each
// fresh click gets a fresh auto-fill chance.
//
// Storage: profile JSON, plaintext, keyed by "ip:port". Same threat model
// as every other locally-saved password.

using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class SavedServerPasswords
{
    // ip:port of join attempts we've already auto-filled this session.
    // Prevents an InvalidPassword retry loop with a stale saved value.
    private static readonly HashSet<string> _alreadyTriedSavedFor = new HashSet<string>();

    // ip:port -> whether to persist the password the server accepts.
    // Default-true if absent. Set false when the user unchecks Remember.
    private static readonly Dictionary<string, bool> _rememberFor = new Dictionary<string, bool>();

    // ip:port -> friendly server name, populated passively by the server
    // browser. Used by the management UI to show "Server Name" instead of
    // a bare ip:port. In-memory only; rebuilt as the browser pings.
    private static readonly Dictionary<string, string> _serverNameCache = new Dictionary<string, string>();

    private static bool Enabled =>
        Settings.Current?.enableSavedServerPasswords ?? false;

    private static Dictionary<string, string> Store =>
        Settings.Current?.savedServerPasswords;

    // Called once from Plugin.OnEnable — registers our EventManager
    // listeners. Harmony patches in the nested classes are picked up
    // automatically by PatchAll.
    internal static void Initialize()
    {
        try
        {
            EventManager.Subscribe<ServerJoinRequested>(OnServerJoinRequested);
            EventManager.Subscribe<MatchJoinRequested>(OnMatchJoinRequested);
            EventManager.Subscribe<ConnectionRejected>(OnConnectionRejected);
            EventManager.Subscribe<ClientConnected>(OnClientConnected);
        }
        catch (Exception e) { Debug.LogWarning("[QoL] SavedServerPasswords init failed: " + e.Message); }
    }

    // Unsubscribes, takes our controls back out of a password popup that is
    // still open, and resets the per-session state. The saved passwords
    // themselves live in the config and stay on disk. Order relative to
    // harmony.UnpatchSelf does not matter (the popup postfix only injects
    // into popups built after it). Idempotent.
    internal static void Teardown()
    {
        try { EventManager.Unsubscribe<ServerJoinRequested>(OnServerJoinRequested); }
        catch { }
        try { EventManager.Unsubscribe<MatchJoinRequested>(OnMatchJoinRequested); }
        catch { }
        try { EventManager.Unsubscribe<ConnectionRejected>(OnConnectionRejected); }
        catch { }
        try { EventManager.Unsubscribe<ClientConnected>(OnClientConnected); }
        catch { }

        foreach (var element in _popupInjected)
        {
            try { element?.RemoveFromHierarchy(); }
            catch { }
        }
        _popupInjected.Clear();

        _alreadyTriedSavedFor.Clear();
        _rememberFor.Clear();
        _serverNameCache.Clear();
        _lastRejectionCode = null;
    }

    // Elements injected into the most recent password popup, so Teardown can
    // remove them if that popup is still on screen.
    private static readonly List<VisualElement> _popupInjected = new List<VisualElement>();

    // ──────────────────────────────── helpers ─────────────────────────────

    // ConnectionState.LastConnection is gone in b1494. ConnectionManager keeps
    // the attempt that was just rejected / dropped in its private
    // lastConnection (set right before ConnectionRejected is raised) and
    // reconnects against it on ReconnectRequested.
    private static readonly System.Reflection.FieldInfo _lastConnectionField =
        AccessTools.Field(typeof(ConnectionManager), "lastConnection");

    internal static Connection GetLastConnection()
    {
        try
        {
            var cm = GameSingleton<ConnectionManager>.Instance;
            if (cm == null || _lastConnectionField == null) return null;
            return _lastConnectionField.GetValue(cm) as Connection;
        }
        catch { return null; }
    }

    private static string KeyForLastConnection()
    {
        var ep = GetLastConnection()?.EndPoint;
        return ep == null ? null : ep.ipAddress + ":" + ep.port;
    }

    private static string KeyForCurrentConnection()
    {
        var ep = GlobalStateManager.ConnectionState.Connection?.EndPoint;
        return ep == null ? null : ep.ipAddress + ":" + ep.port;
    }

    internal static bool HasSaved(string key)
        => !string.IsNullOrEmpty(key) && Store != null && Store.ContainsKey(key);

    internal static bool TryGetSaved(string key, out string password)
    {
        password = null;
        if (string.IsNullOrEmpty(key) || Store == null) return false;
        return Store.TryGetValue(key, out password) && !string.IsNullOrEmpty(password);
    }

    internal static void Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        var store = Store;
        if (store == null) return;
        if (store.Remove(key)) Settings.Save();
    }

    internal static void RemoveAll()
    {
        var store = Store;
        if (store == null || store.Count == 0) return;
        store.Clear();
        Settings.Save();
    }

    // Snapshot used by the management UI in ServerBrowserSection.
    internal static List<string> SnapshotKeys()
    {
        var store = Store;
        if (store == null) return new List<string>();
        var list = new List<string>(store.Keys);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    // Friendly name lookup populated by the server-browser hook. Returns
    // null when we haven't seen this ip:port pinged this session.
    internal static string GetCachedServerName(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        return _serverNameCache.TryGetValue(key, out string n) ? n : null;
    }

    internal static void SetRememberFor(string key, bool remember)
    {
        if (string.IsNullOrEmpty(key)) return;
        _rememberFor[key] = remember;
    }

    internal static bool GetRememberFor(string key)
    {
        if (string.IsNullOrEmpty(key)) return true;
        return !_rememberFor.TryGetValue(key, out bool v) || v;
    }

    // ───────────────────────────── event handlers ─────────────────────────

    private static void OnServerJoinRequested(ServerJoinRequested _) => OnUserInitiatedJoin();

    private static void OnMatchJoinRequested(MatchJoinRequested _) => OnUserInitiatedJoin();

    private static void OnUserInitiatedJoin()
    {
        // Every user-initiated join is a fresh top-level attempt — reset
        // the per-attempt state so the auto-fill gets a chance again.
        _alreadyTriedSavedFor.Clear();
        _rememberFor.Clear();
    }

    // The most recent rejection, for the popup's "Incorrect password" line.
    // ConnectionState no longer carries it in b1494.
    private static ConnectionRejectionCode? _lastRejectionCode;

    private static void OnConnectionRejected(ConnectionRejected message)
    {
        _lastRejectionCode = message.ConnectionRejection?.code;
        if (!Enabled) return;
        try
        {
            var rejection = message.ConnectionRejection;
            if (rejection == null) return;

            if (rejection.code != ConnectionRejectionCode.MissingPassword
                && rejection.code != ConnectionRejectionCode.InvalidPassword) return;

            string key = KeyForLastConnection();
            if (string.IsNullOrEmpty(key)) return;

            // Auto-forget: when our auto-filled password was the one that
            // just got rejected (we already tried this attempt + still
            // have a saved entry), the saved entry is stale — drop it now
            // so the next attempt prompts the user fresh instead of
            // wasting another round-trip with the wrong value. The popup
            // is already on screen (vanilla's HandleConnectionRejection
            // showed it) with the red "Incorrect password" label, so the
            // user can just type the new one.
            if (rejection.code == ConnectionRejectionCode.InvalidPassword
                && _alreadyTriedSavedFor.Contains(key)
                && HasSaved(key))
            {
                Remove(key);
                return;
            }

            if (_alreadyTriedSavedFor.Contains(key)) return;
            if (!TryGetSaved(key, out string saved)) return;

            _alreadyTriedSavedFor.Add(key);

            // Take the vanilla retry path with the saved password: the same
            // request the popup's OK raises. ReconnectionCoordinator ends the
            // password flow (ReconnectionEnded hides the popup) and raises
            // ReconnectRequested, which restarts the client against
            // lastConnection with this password. Deferred a frame: we may run
            // before the coordinator in this same ConnectionRejected dispatch
            // (it ignores the request until it is in AwaitingPassword), and
            // ConnectionManager is still unwinding its client-stop handling.
            MainThread.Run(() =>
            {
                try
                {
                    if (GlobalStateManager.ReconnectionState.Phase != ReconnectionPhase.AwaitingPassword) return;
                    EventManager.Trigger(new ReconnectWithPasswordRequested(saved));
                }
                catch (Exception e) { Debug.LogWarning("[QoL] SavedServerPasswords auto-fill retry failed: " + e.Message); }
            });
        }
        catch (Exception e) { Debug.LogWarning("[QoL] SavedServerPasswords auto-fill failed: " + e.Message); }
    }

    private static void OnClientConnected(ClientConnected _)
    {
        if (!Enabled) return;
        try
        {
            var conn = GlobalStateManager.ConnectionState.Connection;
            if (conn == null) return;
            string pwd = conn.Password;
            if (string.IsNullOrEmpty(pwd))
            {
                // No password used — nothing to save and nothing to clear
                // (a saved password for a passwordless server stays as-is
                //  in case the server later turns protection back on).
                return;
            }

            string key = KeyForCurrentConnection();
            if (string.IsNullOrEmpty(key)) return;

            var store = Store;
            if (store == null) return;

            bool remember = GetRememberFor(key);
            if (remember)
            {
                store[key] = pwd;
            }
            else
            {
                store.Remove(key);
            }
            Settings.Save();

            // Reset per-attempt state on a finalized success.
            _alreadyTriedSavedFor.Remove(key);
            _rememberFor.Remove(key);
        }
        catch (Exception e) { Debug.LogWarning("[QoL] SavedServerPasswords save failed: " + e.Message); }
    }

    // ─────────────── popup injection: Remember box + error label ──────────

    // Inject UI into the password popup right after its TextField is wired.
    // - Adds an "Incorrect password — try again" label above the field
    //   when the most recent rejection was InvalidPassword.
    // - Adds a "Remember password for this server" checkbox below.
    [HarmonyPatch(typeof(PopupMissingPasswordContent), nameof(PopupMissingPasswordContent.Initialize))]
    private static class Popup_Initialize_Postfix
    {
        private static void Postfix(PopupMissingPasswordContent __instance)
        {
            if (!Enabled) return;
            try
            {
                var root = __instance?.VisualElement;
                if (root == null) return;
                // A new popup replaces the old one; forget the old elements.
                _popupInjected.Clear();

                string key = KeyForLastConnection();
                bool alreadySaved = HasSaved(key);

                // The popup is built inside the ConnectionRejected dispatch
                // (ReconnectionCoordinator -> ReconnectionPasswordRequired ->
                // UIPopups), possibly before our own ConnectionRejected
                // listener has recorded the code. ConnectionState no longer
                // carries the rejection, so add the error line a frame later,
                // once _lastRejectionCode reflects the rejection behind *this*
                // popup.
                var err = new Label("Incorrect password — please try again.");
                err.style.color = new Color(1f, 0.45f, 0.45f);
                err.style.unityFontStyleAndWeight = FontStyle.Bold;
                err.style.fontSize = 13;
                err.style.marginTop = 6;
                err.style.marginBottom = 6;
                err.style.whiteSpace = WhiteSpace.Normal;
                err.style.display = DisplayStyle.None;

                // Place above the password field if possible.
                var pwdField = root.Q<VisualElement>("PasswordTextField");
                if (pwdField != null && pwdField.parent != null)
                {
                    int idx = pwdField.parent.IndexOf(pwdField);
                    pwdField.parent.Insert(idx, err);
                }
                else
                {
                    root.Insert(0, err);
                }
                _popupInjected.Add(err);
                err.schedule.Execute(() =>
                {
                    if (_lastRejectionCode == ConnectionRejectionCode.InvalidPassword)
                        err.style.display = DisplayStyle.Flex;
                });

                // Remember checkbox. Lower the label font size below the
                // popup body default — the inner "unity-toggle__label" is
                // what renders the text, so target that on attach.
                var remember = new Toggle("Remember password for this server")
                {
                    value = GetRememberFor(key)
                };
                remember.style.marginTop = 10;
                remember.style.fontSize = 13;
                ToasterReskinLoader.ui.UITools.StyleConfigCheckboxBox(remember);
                remember.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    var lbl = remember.Q<Label>(className: "unity-toggle__label");
                    if (lbl != null) lbl.style.fontSize = 13;
                });
                remember.RegisterCallback<ChangeEvent<bool>>(evt => SetRememberFor(key, evt.newValue));
                root.Add(remember);
                _popupInjected.Add(remember);

                // Hint reflects whether there's already a saved entry. The
                // current OnClientConnected logic does:
                //   checked  + submit → save (overwrite or create entry)
                //   unchecked + submit → remove any existing entry, don't save
                // So when an entry exists, unchecking is the in-popup "forget"
                // path (alternative to the Forget button in the QoL menu).
                var hint = new Label(alreadySaved
                    ? "A saved password exists for this server. Submit with the box unchecked to forget it."
                    : "Stored as plaintext in your TRL profile after the server accepts it.");
                hint.style.fontSize = 11;
                hint.style.color = new Color(0.7f, 0.7f, 0.7f);
                hint.style.marginTop = 2;
                hint.style.whiteSpace = WhiteSpace.Normal;
                root.Add(hint);
                _popupInjected.Add(hint);
            }
            catch (Exception e) { Debug.LogWarning("[QoL] SavedServerPasswords popup inject failed: " + e.Message); }
        }
    }

    // Passively cache friendly server names as the vanilla server browser
    // pings each server. The cache is in-memory only; it doesn't matter if
    // it's empty (the management UI just falls back to ip:port).
    [HarmonyPatch(typeof(UIServerBrowser), "SetServerPreviewData")]
    private static class ServerBrowser_CacheName_Postfix
    {
        private static void Postfix(EndPoint endPoint, ServerPreviewData previewData)
        {
            try
            {
                if (endPoint == null || previewData == null) return;
                if (string.IsNullOrEmpty(previewData.name)) return;
                _serverNameCache[endPoint.ipAddress + ":" + endPoint.port] = previewData.name;
            }
            catch { }
        }
    }
}
