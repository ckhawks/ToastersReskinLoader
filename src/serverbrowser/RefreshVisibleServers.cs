// In-browser "REFRESH VISIBLE" button.
//
// Vanilla's REFRESH re-hits the master server for the full endpoint list,
// then pings every server. This button skips the master roundtrip and
// re-pings only the rows currently *shown* in the list — i.e. the
// endpoints whose row passes the active filters — to freshen their player
// counts + names cheaply.
//
// Each ping goes through the game's own ServerPinger, and every result is
// raised as a vanilla ServerPreviewReceived on the main thread — the same
// event ServerBrowserManager raises — so UIServerBrowser updates the row
// and re-sorts exactly as for a full refresh, and the preview cache's
// postfix refreshes the cache transparently. Pings fan out across a
// bounded number of concurrent tasks so a scan of the visible set finishes
// in roughly (N / concurrency) x timeout.
//
// The button is injected into the Filters footer next to REFRESH. Injection
// is idempotent and driven off Initialize (every UI reload) and the
// endpoints event (every open/refresh) so it survives DOM rebuilds.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class RefreshVisibleServers
{
    private static bool Enabled =>
        Settings.Current?.enableRefreshVisibleButton ?? true;

    private const string ButtonName = "ToasterRefreshVisibleButton";
    private const string ButtonText = "REFRESH VISIBLE";

    // --- Reflection handles (bound once at static init) ---------------------
    private static readonly FieldInfo RefreshButtonField =
        AccessTools.Field(typeof(UIServerBrowser), "refreshButton");

    // Handle to the injected button so the settings toggle can show/hide it
    // live, and so a wave-in-progress can restore its label.
    private static Button _button;
    private static UIServerBrowser _browser;

    // Guards against overlapping waves (double-click / re-entry).
    private static int _waveRunning;
    private static int _waveTotal;
    private static int _waveDone;

    // Cancels the in-flight wave on Teardown so no late result is raised as a
    // ServerPreviewReceived after the plugin is disabled.
    private static CancellationTokenSource _waveCts;

    // Removes the injected button and stops a running wave, for
    // Plugin.OnDisable. Order relative to harmony.UnpatchSelf does not
    // matter (the patches only (re)inject the button, and the browser is
    // re-sorted by ServerBrowserSort.Teardown). Idempotent.
    internal static void Teardown()
    {
        var cts = _waveCts;
        _waveCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
        try { _button?.RemoveFromHierarchy(); } catch { }
        _button = null;
        _browser = null;
        Interlocked.Exchange(ref _waveRunning, 0);
        Interlocked.Exchange(ref _waveTotal, 0);
        Interlocked.Exchange(ref _waveDone, 0);
    }

    // ── Injection ───────────────────────────────────────────────────────────

    [HarmonyPatch(typeof(UIServerBrowser), "Initialize")]
    private static class Patch_Initialize
    {
        [HarmonyPostfix]
        static void Postfix(UIServerBrowser __instance) => EnsureButton(__instance);
    }

    [HarmonyPatch(typeof(UIServerBrowser), "OnServerBrowserEndPointsReceived")]
    private static class Patch_EndPointsReceived
    {
        // Runs on every open/refresh — keeps the button present across DOM
        // rebuilds.
        [HarmonyPostfix]
        static void Postfix(UIServerBrowser __instance) => EnsureButton(__instance);
    }

    private static void EnsureButton(UIServerBrowser instance)
    {
        if (instance == null) return;
        try
        {
            _browser = instance;

            if (RefreshButtonField?.GetValue(instance) is not Button refreshButton) return;
            var footer = refreshButton.parent;
            if (footer == null) return;

            // Already present under the same footer — just re-sync and bail.
            if (_button != null && _button.parent == footer)
            {
                MatchRefreshHeight(_button, refreshButton);
                ApplyVisibility();
                return;
            }

            _button?.RemoveFromHierarchy();

            var btn = new Button(OnClick) { name = ButtonName, text = ButtonText };
            // Mirror vanilla's REFRESH styling.
            foreach (var cls in refreshButton.GetClasses())
                btn.AddToClassList(cls);
            btn.style.marginRight = 8; // gap between our button and REFRESH

            // Sit immediately to the LEFT of the refresh button.
            int idx = footer.IndexOf(refreshButton);
            if (idx >= 0)
                footer.Insert(idx, btn);
            else
                footer.Add(btn);

            _button = btn;
            MatchRefreshHeight(btn, refreshButton);
            ApplyVisibility();
        }
        catch (Exception e)
        {
            Plugin.LogError($"RefreshVisibleServers EnsureButton failed: {e}");
        }
    }

    // Pin our button to the refresh button's height. The shared "button" USS
    // sizes to the label, so our longer "REFRESH VISIBLE" text renders a touch
    // shorter/taller than "REFRESH"; copying the resolved height keeps them
    // flush. resolvedStyle can read 0 before the first layout pass, so also
    // re-apply on the next scheduler tick once geometry is settled.
    private static void MatchRefreshHeight(Button ours, Button refresh)
    {
        if (ours == null || refresh == null) return;
        void Apply()
        {
            float h = refresh.resolvedStyle.height;
            if (h > 0) ours.style.height = h;
        }
        try
        {
            Apply();
            ours.schedule.Execute(Apply).StartingIn(50);
        }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers MatchRefreshHeight failed: {e.Message}"); }
    }

    /// Show/hide the button to match the live setting. Called from the
    /// settings toggle so flipping it updates an already-open browser.
    public static void ApplyVisibility()
    {
        var btn = _button;
        if (btn == null) return;
        try { btn.style.display = Enabled ? DisplayStyle.Flex : DisplayStyle.None; }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers ApplyVisibility failed: {e}"); }
    }

    // ── Click → visible-only ping wave ───────────────────────────────────────

    private static void OnClick()
    {
        if (!Enabled) return;
        var instance = _browser;
        if (instance == null) return;

        // One wave at a time.
        if (Interlocked.CompareExchange(ref _waveRunning, 1, 0) != 0) return;

        try
        {
            var visible = CollectVisibleEndpoints(instance);
            if (visible.Count == 0)
            {
                Interlocked.Exchange(ref _waveRunning, 0);
                Plugin.LogDebug("RefreshVisibleServers: no visible rows to refresh");
                return;
            }

            int concurrency = Math.Max(1, Settings.Current?.serverBrowserPingConcurrency ?? 16);

            Interlocked.Exchange(ref _waveTotal, visible.Count);
            Interlocked.Exchange(ref _waveDone, 0);
            SetButtonBusy(0, visible.Count);

            var cts = new CancellationTokenSource();
            _waveCts = cts;
            StartWave(visible, concurrency, cts.Token);
        }
        catch (Exception e)
        {
            Plugin.LogError($"RefreshVisibleServers OnClick failed: {e}");
            Interlocked.Exchange(ref _waveRunning, 0);
            RestoreButton();
        }
    }

    // Rows whose display is not None are the ones currently shown by the
    // active filters (TableRows.ApplyFilter toggles this, matching
    // UIServerBrowser.UpdateResultCount).
    private static List<EndPoint> CollectVisibleEndpoints(UIServerBrowser instance)
    {
        var result = new List<EndPoint>();
        foreach (var kv in ServerBrowserSort.SnapshotRows(instance))
        {
            if (kv.Key == null || kv.Value == null) continue;
            if (kv.Value.style.display.value != DisplayStyle.None)
                result.Add(kv.Key);
        }
        return result;
    }

    private static void StartWave(List<EndPoint> endpoints, int concurrency, CancellationToken token)
    {
        var snapshot = endpoints.ToArray();
        Task.Run(async () =>
        {
            try
            {
                await TaskUtils.RunConcurrentlyAsync(snapshot, concurrency,
                    ep => PingOneAsync(ep, token), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Plugin.LogError($"RefreshVisibleServers: ping wave failed: {e}"); }
            finally { FinishWave(token); }
        });
    }

    // One server's ping. Every improved sample and the final failure are
    // handed to the browser as a vanilla ServerPreviewReceived on the main
    // thread; it ignores endpoints a concurrent full refresh has removed.
    private static async Task PingOneAsync(EndPoint ep, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        try
        {
            bool ok = await ServerPinger.PingAsync(ep, data =>
            {
                var dataCapture = data;
                MainThread.Run(() => RaisePreview(ep, dataCapture, token));
            }, token).ConfigureAwait(false);
            if (!ok) MainThread.Run(() => RaisePreview(ep, null, token));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers: ping {ep} threw: {e.Message}"); }
        finally
        {
            int total = Volatile.Read(ref _waveTotal);
            int done = Interlocked.Increment(ref _waveDone);
            if (done > total) done = total;
            int doneCapture = done;
            if (!token.IsCancellationRequested)
                MainThread.Run(() => SetButtonBusy(doneCapture, total));
        }
    }

    private static void RaisePreview(EndPoint ep, ServerPreviewData data, CancellationToken token)
    {
        // Checked on the main thread: a result queued just before Teardown
        // must not reach the browser afterwards.
        if (token.IsCancellationRequested) return;
        try { EventManager.Trigger(new ServerPreviewReceived(ep, data)); }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers: preview apply failed: {e.Message}"); }
    }

    private static void FinishWave(CancellationToken token)
    {
        MainThread.Run(() =>
        {
            // Teardown already reset the wave state and removed the button.
            if (token.IsCancellationRequested) return;
            try
            {
                // Vanilla debounces its sort after each preview; settle it now
                // so ping-based ordering reflects the fresh values.
                var browser = _browser;
                if (browser != null)
                {
                    ServerBrowserSort.FilterServers(browser);
                    ServerBrowserSort.SortServers(browser);
                }
            }
            catch (Exception e) { Plugin.LogError($"RefreshVisibleServers: final sort failed: {e.Message}"); }
            finally
            {
                RestoreButton();
                Interlocked.Exchange(ref _waveRunning, 0);
                var cts = _waveCts;
                _waveCts = null;
                try { cts?.Dispose(); } catch { }
            }
        });
    }

    // ── Button state ─────────────────────────────────────────────────────────

    private static void SetButtonBusy(int done, int total)
    {
        var btn = _button;
        if (btn == null) return;
        // A late progress tick can land after FinishWave restored the label.
        if (Volatile.Read(ref _waveRunning) == 0) return;
        try
        {
            btn.SetEnabled(false);
            btn.text = done >= total ? "REFRESHING..." : $"REFRESHING {done}/{total}...";
        }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers SetButtonBusy failed: {e.Message}"); }
    }

    private static void RestoreButton()
    {
        var btn = _button;
        if (btn == null) return;
        try
        {
            btn.text = ButtonText;
            btn.SetEnabled(true);
        }
        catch (Exception e) { Plugin.LogError($"RefreshVisibleServers RestoreButton failed: {e.Message}"); }
    }
}
