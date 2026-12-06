// Minimap for spectators AND during replay phase.
//
// b1235: vanilla `UIManagerController.Event_Everyone_OnPlayerGameStateChanged`
// only called `Minimap.Show()` when the local player entered `PlayerPhase.Play`,
// so spectators and players watching the goal replay never got the minimap. A
// postfix re-showed it for those phases.
//
// b1494: UIMinimap is declarative and its ShouldBeVisible already accepts
// Play, Replay and Spectate. The `enableSpectatorMinimap` toggle (default on)
// is kept by postfixing that getter: when the toggle is off, the minimap is
// hidden again for spectators and during replays (the old vanilla behaviour).

using System;
using HarmonyLib;
using UnityEngine;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

[HarmonyPatch(typeof(UIMinimap), "ShouldBeVisible", MethodType.Getter)]
internal static class SpectatorMinimap_Postfix
{
    private static void Postfix(ref bool __result)
    {
        if (!__result) return;
        if (Settings.Current?.enableSpectatorMinimap ?? true) return;
        try
        {
            Player player = PlayerRegistry.LocalPlayer;
            if (player == null) return;
            PlayerGameState state = player.GameState;

            bool spectating = state.Team == PlayerTeam.Spectator
                           || state.Phase == PlayerPhase.Spectate
                           || state.Phase == PlayerPhase.Replay;
            if (spectating) __result = false;
        }
        catch (Exception e) { Debug.LogWarning("[QoL] spectator-minimap visibility failed: " + e.Message); }
    }
}
