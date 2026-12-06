// AnnouncementHideGuard — the goal announcement ("BLUE SCORES!") banner is shown
// by UIAnnouncements.ShowScore and, in the shipped game, only hidden when the
// score game phase transitions to the next phase. Two ways it can linger on
// screen:
//   * the client leaves the server mid-score-phase, so the transition that would
//     hide it never arrives, or
//   * the phase (a coalescing NetworkVariable) skips past the score phase, so the
//     exact score->next edge the vanilla hide waits on is never observed.
//
// Mirror of the vanilla PUCK-321 fix: clear the banner on client stop and on any
// state change into a non-score phase. Subscribes to the events directly rather
// than patching a controller handler so it works regardless of which game build
// the mod loads against.
//
// b1494: UIAnnouncements does the same itself (OnGameStateChanged/OnClientStopped
// call its private HideScore), so this is a belt-and-braces duplicate. HideScore
// is private now; it is invoked by reflection on the view component.

using System;
using System.Reflection;
using HarmonyLib;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

public static class AnnouncementHideGuard
{
    private static bool _subscribed;

    private static readonly MethodInfo _hideScore = AccessTools.Method(typeof(UIAnnouncements), "HideScore");

    public static void Enable()
    {
        if (_subscribed) return;
        _subscribed = true;
        EventManager.Subscribe<ClientStopped>(OnClientStopped);
        EventManager.Subscribe<GameStateChanged>(OnGameStateChanged);
        Plugin.Log("[AnnouncementHideGuard] Enabled");
    }

    public static void Disable()
    {
        if (!_subscribed) return;
        _subscribed = false;
        EventManager.Unsubscribe<ClientStopped>(OnClientStopped);
        EventManager.Unsubscribe<GameStateChanged>(OnGameStateChanged);
        Plugin.Log("[AnnouncementHideGuard] Disabled");
    }

    private static void OnClientStopped(ClientStopped _)
    {
        HideScore();
    }

    private static void OnGameStateChanged(GameStateChanged message)
    {
        GamePhase phase = message.NewGameState.Phase;
        bool isScorePhase = phase == GamePhase.BlueScore || phase == GamePhase.RedScore;
        if (!isScorePhase)
            HideScore();
    }

    private static void HideScore()
    {
        try
        {
            if (_hideScore == null) return;
            var ui = GameSingleton<UIManager>.Instance;
            var announcements = ui != null ? ui.GetComponent<UIAnnouncements>() : null;
            if (announcements == null || !announcements.IsInitialized) return;
            _hideScore.Invoke(announcements, null);
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"[AnnouncementHideGuard] HideScore failed: {e.Message}");
        }
    }
}
