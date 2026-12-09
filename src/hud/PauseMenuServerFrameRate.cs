// Pause menu "Tick Rate" shows the server's frame rate — always on.
//
// b1572 UIPauseMenu.RefreshButtons calls SetTickRate(1 / Time.fixedDeltaTime),
// which is the client's own physics step and reads 100 Hz on every server.
// The real number is the server's tickRate from server_config.json, which
// already replicates to clients as GlobalStateManager.Server.FrameRate.
// Backport of upstream PUCK-457 (SIA-NS7/puck#178): relabel to "Server Frame
// Rate" and show that value. If FrameRate is 0 (not yet replicated), vanilla runs.

using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.hud;

internal static class PauseMenuServerFrameRate
{
    private static readonly FieldInfo TickRateLabelField =
        AccessTools.Field(typeof(UIPauseMenu), "tickRateLabel");

    [HarmonyPatch(typeof(UIPauseMenu), "SetTickRate")]
    private static class Patch_SetTickRate
    {
        private static bool Prefix(UIPauseMenu __instance)
        {
            try
            {
                int frameRate = GlobalStateManager.Server.FrameRate;
                if (frameRate <= 0) return true;

                var label = TickRateLabelField?.GetValue(__instance) as Label;
                if (label == null) return true;

                label.text = $"Server Frame Rate: {frameRate} Hz";
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogWarning("[QoL] PauseMenuServerFrameRate failed: " + e.Message);
                return true;
            }
        }
    }
}
