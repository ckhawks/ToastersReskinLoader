using ToasterReskinLoader.core;

namespace ToasterReskinLoader.social.probe;

/// Probe ping panel feature toggle. Enables a right-side panel on the Play
/// menu that lists matchmaking probes with RTT measurements and a slider
/// mirroring the user's Max Matchmaking Ping setting.
///
/// Successor to BeaconPing (Edgegap Beacons -> Probes migration).
public static class ProbePing
{
    public static bool IsEnabled { get; private set; }

    public static void Enable()
    {
        if (IsEnabled) return;
        ProbeCache.Initialize();
        ProbePanelController.Initialize();
        IsEnabled = true;
        Plugin.Log("ProbePing enabled.");
    }

    // Also the Plugin.OnDisable teardown entry point. A sweep already in
    // flight finishes on its own (the game's 5s probe deadline), but its
    // results no longer reach anything: the panel unsubscribed from
    // ProbePinger in Destroy. Order relative to harmony.UnpatchSelf does not
    // matter (no patches). Idempotent.
    public static void Disable()
    {
        if (!IsEnabled) return;
        try { ProbePanelController.Shutdown(); }
        catch (System.Exception e) { Plugin.LogError($"ProbePing panel shutdown failed: {e.Message}"); }
        try { ProbeCache.Shutdown(); }
        catch (System.Exception e) { Plugin.LogError($"ProbePing cache shutdown failed: {e.Message}"); }
        IsEnabled = false;
        Plugin.Log("ProbePing disabled.");
    }
}
