// Tiny per-frame tick host — the only piece of the old SettingsRunner that
// genuinely needs a MonoBehaviour: ScoreboardPolish clock interpolation. Also
// owns the DontDestroyOnLoad GameObject that hosts DevConsole /
// PositionSelectFreeLook.
//
// Config moved to the static Settings holder; feature init/teardown moved to
// Plugin.OnEnable/OnDisable; SendChatMessage moved to DevConsole.

using System;
using UnityEngine;
using ToasterReskinLoader.hud;         // ScoreboardPolish
using ToasterReskinLoader.diagnostics; // DevConsole
using ToasterReskinLoader.input;       // PositionSelectFreeLook

namespace ToasterReskinLoader.core;

public sealed class TickDriver : MonoBehaviour
{
    private static TickDriver _instance;

    /// <summary>
    /// The DontDestroyOnLoad host, for callers that need to run a coroutine across a
    /// scene change. UIManager is not safe for that — it can be destroyed mid-wait,
    /// stranding the coroutine (see GlossSwapper.ResetScanScheduled). Null before
    /// Bootstrap; callers must handle that and fall back to running synchronously.
    /// </summary>
    public static MonoBehaviour Runner => _instance;

    public static void Bootstrap()
    {
        if (_instance != null) return;
        var go = new GameObject("ToasterPlayerQoL");
        UnityEngine.Object.DontDestroyOnLoad(go);
        _instance = go.AddComponent<TickDriver>();
        try { DevConsole.AttachTo(go); } catch (Exception e) { Debug.LogError("[QoL] DevConsole attach failed: " + e); }
        try { PositionSelectFreeLook.AttachTo(go); } catch (Exception e) { Debug.LogError("[QoL] PositionSelectFreeLook attach failed: " + e); }
        try { FreeCamera.AttachTo(go); } catch (Exception e) { Debug.LogError("[QoL] FreeCamera attach failed: " + e); }
    }

    public static void Teardown()
    {
        if (_instance == null) return;
        try { UnityEngine.Object.Destroy(_instance.gameObject); } catch { }
        _instance = null;
    }

    private void Update()
    {
        // ScoreboardPolish runs every frame regardless of menu state so the
        // period clock keeps interpolating milliseconds during play.
        try { ScoreboardPolish.Tick(); } catch { }

        // Drive the key-rebind capture (settings UI) when armed.
        try { KeyRebinder.Tick(); } catch { }

        try { ToasterReskinLoader.TeamLooks.Tick(); } catch { }
    }
}
