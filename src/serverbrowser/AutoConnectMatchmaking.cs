// AutoConnectMatchmaking — when a matchmaking match is offered (server
// assigned, not yet connected), join it immediately instead of waiting for
// the user to click JOIN MATCH or for the vanilla auto-join countdown.
//
// Vanilla wiring (b1494):
//   * MatchmakingCoordinator derives GlobalStateManager.MatchmakingState from
//     the player's lineup-server data. A freshly offered match is phase
//     AutoJoining (a <=10s countdown that then raises MatchJoinRequested) or
//     AwaitingJoin (countdown over, join window still open).
//   * The JOIN MATCH button (MatchmakingStatus.RequestAction) raises the same
//     payload-less MatchJoinRequested; JoinRequestRouter resolves the endpoint.
//
// We listen for MatchmakingStateChanged and raise MatchJoinRequested the
// first time a match enters one of those two phases. A per-match-id guard
// prevents double-fires while the state keeps ticking, and resets when the
// player leaves the offered phases (connected, cancelled, expired).

using System;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

public static class AutoConnectMatchmaking
{
    private static bool _subscribed;
    private static string _firedForMatchId;

    public static void Enable()
    {
        if (_subscribed) return;
        _subscribed = true;
        EventManager.Subscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged);
        Plugin.Log("[AutoConnectMatchmaking] Enabled");
    }

    // Also the Plugin.OnDisable teardown entry point. Idempotent; order
    // relative to harmony.UnpatchSelf does not matter.
    public static void Disable()
    {
        _firedForMatchId = null;
        if (!_subscribed) return;
        _subscribed = false;
        try { EventManager.Unsubscribe<MatchmakingStateChanged>(OnMatchmakingStateChanged); }
        catch (Exception ex) { Plugin.LogError($"[AutoConnectMatchmaking] unsubscribe failed: {ex.Message}"); }
        Plugin.Log("[AutoConnectMatchmaking] Disabled");
    }

    private static void OnMatchmakingStateChanged(MatchmakingStateChanged message)
    {
        var phase = message.NewMatchmakingState.Phase;
        bool offered = phase == MatchmakingPhase.AutoJoining || phase == MatchmakingPhase.AwaitingJoin;
        if (!offered)
        {
            // Re-arm so a subsequent match can auto-connect again.
            _firedForMatchId = null;
            return;
        }

        string matchId = GlobalStateManager.PlayerState.LineupServerData?.match?.id ?? "";
        if (_firedForMatchId == matchId) return;

        _firedForMatchId = matchId;
        Plugin.Log("[AutoConnectMatchmaking] Match ready — firing auto-connect");
        try
        {
            EventManager.Trigger<MatchJoinRequested>();
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[AutoConnectMatchmaking] connect event failed: {ex.Message}");
            _firedForMatchId = null;
        }
    }
}
