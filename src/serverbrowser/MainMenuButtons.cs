// MainMenuButtons — injects two optional shortcuts into the title screen
// (UIMainMenu) right under the vanilla Play button:
//
//   * QUICK JOIN (default on)   — refresh the master server list, score
//                                  every server that passes the user's
//                                  saved browser filters, and auto-join
//                                  the best match. "Best" = highest
//                                  player ratio that isn't full, ping
//                                  tiebreaker, mild bump for official
//                                  "Toaster's Rink" servers (by name).
//   * SERVER BROWSER (default off) — opens the vanilla UIServerBrowser
//                                  from the title screen so the user
//                                  doesn't have to step through Play.
//
// Both buttons are styled to match the vanilla menu buttons by copying
// the PlayButton's USS class list — that way they pick up whatever skin
// the game / TR is currently rendering with.
//
// Quick Join borrows the vanilla matchmaking status briefly to show
// "FINDING BEST SERVER…" while the refresh wave runs. Two other things want
// that same status — vanilla matchmaking and ServerSlotQueue — so Quick Join
// refuses to start behind either one and stands down if one claims it
// mid-run. MatchmakingPanelOverlay owns that arbitration policy and the
// Harmony patches enforcing it; this file only reports itself as a
// claimant (IsQuickJoinActive) and handles its own refuse / stand-down.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class MainMenuButtons
{
    private const string QuickJoinButtonName = "ToasterQuickJoinButton";
    private const string BrowserButtonName   = "ToasterMainMenuBrowserButton";

    // Cached references — refreshed when the underlying buttons are
    // detached (e.g. after a panel rebuild).
    private static Button _quickJoinButton;
    private static Button _browserButton;

    // Quick-join scoring config. The name bonus nudges official Toaster's
    // Rink servers up the ranking; they're named "Toaster's Rink …", not
    // tagged "[TR]", so match the name (apostrophe optional, straight or
    // curly).
    private const int  QuickJoinTimeoutMs = 5000;
    private const int  QuickJoinPollMs    = 250;
    private const float TrBonus           = 0.05f;
    private static readonly Regex TrTagPattern = new(@"toaster['’]?s\s+rink", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static volatile bool QuickJoinInFlight;
    private static CancellationTokenSource _qjCts;

    // Set by the server-browser wave events while a quick join is waiting
    // on the refresh it started.
    private static volatile bool _qjPingsCompleted;

    // Reported to MatchmakingPanelOverlay.IsClaimedByMod so the shared
    // ownership patches count Quick Join as a claimant of the matchmaking
    // status. True for the whole run even on the ticks where SetOverlay
    // deferred to the slot queue — in that case the slot queue is claiming it
    // instead, so the combined answer is still "a mod owns this".
    internal static bool IsQuickJoinActive => QuickJoinInFlight;

    // Latched when we abort because vanilla matchmaking took the status.
    // Needed because QuickJoinInFlight isn't cleared synchronously — the
    // background task clears it as it unwinds — so the hand-over watch would
    // otherwise re-fire (re-logging, re-toasting) on every subsequent state
    // change until then.
    private static bool _qjYieldedToMatchmaking;

    // Set true when the user opened the browser via OUR main-menu button.
    // Vanilla's close (X or Esc, both via UINavigator) navigates to Play in
    // the locker room, but if we put the user there, closing should return
    // them where they came from (the title screen). Consumed on the next
    // navigation away from the browser.
    private static bool _openedFromMainMenu;

    // ─────────────────────────── lifecycle ────────────────────────────────
    //
    // UIMainMenu.Initialize runs on every UIReady (patched below), and
    // MainMenuShown fires each time the menu opens. Either one re-injects.
    // We also do an immediate injection if the menu is already initialized
    // at plugin enable time.

    public static void Initialize()
    {
        try
        {
            EventManager.Subscribe<MainMenuShown>(OnMainMenuShown);
            EventManager.Subscribe<UINavigationChanged>(OnUINavigationChanged);
            // Drop the "opened from main menu" intent any time the
            // connection state flips (they joined a server, got
            // disconnected, etc.) so a stale flag doesn't survive long
            // enough to redirect a subsequent vanilla-opened close.
            EventManager.Subscribe<ConnectionStateChanged>(OnConnectionStateChanged);
            // CANCEL on the borrowed matchmaking status cancels an in-flight
            // Quick Join. The slot queue also listens but only acts when ITS
            // state is active, and the two can no longer be running at once
            // (OnClickQuickJoin refuses to start behind a queue).
            MatchmakingPanelOverlay.CancelRequested += OnMatchmakingCancel;
            // Matchmaking hand-over watch — the same state vanilla's status
            // views paint from, so we abort exactly when it wants the status
            // back. Mirrors ServerSlotQueue's watch.
            EventManager.Subscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged);
            EventManager.Subscribe<ServerBrowserPingsCompleted>(OnServerBrowserPingsCompleted);
            // Catch the case where the main menu is already open by the
            // time our plugin loaded — schedule the inject for the next
            // frame so any in-flight UI setup has settled.
            MainThread.Run(RefreshForCurrentMenu);
            Plugin.Log("[QoL] MainMenuButtons: initialized");
        }
        catch (Exception e) { Plugin.LogError("[QoL] MainMenuButtons.Initialize failed: " + e); }
    }

    public static void Teardown()
    {
        // Cancel an in-flight quick join. Without this its background task
        // outlives OnDisable and can still drive the matchmaking status or
        // raise a join after the user has turned the mod off. Its own
        // finally clause handles the overlay teardown and CTS disposal.
        try { _qjCts?.Cancel(); } catch { }
        try { EventManager.Unsubscribe<MainMenuShown>(OnMainMenuShown); } catch { }
        try { EventManager.Unsubscribe<UINavigationChanged>(OnUINavigationChanged); } catch { }
        try { EventManager.Unsubscribe<ConnectionStateChanged>(OnConnectionStateChanged); } catch { }
        try { MatchmakingPanelOverlay.CancelRequested -= OnMatchmakingCancel; } catch { }
        try { EventManager.Unsubscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged); } catch { }
        try { EventManager.Unsubscribe<ServerBrowserPingsCompleted>(OnServerBrowserPingsCompleted); } catch { }

        // Stop counting as a status claimant right away: a SetOverlay already
        // queued on the main thread checks this flag and bails. The task's
        // own finally still clears the overlay and disposes the CTS.
        QuickJoinInFlight = false;
        _qjPingsCompleted = false;
        _qjYieldedToMatchmaking = false;
        _openedFromMainMenu = false;
        try { ClearOverlay(); } catch { }

        // Take the injected QUICK JOIN / SERVER BROWSER buttons back out of
        // the title screen. Order relative to harmony.UnpatchSelf does not
        // matter: the Initialize postfix only re-injects on a UI reload.
        try { _quickJoinButton?.RemoveFromHierarchy(); } catch { }
        try { _browserButton?.RemoveFromHierarchy(); } catch { }
        _quickJoinButton = null;
        _browserButton = null;
        try
        {
            var menu = CurrentMenu();
            var container = menu == null
                ? null
                : AccessTools.Field(typeof(UIMainMenu), "mainMenu")?.GetValue(menu) as VisualElement;
            container?.Q<Button>(QuickJoinButtonName)?.RemoveFromHierarchy();
            container?.Q<Button>(BrowserButtonName)?.RemoveFromHierarchy();
        }
        catch { }
    }

    [HarmonyPatch(typeof(UIMainMenu), "Initialize")]
    private static class Patch_Initialize
    {
        // Initialize re-runs after every UI reload against a fresh visual
        // tree, which drops our buttons.
        [HarmonyPostfix]
        static void Postfix(UIMainMenu __instance)
        {
            try { RebuildButtons(__instance); }
            catch (Exception e) { Plugin.LogError("[QoL] MainMenuButtons Initialize postfix failed: " + e); }
        }
    }

    private static void OnMatchmakingCancel()
    {
        if (!QuickJoinInFlight) return;
        Plugin.Log("[QoL] quick-join: cancelled by user");
        try { _qjCts?.Cancel(); } catch { }
        ClearOverlay();
    }

    private static void OnServerBrowserPingsCompleted(ServerBrowserPingsCompleted _)
    {
        if (QuickJoinInFlight) _qjPingsCompleted = true;
    }

    // Vanilla matchmaking outranks quick-join for the status, and a quick-join
    // would also drag the player onto an unrelated server mid-queue. Bail out
    // if a queue appears while we're running — realistically a party leader
    // queueing for the group, which never routes through our button and so
    // can't be caught by the check in OnClickQuickJoin.
    private static void OnMatchmakingStateChanged(MatchmakingStateChanged _)
    {
        if (!QuickJoinInFlight || _qjYieldedToMatchmaking) return;
        if (!MatchmakingPanelOverlay.IsVanillaMatchmakingActive()) return;
        _qjYieldedToMatchmaking = true;
        Plugin.Log("[QoL] quick-join: matchmaking claimed the panel — aborting");
        try { _qjCts?.Cancel(); } catch { }
        // ClearOverlay hands the status back to vanilla for us.
        ClearOverlay();
        ShowExclusionToast("Quick Join cancelled — matchmaking started.");
    }

    private static void OnMainMenuShown(MainMenuShown _)
    {
        try { RefreshForCurrentMenu(); }
        catch (Exception e) { Plugin.LogError("[QoL] OnMainMenuShown failed: " + e); }
    }

    // Vanilla's close (button or Esc) navigates the browser back to Play in
    // the locker room. When the user came from our title-screen button, send
    // them back to the title screen instead. NewServer / DirectConnect are
    // sub-screens of the browser that return to it, so the intent survives
    // those.
    private static void OnUINavigationChanged(UINavigationChanged message)
    {
        if (!_openedFromMainMenu) return;
        var oldScreen = message.OldUINavigation.Screen;
        var newScreen = message.NewUINavigation.Screen;
        if (oldScreen != UIScreen.ServerBrowser) return;
        if (newScreen == UIScreen.ServerBrowser
            || newScreen == UIScreen.NewServer
            || newScreen == UIScreen.DirectConnect) return;

        _openedFromMainMenu = false;
        if (newScreen != UIScreen.Play) return;
        // Deferred: re-setting navigation from inside its own change event
        // would hand later listeners a stale Old/New pair.
        MainThread.Run(() =>
        {
            try
            {
                if (GlobalStateManager.UINavigation.Screen != UIScreen.Play) return;
                Navigate(UIScreen.MainMenu);
            }
            catch (Exception e) { Plugin.LogWarning("[QoL] browser close redirect failed: " + e.Message); }
        });
    }

    private static void OnConnectionStateChanged(ConnectionStateChanged _)
    {
        // Any join / disconnect invalidates the "came from main menu"
        // intent — by the time the browser is closeable again the user
        // is in a totally different flow.
        _openedFromMainMenu = false;
    }

    private static void Navigate(UIScreen screen)
    {
        // UINavigation is a readonly record struct (init-only setters).
        GlobalStateManager.UINavigation = GlobalStateManager.UINavigation with { Screen = screen };
    }

    private static UIMainMenu CurrentMenu()
        => GameSingleton<UIManager>.Instance?.GetComponent<UIMainMenu>();

    // Public so the QoL settings toggles can ask us to re-apply state
    // without waiting for the next Show event.
    public static void RefreshForCurrentMenu()
    {
        try
        {
            var menu = CurrentMenu();
            if (menu == null || !menu.IsInitialized)
            {
                Plugin.Log("[QoL] MainMenuButtons: main menu not initialized, skipping inject");
                return;
            }
            RebuildButtons(menu);
        }
        catch (Exception e) { Plugin.LogError("[QoL] MainMenuButtons refresh failed: " + e); }
    }

    private static void RebuildButtons(UIMainMenu menu)
    {
        var cfg = Settings.Current;
        if (cfg == null)
        {
            Plugin.Log("[QoL] MainMenuButtons.RebuildButtons: no config yet, skipping");
            return;
        }

        var mainMenuContainer = AccessTools
            .Field(typeof(UIMainMenu), "mainMenu")
            ?.GetValue(menu) as VisualElement;
        if (mainMenuContainer == null)
        {
            Plugin.LogWarning("[QoL] MainMenuButtons: mainMenu container not found, skipping inject");
            return;
        }

        var playButton = mainMenuContainer.Q<Button>("PlayButton");
        if (playButton == null)
        {
            Plugin.LogWarning("[QoL] MainMenuButtons: PlayButton not found, skipping inject");
            return;
        }

        Plugin.Log($"[QoL] MainMenuButtons.RebuildButtons: quickJoin={cfg.enableMainMenuQuickJoin} browser={cfg.enableMainMenuServerBrowser}");

        // Quick Join button — slot 0 immediately after Play.
        if (cfg.enableMainMenuQuickJoin)
        {
            if (_quickJoinButton == null || _quickJoinButton.parent != mainMenuContainer)
            {
                _quickJoinButton = MakeMenuButton(playButton, "QUICK JOIN", QuickJoinButtonName, OnClickQuickJoin);
                int idx = mainMenuContainer.IndexOf(playButton) + 1;
                mainMenuContainer.Insert(idx, _quickJoinButton);
            }
        }
        else if (_quickJoinButton != null)
        {
            _quickJoinButton.RemoveFromHierarchy();
            _quickJoinButton = null;
        }

        // Server Browser button — slot immediately after Quick Join.
        if (cfg.enableMainMenuServerBrowser)
        {
            if (_browserButton == null || _browserButton.parent != mainMenuContainer)
            {
                _browserButton = MakeMenuButton(playButton, "SERVER BROWSER", BrowserButtonName, OnClickServerBrowser);
                int anchor = _quickJoinButton != null && _quickJoinButton.parent == mainMenuContainer
                    ? mainMenuContainer.IndexOf(_quickJoinButton) + 1
                    : mainMenuContainer.IndexOf(playButton) + 1;
                mainMenuContainer.Insert(anchor, _browserButton);
            }
        }
        else if (_browserButton != null)
        {
            _browserButton.RemoveFromHierarchy();
            _browserButton = null;
        }
    }

    // Clones the vanilla PlayButton's class list so the new buttons
    // adopt whatever the active stylesheet looks like (matches the
    // theme automatically across Toaster skins).
    private static Button MakeMenuButton(Button template, string text, string name, Action onClick)
    {
        var btn = new Button(onClick) { name = name, text = text };
        foreach (var cls in template.GetClasses())
            btn.AddToClassList(cls);
        return btn;
    }

    // ─────────────────────────── click handlers ───────────────────────────

    private static void OnClickServerBrowser()
    {
        try
        {
            // Screens are driven by GlobalStateManager.UINavigation in b1494;
            // the browser shows itself (and requests a refresh) when the
            // screen becomes ServerBrowser. We additionally flag the origin
            // so the close redirect can return the user to MainMenu instead
            // of Play (vanilla's default).
            Navigate(UIScreen.ServerBrowser);
            _openedFromMainMenu = true;
        }
        catch (Exception e) { Plugin.LogError("[QoL] OnClickServerBrowser failed: " + e); }
    }

    private static void OnClickQuickJoin()
    {
        if (QuickJoinInFlight)
        {
            Plugin.Log("[QoL] quick-join: already in flight");
            return;
        }
        // Mutually exclusive with the vanilla matchmaking queue: quick-join
        // both borrows the status matchmaking is using AND would connect the
        // player to an unrelated server mid-queue. You can back out to the
        // title screen while still queued, so this button is reachable in
        // that state — refuse rather than fight over the status.
        if (MatchmakingPanelOverlay.IsVanillaMatchmakingActive())
        {
            Plugin.Log("[QoL] quick-join: matchmaking is active — refusing to start");
            ShowExclusionToast("Can't quick join while you're in matchmaking.");
            return;
        }
        if (ServerSlotQueue.IsActive)
        {
            Plugin.Log("[QoL] quick-join: slot queue is active — refusing to start");
            ShowExclusionToast("Cancel your server queue before using Quick Join.");
            return;
        }
        QuickJoinInFlight = true;
        _qjYieldedToMatchmaking = false;
        _qjPingsCompleted = false;
        _qjCts = new CancellationTokenSource();
        var token = _qjCts.Token;
        try { Task.Run(() => QuickJoinAsync(token)); }
        catch (Exception e)
        {
            QuickJoinInFlight = false;
            try { _qjCts.Dispose(); } catch { }
            _qjCts = null;
            Plugin.LogError("[QoL] quick-join kickoff failed: " + e);
        }
    }

    // ──────────────────────── quick-join flow ─────────────────────────────

    private static async Task QuickJoinAsync(CancellationToken token)
    {
        try
        {
            // Show our status on the borrowed matchmaking display. The slot
            // queue and quick-join are mutually exclusive in practice (a
            // slot-queue is already running for a target, quick-join is for
            // picking a fresh target).
            MainThread.Run(() => SetOverlay("FINDING BEST SERVER", "Scanning available servers"));

            // Kick the refresh wave: ServerBrowserManager fetches the
            // endpoint list and pings every server whether or not the
            // browser is open; UIServerBrowser collects the previews.
            MainThread.Run(TriggerRefresh);

            // Wait until the wave reports done (ServerBrowserPingsCompleted),
            // QuickJoinTimeoutMs elapses (use what we have), or the user
            // cancelled (token).
            var deadline = DateTime.UtcNow.AddMilliseconds(QuickJoinTimeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                try { await Task.Delay(QuickJoinPollMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (token.IsCancellationRequested) return;
                if (_qjPingsCompleted) break;
            }
            if (token.IsCancellationRequested) return;

            // Collect candidates on main, score off main.
            List<Candidate> candidates = null;
            MarshalToMainSync(() => candidates = CollectCandidates());

            if (candidates == null || candidates.Count == 0)
            {
                MainThread.Run(() => SetOverlay("NO MATCH FOUND", "no servers pass your saved filters"));
                try { await Task.Delay(2000, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                MainThread.Run(ClearOverlay);
                return;
            }

            var best = candidates.OrderByDescending(c => c.Score).First();
            Plugin.Log($"[QoL] quick-join: best is {best.IpAddress}:{best.Port} ({best.Name}) — {best.Players}/{best.MaxPlayers} @ {best.Ping}ms (score {best.Score:0.000})");

            MainThread.Run(() => SetOverlay("CONNECTING", best.Name));
            // Re-checked on the main thread: a Teardown between queueing and
            // running must not still yank the player onto a server.
            MainThread.Run(() =>
            {
                if (token.IsCancellationRequested) return;
                Connect(best);
            });

            // Tear down our status shortly after dispatching the connect.
            // The vanilla connection flow will drive its own UI from here.
            try { await Task.Delay(800, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            MainThread.Run(ClearOverlay);
        }
        catch (Exception e) { Plugin.LogError("[QoL] quick-join failed: " + e); }
        finally
        {
            // Only release state that is still ours: after a plugin disable
            // and re-enable a newer Quick Join may own the flag and the CTS.
            var cts = _qjCts;
            if (cts == null || cts.Token == token)
            {
                QuickJoinInFlight = false;
                try { cts?.Dispose(); } catch { }
                _qjCts = null;
            }
            // Always ensure the status is torn down on exit — covers the
            // cancel-mid-flight path where the early `return` skipped
            // ClearOverlay above.
            MainThread.Run(ClearOverlay);
        }
    }

    // ────────────────────── candidate / scoring model ─────────────────────

    private sealed class Candidate
    {
        public string IpAddress;
        public ushort Port;
        public string Name;
        public int    Players;
        public int    MaxPlayers;
        public int    Ping;
        public float  Score;
    }

    private static List<Candidate> CollectCandidates()
    {
        var list = new List<Candidate>();
        try
        {
            var browser = ServerBrowserSort.CurrentBrowser();
            if (browser == null) return list;

            // Reuse ServerBrowserSort's preview accessor so the two copies
            // don't drift if vanilla's field name changes in a future build.
            var previews = ServerBrowserSort.GetPreviewMap(browser);
            if (previews == null) return list;

            var cfg = Settings.Current ?? new SettingsConfig();

            foreach (var kv in previews)
            {
                var ep = kv.Key;
                var preview = kv.Value;
                if (ep == null || preview == null) continue;

                // Mirror vanilla IsServerShown + user's saved filters.
                if (preview.ping > cfg.browserMaxPing) continue;
                if (preview.players >= preview.maxPlayers) continue; // skip full per user pref
                // "Treat 12+ as full" applies here regardless of the
                // show-full toggle, exactly like the maxPlayers check
                // above: that toggle governs what the list *displays*,
                // while Quick Join never auto-connects you to a server
                // you can't actually play on.
                if (cfg.enableBrowserTreat12AsFull &&
                    preview.players >= ServerBrowserSort.GameplayFullCap) continue;
                if (preview.players <= 0 && !cfg.browserShowEmpty) continue;
                if (preview.isPasswordProtected && !cfg.browserShowLocked) continue;
                if ((preview.clientRequiredModIds?.Length ?? 0) > 0 && !cfg.browserShowModded) continue;
                // Rows seeded from the preview cache carry players=0 and the
                // last ping; they are not live and must not be joined blind.
                if (ServerPreviewCachePatches.IsStale(ep)) continue;

                // Score: closest-to-full not over. Ping is the tiebreaker
                // — we encode it as a small subtract on the ratio so the
                // single Score field captures the full ordering. TR
                // bonus is a small additive on top.
                float ratio = preview.maxPlayers > 0
                    ? (float)preview.players / preview.maxPlayers
                    : 0f;
                float pingPenalty = preview.ping / 10000f; // 100ms -> 0.01
                float trBonus = !string.IsNullOrEmpty(preview.name) && TrTagPattern.IsMatch(preview.name)
                    ? TrBonus
                    : 0f;
                float score = ratio + trBonus - pingPenalty;

                list.Add(new Candidate
                {
                    IpAddress  = ep.ipAddress,
                    Port       = ep.port,
                    Name       = preview.name,
                    Players    = preview.players,
                    MaxPlayers = preview.maxPlayers,
                    Ping       = preview.ping,
                    Score      = score,
                });
            }
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] CollectCandidates failed: " + e.Message); }
        return list;
    }

    // ─────────────────────── browser control + status ─────────────────────

    private static void TriggerRefresh()
    {
        // b1572: a non-forced refresh can be answered from the backend's recent-answer cache.
        try { EventManager.Trigger(new ServerBrowserRefreshRequested(IsForced: true)); }
        catch (Exception e) { Plugin.LogWarning("[QoL] quick-join TriggerRefresh failed: " + e.Message); }
    }

    private static void Connect(Candidate best)
    {
        try
        {
            // Pull the saved password (if SavedServerPasswords has one);
            // empty string is fine for unlocked servers.
            string key = best.IpAddress + ":" + best.Port;
            string password = Settings.Current?.savedServerPasswords?.TryGetValue(key, out var pw) == true ? pw : "";

            Plugin.Log($"[QoL] quick-join: ServerJoinRequested({best.IpAddress}:{best.Port}, pw={(string.IsNullOrEmpty(password) ? "no" : "yes")})");
            EventManager.Trigger(new ServerJoinRequested(best.IpAddress, best.Port, password));
        }
        catch (Exception e) { Plugin.LogError("[QoL] quick-join Connect failed: " + e); }
    }

    // ─────────────────────────── matchmaking-status overlay ───────────────
    //
    // Uses the same vanilla matchmaking status ServerSlotQueue uses, but
    // only briefly (≤ QuickJoinTimeoutMs + 3s) and only when nothing with a
    // stronger claim is showing it. OnClickQuickJoin already refuses to start
    // in either of those cases; these checks catch a claim that appears
    // mid-run (a party leader queueing for the group is the realistic one)
    // and are why the overlay is re-driven per phase rather than once.

    private static void SetOverlay(string phase, string subtitle)
    {
        // Vanilla matchmaking outranks us — see MatchmakingPanelOverlay.
        if (MatchmakingPanelOverlay.IsVanillaMatchmakingActive())
        {
            Plugin.Log("[QoL] quick-join: matchmaking owns the panel, suppressing overlay");
            return;
        }
        // If the slot queue owns the status, defer to it. We don't try to
        // stack — the queue is the more important indicator (long-lived).
        if (ServerSlotQueue.IsActive)
        {
            Plugin.Log("[QoL] quick-join: slot queue active, suppressing overlay");
            return;
        }
        // Gone by the time a late marshalled call lands (cancelled / done).
        if (!QuickJoinInFlight) return;
        MatchmakingPanelOverlay.SetStatus(phase, subtitle, MatchmakingStatusTone.Pending);
    }

    private static void ClearOverlay()
    {
        // The slot queue publishes its own status; leave it alone.
        if (ServerSlotQueue.IsActive) return;
        MatchmakingPanelOverlay.ClearStatus();
    }

    private static void ShowExclusionToast(string message)
        => MatchmakingPanelOverlay.ShowToast("Toaster_QuickJoin", message, 5f);

    // ─────────────────────────── threading helpers ────────────────────────

    // Marshal an action and block the calling Task thread until it
    // completes on main. Used for the candidate collection, where we need
    // the result synchronously.
    private static void MarshalToMainSync(Action a)
    {
        using var done = new ManualResetEventSlim(false);
        try
        {
            MainThread.Run(() =>
            {
                try { a(); }
                catch (Exception e) { Plugin.LogWarning("[QoL] quick-join marshal-sync inner: " + e.Message); }
                // Guard the Set: if our Wait already timed out (e.g. main
                // thread stalled on a loading screen) the `using` below has
                // disposed `done`, and a late Set() would throw
                // ObjectDisposedException onto the main-thread pump.
                finally { try { done.Set(); } catch { } }
            });
            // Reasonable hard cap so a hung main thread doesn't pin our
            // background task forever.
            done.Wait(QuickJoinTimeoutMs);
        }
        catch (Exception e) { Plugin.LogWarning("[QoL] quick-join marshal-sync failed: " + e.Message); }
    }
}
