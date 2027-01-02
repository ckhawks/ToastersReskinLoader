// Full server name in the TAB scoreboard — always on.
//
// The in-game scoreboard reads the server name from the replicated
// GlobalStateManager.Server, whose Name field is a FixedString128Bytes.
// Anything past ~125 UTF-8 bytes (emoji count 2-4× each) is truncated at the
// server's string→FixedString128Bytes write and simply never reaches the
// client over the netcode channel — so no amount of scoreboard patching can
// reveal it. The scoreboard itself applies no truncation of its own;
// UIScoreboard.StyleServer already writes the whole replicated value (b1494:
// into the scoreboard Window's Title).
//
// The untruncated name IS reachable another way: the server answers the
// same TCP "preview" request the server browser uses to populate its list
// (b1494: ServerPinger.PingAsync), and TCPServerPreviewResponse.name is a
// plain unbounded string. After we join, GlobalStateManager still knows the
// server's ip:port (ConnectionState.Connection.EndPoint — the exact endpoint
// the browser pings), so we replay that preview request off-thread, then
// re-assert the full name onto the scoreboard title.
//
// Behaviour:
//   * One preview fetch per endpoint per session; the result is cached and
//     re-applied on every StyleServer call (b1494: every scoreboard Render),
//     since each vanilla call rewrites the title to the truncated value first.
//   * If the preview is unreachable (firewall, timeout), we leave the
//     vanilla truncated name untouched.
//   * With "Hide server identity" on, vanilla shows "SERVER"; we leave it.
//   * All socket work runs on a background Task; the title is only ever
//     touched on the main thread (via MainThread.Run for the async re-apply,
//     and directly inside the StyleServer postfix which is already on it).

using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

internal static class ScoreboardServerName
{
    private static readonly object Gate = new object();

    private enum FetchState { Fetching, Done, Failed }

    // Guarded by Gate. _key is the ip:port we've tracked for the current
    // connection; _fullName is the resolved untruncated name once Done.
    private static string _key;
    private static FetchState _state;
    private static string _fullName;

    // Main-thread only: the live scoreboard window, re-cached each
    // StyleServer call (a UI reload rebuilds UIScoreboard's elements).
    private static UI.Window _window;

    private static readonly FieldInfo ScoreboardField =
        AccessTools.Field(typeof(UIScoreboard), "scoreboard");

    [HarmonyPatch(typeof(UIScoreboard), "StyleServer")]
    private static class Patch_StyleServer
    {
        // Runs after vanilla has written the (possibly truncated) name.
        private static void Postfix(UIScoreboard __instance)
        {
            try { OnStyleServer(__instance); }
            catch (Exception e) { Plugin.LogWarning("[QoL] ScoreboardServerName postfix failed: " + e.Message); }
        }
    }

    // Plugin-disable revert. Clearing the key makes any in-flight preview fetch drop its
    // result (FetchFullName / ApplyIfCurrent compare keys), and the scoreboard repaint has
    // vanilla StyleServer write the replicated name back into the title.
    public static void Teardown()
    {
        lock (Gate)
        {
            _key = null;
            _fullName = null;
            _state = FetchState.Failed;
        }
        _window = null;

        try
        {
            var ui = GameSingleton<UIManager>.Instance;
            var scoreboard = ui != null ? ui.GetComponent<UIScoreboard>() : null;
            if (scoreboard != null) AccessTools.Method(typeof(UIView), "MarkDirty")?.Invoke(scoreboard, null);
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] ScoreboardServerName repaint failed: " + e.Message); }
    }

    private static void OnStyleServer(UIScoreboard scoreboard)
    {
        if (SettingsManager.HideServerIdentity) return;

        // The endpoint we're actually connected to. b1494 has no
        // LastConnection fallback; mid-teardown we just skip.
        var ep = GlobalStateManager.ConnectionState.Connection?.EndPoint;
        if (ep is null || string.IsNullOrEmpty(ep.ipAddress)) return;

        _window = ScoreboardField?.GetValue(scoreboard) as UI.Window;
        if (_window == null) return;

        string key = ep.ipAddress + ":" + ep.port;

        bool startFetch = false;
        string applyName = null;
        lock (Gate)
        {
            if (key != _key)
            {
                // New server — reset and kick a fresh preview fetch.
                _key = key;
                _state = FetchState.Fetching;
                _fullName = null;
                startFetch = true;
            }
            else if (_state == FetchState.Done)
            {
                applyName = _fullName;
            }
        }

        // Re-assert our full name over vanilla's truncated write.
        if (applyName != null && _window.Title != applyName)
            _window.Title = applyName;

        if (startFetch)
        {
            var endPoint = new EndPoint(ep.ipAddress, ep.port);
            Task.Run(() => FetchFullName(key, endPoint));
        }
    }

    // Background thread: run a preview ping, store the result, then
    // marshal a re-apply back onto the main thread.
    private static async Task FetchFullName(string key, EndPoint endPoint)
    {
        string resolved = await TryPreviewName(endPoint).ConfigureAwait(false);

        lock (Gate)
        {
            if (key != _key) return; // moved on to another server
            if (resolved != null) { _state = FetchState.Done; _fullName = resolved; }
            else { _state = FetchState.Failed; }
        }

        if (resolved == null) return;

        // Apply now instead of waiting for the next StyleServer call.
        try { MainThread.Run(() => ApplyIfCurrent(key, resolved)); }
        catch (Exception e) { Plugin.LogWarning("[QoL] ScoreboardServerName enqueue failed: " + e.Message); }
    }

    // Main thread: write the resolved name if we're still on the same server
    // and the cached window is still live.
    private static void ApplyIfCurrent(string key, string fullName)
    {
        try
        {
            lock (Gate) { if (key != _key) return; }
            if (SettingsManager.HideServerIdentity) return;
            if (_window != null && _window.panel != null)
                _window.Title = fullName;
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] ScoreboardServerName apply failed: " + e.Message); }
    }

    // Uses the same preview ping the server browser uses, trimmed to just the
    // name. Returns null on any failure (unreachable / timeout / parse error).
    private static async Task<string> TryPreviewName(EndPoint endPoint)
    {
        string result = null;
        try
        {
            using (var cts = new CancellationTokenSource(3000))
            {
                await ServerPinger.PingAsync(endPoint, preview =>
                {
                    if (preview != null && !string.IsNullOrEmpty(preview.name))
                        result = preview.name;
                }, cts.Token).ConfigureAwait(false);
            }
            return result;
        }
        catch (Exception e)
        {
            Plugin.LogWarning("[QoL] ScoreboardServerName preview fetch failed: " + e.Message);
            return result;
        }
    }
}
