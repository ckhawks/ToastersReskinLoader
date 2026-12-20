// ServerSlotQueue — auto-retry into a full server, in the background.
//
// Concept (adapted from the b202 ServerQueue mod):
//   * When a join attempt is rejected with ConnectionRejectionCode.ServerFull,
//     start a background poll on JUST that one server's TCP preview port,
//     using the game's own ServerPinger (the same ping the server browser
//     runs, with its 1s connect/response step timeouts).
//   * Roughly every 0.75s, ping the target. As soon as players < maxPlayers,
//     raise ServerJoinRequested with the saved password (if
//     SavedServerPasswords has one) to auto-join — even if the user is
//     currently in a different server or in local practice. They get yanked
//     in the moment a slot opens.
//   * UI: borrow the vanilla matchmaking status (floating status card +
//     footer CANCEL button) through MatchmakingPanelOverlay so we get vanilla
//     styling for free. The status line names the state ("WAITING FOR A
//     SLOT", "CONNECTING", "SERVER UNREACHABLE — RETRYING") and the detail
//     line shows the target server name and the elapsed time, refreshed on a
//     4Hz tick so the user can see the queue is actually breathing.
//
// Cancel paths:
//   * User clicks CANCEL on the status → cancel + hide.
//   * User joins the TARGET server successfully → cancel + hide.
//   * Vanilla matchmaking takes the status over → stand down (see below).
//   * Joining a different server / entering practice → queue keeps
//     running, status stays up. We're explicitly NOT cancelling here
//     because the user asked to be able to do other things while waiting
//     on the slot.
//
// Mutual exclusion with vanilla matchmaking:
//   The ranked/party queue drives this exact same status, so only one of us
//   may own it at a time. Matchmaking always wins — it has a hard join
//   deadline and a match already allocated server-side, whereas a slot
//   queue is a background convenience the user can restart just by
//   re-joining the full server. Concretely:
//     * We refuse to arm on a ServerFull rejection while matchmaking is
//       active.
//     * If matchmaking takes over mid-queue we stand down and hand the
//       status back (see OnMatchmakingStateChanged).
//
// Failure mode (per user pref): show a "SERVER UNREACHABLE — RETRYING"
// status but keep trying — only the user's cancel ends the queue.
//
// Threading: the poll loop runs on a Task; UI updates and the join request
// marshal back to the main thread via MainThread.Run.

