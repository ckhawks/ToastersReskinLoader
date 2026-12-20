// MatchmakingPanelOverlay — shared shim over the vanilla matchmaking status
// display.
//
// Both the server slot-queue (ServerSlotQueue) and the title-screen Quick
// Join (MainMenuButtons) borrow the vanilla matchmaking status so they get
// its styling for free. In b1494 that status is declarative: UIMatchmaking
// (the floating status card) and UIFooter (the CANCEL / JOIN MATCH button)
// both paint from MatchmakingStatus.GetCurrent(), and both route their
// action button through MatchmakingStatus.RequestAction(). So instead of
// poking labels, a claimant publishes a status here and we substitute it
// for vanilla's in GetCurrent, then mark both views dirty so they repaint.
// The CANCEL action is intercepted in RequestAction and raised as
// CancelRequested instead of reaching the player's matchmaking state.
//
// This file also owns the *arbitration* policy, because three things want
// the status: vanilla matchmaking (ranked / party queue), ServerSlotQueue,
// and MainMenuButtons' Quick Join. The rule is simple:
//
//   Vanilla matchmaking always wins. It has a hard join deadline and a
//   match already allocated server-side; the two mod overlays are
//   conveniences the user can trivially restart.
//
// The patches at the bottom enforce that rule for every claimant at once,
// so a future overlay only has to report itself in IsClaimedByMod.

using System;
using System.Reflection;
using HarmonyLib;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class MatchmakingPanelOverlay
{
    private static readonly MethodInfo _markDirty = AccessTools.Method(typeof(UIView), "MarkDirty");

    // The status the current claimant wants shown, or null when no mod
    // overlay is painting.
    private static MatchmakingStatus? _modStatus;

    // Raised (main thread) when the user clicks CANCEL on a mod overlay.
    // Each claimant subscribes and only acts while it is the active one.
    internal static event Action CancelRequested;

    // Publish a status. Action is always Stop so vanilla offers a CANCEL
    // button wherever it shows one (footer, pause-menu status card).
    internal static void SetStatus(string text, string detail, MatchmakingStatusTone tone)
    {
        var status = new MatchmakingStatus(
            Text: text ?? "",
            Action: MatchmakingAction.Stop,
            Detail: detail ?? "",
            IsActionEnabled: true,
            Tone: tone);
        if (_modStatus.HasValue && _modStatus.Value == status) return;
        _modStatus = status;
        Repaint();
    }

    // Drop the mod status and let vanilla repaint from its own state.
    internal static void ClearStatus()
    {
        if (!_modStatus.HasValue) return;
        _modStatus = null;
        Repaint();
    }

    // Drops any mod status and every CancelRequested listener, then repaints
    // so the status card and footer show vanilla's own state. For
    // Plugin.OnDisable; call it AFTER ServerSlotQueue.Teardown and
    // MainMenuButtons.Teardown (their teardowns may still clear the status
    // through us) and AFTER harmony.UnpatchSelf, so the repaint reads the
    // unpatched GetCurrent. Idempotent.
    internal static void Teardown()
    {
        CancelRequested = null;
        _modStatus = null;
        Repaint();
    }

    // Ask the views that paint the matchmaking status to repaint. Both only
    // re-render when dirty, and nothing else marks them dirty when a mod
    // overlay's state changes.
    internal static void Repaint()
    {
        try
        {
            var ui = GameSingleton<UIManager>.Instance;
            if (ui == null || _markDirty == null) return;
            var matchmaking = ui.GetComponent<UIMatchmaking>();
            if (matchmaking != null) _markDirty.Invoke(matchmaking, null);
            var footer = ui.GetComponent<UIFooter>();
            if (footer != null) _markDirty.Invoke(footer, null);
        }
        catch (Exception e) { Plugin.LogDebug("[QoL] matchmaking-panel: repaint failed: " + e.Message); }
    }

    // Toast helper shared by the claimants; a stable name makes a repeat
    // replace the previous toast.
    internal static void ShowToast(string name, string message, float seconds)
        => ui.UITools.ShowToast(name, message, ToastTone.Info, seconds);

    // ─────────────────────────── arbitration ──────────────────────────────

    // True while vanilla matchmaking has something to show: every phase
    // except Idle (no queue) and InMatch (connected to the match, where
    // vanilla hides the status). Gating on the lineup data alone would lock
    // the mod overlays out for as long as the player is in a ranked game.
    internal static bool IsVanillaMatchmakingActive()
    {
        try
        {
            var phase = GlobalStateManager.MatchmakingState.Phase;
            return phase != MatchmakingPhase.Idle && phase != MatchmakingPhase.InMatch;
        }
        catch (Exception e)
        {
            // Can't tell → treat the status as free. Failing open keeps the
            // mod overlays working rather than silently disabling them if the
            // state shape changes in a future Puck build.
            Plugin.LogDebug("[QoL] matchmaking-panel: state probe failed: " + e.Message);
            return false;
        }
    }

    // True while one of our overlays is the thing actually on screen. Both
    // claimants are in this namespace and already reference each other, so a
    // direct check beats a registration list for two entries.
    //
    // The !IsVanillaMatchmakingActive() term applies the arbitration rule up
    // front so every consumer inherits it: a claimant's flag can outlive the
    // hand-over by a frame (Quick Join's flag isn't cleared until its
    // background task unwinds), and answering "yes, ours" there would swallow
    // the CANCEL the user just pressed to stop their own matchmaking.
    internal static bool IsClaimedByMod()
        => (ServerSlotQueue.IsActive || MainMenuButtons.IsQuickJoinActive)
           && !IsVanillaMatchmakingActive();

    // ───────────────────────── ownership patches ──────────────────────────

    // Substitute the mod status for vanilla's while a mod owns the display.
    // Vanilla's own status wins the moment matchmaking is active.
    [HarmonyPatch(typeof(MatchmakingStatus), nameof(MatchmakingStatus.GetCurrent))]
    private static class Patch_GetCurrent
    {
        [HarmonyPostfix]
        static void Postfix(ref MatchmakingStatus __result)
        {
            if (_modStatus.HasValue && IsClaimedByMod())
                __result = _modStatus.Value;
        }
    }

    // CANCEL on a mod overlay means "cancel the overlay" and must not reach
    // into the player's matchmaking state (MatchmakingStopRequested).
    [HarmonyPatch(typeof(MatchmakingStatus), nameof(MatchmakingStatus.RequestAction))]
    private static class Patch_RequestAction
    {
        [HarmonyPrefix]
        static bool Prefix()
        {
            if (!_modStatus.HasValue || !IsClaimedByMod()) return true;
            try { CancelRequested?.Invoke(); }
            catch (Exception e) { Plugin.LogWarning("[QoL] matchmaking-panel: cancel handler failed: " + e.Message); }
            return false;
        }
    }
}