using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class ServerSlotQueue
{
    // Loop ticks at 4Hz (250ms). Every 3 ticks (~750ms) we ping the target
    // server; every tick we refresh the status (elapsed time, state).
    private const int LoopTickMs      = 250;
    private const int PingEveryNTicks = 3;

    // Queue state (single in-flight queue per session — the user can
    // only be trying to join one server at a time anyway). The target
    // trio is written on the main thread (event handlers) and read on the
    // ping worker (RunOnePingAsync), so it's volatile to match the care
    // taken with the shared flags below — no torn/stale reads across the
    // thread boundary.
    private static volatile EndPoint _targetEndPoint;
    private static volatile string  _targetName;
    private static volatile string  _targetPassword;
    private static DateTime _startedUtc;
    private static CancellationTokenSource _cts;

    // Latest poll result (volatile flag set by the background task, read
    // by the main-thread render). Lets us decouple render cadence from
    // ping cadence.
    private static volatile bool _pingingNow;
    private static volatile bool _lastPingUnreachable;
    private static volatile bool _joining;
    private static int _consecutiveFailures;

    // Log every Nth ping result so a long-running queue doesn't bury
    // the player log with status lines. Special-case events
    // (slot-opened, first failure, connection errors) still log
    // unconditionally so anything actionable is always visible.
    private const int LogEveryNPings = 10;
    private static int _pingCount;

    internal static bool IsActive => _cts != null;

    // ─────────────────────────── lifecycle ────────────────────────────────

    internal static void Initialize()
    {
        try
        {
            EventManager.Subscribe<ConnectionRejected>(OnConnectionRejected);
            MatchmakingPanelOverlay.CancelRequested += OnUserCancelClicked;
            // OnClientConnected only cancels when the new connection
            // matches OUR target endpoint — that way the user can join
            // a different server (or play local-host practice) while
            // we keep monitoring the target in the background.
            EventManager.Subscribe<ClientConnected>(OnClientConnected);
            // Matchmaking hand-over watch. MatchmakingState is what vanilla's
            // status views paint from, so we stand down precisely when
            // vanilla wants to paint: a local queue, a party leader queueing
            // on the player's behalf (never routed through a click we could
            // intercept), a match being assigned, or dropping out of a match
            // that is still joinable.
            EventManager.Subscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged);
            Plugin.Log("[QoL] slot-queue: initialized + listeners attached");
        }
        catch (Exception e) { Plugin.LogError("[QoL] slot-queue init failed: " + e); }
    }

    internal static void Teardown()
    {
        // Only take the status-clearing path if a queue was actually up, so a
        // teardown never touches what vanilla is showing.
        // The poll loop checks its token before every ping and render, and
        // RenderTick / TryJoin bail once IsActive / the target are cleared, so
        // a tick already queued on the main thread can't revive the status.
        try { CancelInternal(silent: !IsActive); }
        catch { }
        try { EventManager.Unsubscribe<ConnectionRejected>(OnConnectionRejected); }
        catch { }
        try { MatchmakingPanelOverlay.CancelRequested -= OnUserCancelClicked; }
        catch { }
        try { EventManager.Unsubscribe<ClientConnected>(OnClientConnected); }
        catch { }
        try { EventManager.Unsubscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged); }
        catch { }
        _pingingNow = false;
        _consecutiveFailures = 0;
        _pingCount = 0;
    }

    // ────────────────────── matchmaking exclusion ─────────────────────────
    //
    // The arbitration rule and the Harmony patches that enforce it live in
    // MatchmakingPanelOverlay, shared with Quick Join. This half is just the
    // slot queue's own side: when to refuse to arm, and when to stand down.

    private static void OnMatchmakingStateChanged(MatchmakingStateChanged _)
    {
        if (!IsActive) return;
        if (!MatchmakingPanelOverlay.IsVanillaMatchmakingActive()) return;
        Plugin.Log("[QoL] slot-queue: matchmaking claimed the panel — standing down");
        // Cancel silently first so the render loop can't publish our status
        // again, then drop it so vanilla repaints from its own state.
        CancelInternal(silent: true);
        MatchmakingPanelOverlay.ClearStatus();
        ShowExclusionToast("Server queue cancelled — matchmaking started.");
    }

    private static void ShowExclusionToast(string message)
        => MatchmakingPanelOverlay.ShowToast("Toaster_SlotQueue", message, 5f);

    // ─────────────────────────── event handlers ───────────────────────────

    private static void OnConnectionRejected(ConnectionRejected message)
    {
        // Unconditional entry-point log so the user can confirm the event
        // is reaching us at all — saves a round-trip when "nothing
        // happens" reports come in. Filtering decisions are logged below.
        Plugin.Log("[QoL] slot-queue: ConnectionRejected fired");

        if (!(Settings.Current?.enableServerSlotQueue ?? true))
        {
            Plugin.Log("[QoL] slot-queue: feature disabled, ignoring rejection");
            return;
        }
        try
        {
            var rejection = message.ConnectionRejection;
            if (rejection == null)
            {
                Plugin.Log("[QoL] slot-queue: rejection event with no payload");
                return;
            }
            if (rejection.code != ConnectionRejectionCode.ServerFull)
            {
                Plugin.Log($"[QoL] slot-queue: rejection code is {rejection.code} (need ServerFull) — ignoring");
                return;
            }

            // The status is spoken for — don't arm. See the mutual-exclusion
            // note at the top of the file.
            if (MatchmakingPanelOverlay.IsVanillaMatchmakingActive())
            {
                Plugin.Log("[QoL] slot-queue: matchmaking owns the panel — not arming for this rejection");
                ShowExclusionToast("Can't queue for a full server while you're in matchmaking.");
                return;
            }

            var lastConn = SavedServerPasswords.GetLastConnection();
            if (lastConn?.EndPoint == null)
            {
                Plugin.LogError("[QoL] slot-queue: ServerFull rejection but no last connection endpoint");
                return;
            }

            // If we're already queuing for THIS endpoint, treat the
            // rejection as a "still full" probe response from our own
            // retry — keep the elapsed-time counter rolling and don't
            // tear down the status between attempts.
            bool sameTarget = _targetEndPoint != null
                              && _targetEndPoint.ipAddress == lastConn.EndPoint.ipAddress
                              && _targetEndPoint.port == lastConn.EndPoint.port;
            if (!sameTarget) CancelInternal(silent: true);

            _targetEndPoint = lastConn.EndPoint;
            _targetName     = ResolveServerName(_targetEndPoint) ?? lastConn.EndPoint.ToString();
            _targetPassword = lastConn.Password ?? TryGetSavedPassword(_targetEndPoint);
            if (!sameTarget) _startedUtc = DateTime.UtcNow;
            _joining        = false;
            if (_cts == null) _cts = new CancellationTokenSource();

            Plugin.Log($"[QoL] slot-queue: {(sameTarget ? "still-full retry" : "starting queue")} for {_targetEndPoint.ipAddress}:{_targetEndPoint.port} ({_targetName})");
            RenderTick();

            // Only kick a fresh poll task on the first arm. A still-full
            // re-rejection (same target) means our previous PollLoopAsync
            // is still alive on the existing _cts — re-launching here
            // would double-poll.
            if (!sameTarget)
            {
                // Capture the token on the main thread before handing off:
                // reading _cts.Token inside the lambda would race a
                // concurrent CancelInternal that nulls _cts (NRE on the
                // pool thread).
                var token = _cts.Token;
                Task.Run(() => PollLoopAsync(token));
            }
        }
        catch (Exception e) { Plugin.LogError("[QoL] slot-queue OnConnectionRejected failed: " + e); }
    }

    private static void OnUserCancelClicked()
    {
        if (!IsActive) return;
        Plugin.Log("[QoL] slot-queue: cancelled by user");
        CancelInternal(silent: false);
    }

    // Only end the queue when the user actually connects to the target
    // endpoint. Joining a different server or going into local practice
    // leaves the queue running in the background so the user can keep
    // monitoring the target — and we yank them in as soon as a slot
    // opens.
    private static void OnClientConnected(ClientConnected _)
    {
        if (!IsActive) return;
        try
        {
            var conn = GlobalStateManager.ConnectionState.Connection;
            var ep = conn?.EndPoint;
            var target = _targetEndPoint;
            bool matchesTarget = ep != null && target != null
                                 && ep.ipAddress == target.ipAddress
                                 && ep.port == target.port;
            if (matchesTarget)
            {
                Plugin.Log("[QoL] slot-queue: joined target — closing panel");
                CancelInternal(silent: false);
            }
            else
            {
                Plugin.Log($"[QoL] slot-queue: connected to {(ep?.ToString() ?? "?")}, keeping queue alive for {target?.ipAddress}:{target?.port}");
                // Connecting to a different server resets the "joining"
                // state — we're not joining the target right now, we're
                // connected to a side server.
                _joining = false;
            }
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] slot-queue OnClientConnected check failed: " + e.Message); }
    }

    private static void CancelInternal(bool silent)
    {
        var cts = _cts;
        _cts = null;
        if (cts != null)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
        _targetEndPoint = null;
        _targetName = null;
        _targetPassword = null;
        _joining = false;
        _lastPingUnreachable = false;
        _startedUtc = DateTime.MinValue;
        // Hand the status back. IsActive is already false here, so vanilla's
        // own status (or none) is what repaints.
        if (!silent) MatchmakingPanelOverlay.ClearStatus();
    }

    // ─────────────────────────── main loop ────────────────────────────────
    //
    // Single Task that ticks at 4Hz. Each tick:
    //   * Re-publishes the status on the main thread (elapsed time, state).
    //   * Every 3rd tick (~750ms), starts a non-awaited ping. The ping
    //     updates _lastPingUnreachable when done and, on slot detection,
    //     marshals the auto-join to main.
    private static async Task PollLoopAsync(CancellationToken token)
    {
        _consecutiveFailures = 0;
        _lastPingUnreachable = false;
        int tick = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                MainThread.Run(RenderTick);

                if (tick % PingEveryNTicks == 0)
                {
                    // Fire-and-forget ping. If a previous ping is still
                    // running we skip launching another (TCP connect +
                    // up-to-1s response wait > 250ms tick).
                    if (!_pingingNow)
                    {
                        _ = Task.Run(() => RunOnePingAsync(token), token);
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[QoL] ServerSlotQueue tick failed: " + e.Message); }

            try { await Task.Delay(LoopTickMs, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            tick++;
        }
    }

    private static async Task RunOnePingAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        // A join is already in flight for this target — don't stack
        // another join request on top of the in-progress handshake.
        // The connect outcome (OnClientConnected, or a fresh ServerFull
        // rejection re-arming us) clears _joining and resumes pinging.
        if (_joining) return;
        var ep = _targetEndPoint;
        if (ep == null) return;
        _pingingNow = true;
        try
        {
            (int players, int maxPlayers)? preview = await PingTargetServerAsync(ep, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;

            // Log throttle — print every 10th status ping so the log
            // doesn't fill up during a long wait. Slot-open and the first
            // failure after a successful streak still log unconditionally
            // since they're state transitions worth always seeing.
            int n = ++_pingCount;
            bool verbose = (n % LogEveryNPings) == 0;

            if (preview.HasValue)
            {
                bool wasUnreachable = _lastPingUnreachable;
                _lastPingUnreachable = false;
                _consecutiveFailures = 0;

                if (verbose || wasUnreachable)
                    Plugin.Log($"[QoL] slot-queue ping #{n} {ep.ipAddress}:{ep.port} -> {preview.Value.players}/{preview.Value.maxPlayers}");

                if (preview.Value.players < preview.Value.maxPlayers)
                {
                    Plugin.Log($"[QoL] slot-queue: slot opened on {ep.ipAddress}:{ep.port} ({preview.Value.players}/{preview.Value.maxPlayers}) — auto-joining");
                    _joining = true;
                    MainThread.Run(TryJoin);
                }
            }
            else
            {
                bool wasReachable = !_lastPingUnreachable;
                _lastPingUnreachable = true;
                _consecutiveFailures++;
                if (verbose || wasReachable)
                    Plugin.Log($"[QoL] slot-queue ping #{n} {ep.ipAddress}:{ep.port} -> unreachable (#{_consecutiveFailures})");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Plugin.LogError("[QoL] slot-queue ping threw: " + e.Message); }
        finally { _pingingNow = false; }
    }

    // TCP preview ping through the game's ServerPinger (the server browser's
    // own ping). It reports every improved sample; the last one wins.
    // Returns (players, maxPlayers) on success, null on failure / timeout.
    private static async Task<(int players, int maxPlayers)?> PingTargetServerAsync(EndPoint endPoint, CancellationToken token)
    {
        (int p, int m)? captured = null;
        try
        {
            bool ok = await ServerPinger.PingAsync(endPoint, preview =>
            {
                if (preview != null) captured = (preview.players, preview.maxPlayers);
            }, token).ConfigureAwait(false);
            return ok ? captured : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            // An unreachable / connection-refused host can throw here on
            // every ping. RunOnePingAsync already reports the
            // reachable→unreachable transition (and the throttled status
            // line), so keep this at debug level.
            Plugin.LogDebug($"[QoL] slot-queue ping exception: {e.Message}");
            return null;
        }
    }

    // Publish the queue status on the main thread. Idempotent and cheap —
    // MatchmakingPanelOverlay only repaints when the status actually
    // changes (once a second for the clock).
    private static void RenderTick()
    {
        if (!IsActive) return;
        if (MatchmakingPanelOverlay.IsVanillaMatchmakingActive()) return;

        string status;
        MatchmakingStatusTone tone;
        if (_joining)
        {
            status = "CONNECTING";
            tone = MatchmakingStatusTone.Success;
        }
        else if (_lastPingUnreachable)
        {
            status = "SERVER UNREACHABLE — RETRYING";
            tone = MatchmakingStatusTone.Failure;
        }
        else
        {
            status = "WAITING FOR A SLOT";
            tone = MatchmakingStatusTone.Pending;
        }

        // Detail: target server name plus elapsed time. Reset _startedUtc on
        // cancel keeps fresh queues from inheriting old elapsed.
        string detail = _targetName ?? "";
        if (_startedUtc != DateTime.MinValue)
        {
            int sec = (int)(DateTime.UtcNow - _startedUtc).TotalSeconds;
            detail = string.IsNullOrEmpty(detail)
                ? TimeUtils.FormatClock(sec)
                : detail + "  " + TimeUtils.FormatClock(sec);
        }

        MatchmakingPanelOverlay.SetStatus(status, detail, tone);
    }

    private static void TryJoin()
    {
        try
        {
            var ep = _targetEndPoint;
            if (ep == null) { Plugin.LogDebug("[QoL] slot-queue TryJoin: no target"); return; }
            Plugin.Log($"[QoL] slot-queue: ServerJoinRequested({ep.ipAddress}:{ep.port}, pw={(string.IsNullOrEmpty(_targetPassword) ? "no" : "yes")})");
            // ConnectionManager disconnects from any current server first
            // (pendingConnection) and then starts the join.
            EventManager.Trigger(new ServerJoinRequested(ep.ipAddress, ep.port, _targetPassword ?? ""));
        }
        catch (Exception e) { Plugin.LogError("[QoL] slot-queue TryJoin failed: " + e); }
    }

    private static string TryGetSavedPassword(EndPoint ep)
    {
        if (ep == null) return null;
        string key = ep.ipAddress + ":" + ep.port;
        var store = Settings.Current?.savedServerPasswords;
        return (store != null && store.TryGetValue(key, out var pw)) ? pw : null;
    }

    private static string ResolveServerName(EndPoint ep)
    {
        if (ep == null) return null;
        string key = ep.ipAddress + ":" + ep.port;
        // Try the saved-passwords name cache first (populated by the
        // server browser as it pings each row this session).
        var name = SavedServerPasswords.GetCachedServerName(key);
        if (!string.IsNullOrEmpty(name)) return name;
        // Fall back to favorites cache.
        return ServerBrowserSort.GetFavoriteCachedName(key);
    }

    // The patches that substitute this status for vanilla's — and that keep
    // our CANCEL out of the player's matchmaking state — are shared with
    // Quick Join and live in MatchmakingPanelOverlay.
}
