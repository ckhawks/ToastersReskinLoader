using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.social.probe;

/// Fetches the matchmaking probe list on demand via the game's
/// PlayerGetProbesRequest backend query (b1494: typed requests through
/// BackendTransportManager, answered as PlayerGetProbesResponded) and persists it
/// to disk so the panel can render on a cold start. Responses to the game's own
/// probe requests are captured too.
///
/// Successor to BeaconCache: the game migrated Edgegap Beacons -> Probes, so the
/// old passive "playerBeaconRttRequest" capture is replaced by an active request.
public static class ProbeCache
{
    private static readonly string CacheDir = Path.Combine(
        PathManager.GameRootFolder, "reskinprofiles");
    private static readonly string CachePath = Path.Combine(CacheDir, "probes.json");

    private static Probe[] _probes = Array.Empty<Probe>();
    private static readonly object _lock = new object();

    public static event Action OnProbesUpdated;

    public static Probe[] GetProbes()
    {
        lock (_lock) return (Probe[])_probes.Clone();
    }

    public static bool HasProbes
    {
        get { lock (_lock) return _probes.Length > 0; }
    }

    public static void Initialize()
    {
        TryLoadFromDisk();
        EventManager.Subscribe<PlayerGetProbesResponded>(OnPlayerGetProbesResponded);
        Plugin.Log($"ProbeCache initialized (cached {_probes.Length} probe(s))");
    }

    // Unsubscribes and drops the in-memory probe list. probes.json is kept on
    // disk; Initialize reloads it.
    public static void Shutdown()
    {
        try { EventManager.Unsubscribe<PlayerGetProbesResponded>(OnPlayerGetProbesResponded); }
        catch (Exception e) { Plugin.LogError($"ProbeCache unsubscribe failed: {e.Message}"); }
        lock (_lock) _probes = Array.Empty<Probe>();
    }

    /// Ask the backend for the current probe catalog. The response arrives on
    /// OnPlayerGetProbesResponded, which caches it and raises OnProbesUpdated.
    /// It is a query: sent before the player is authenticated it is held and
    /// sent after authentication instead of dropped.
    public static void RequestProbes()
    {
        try
        {
            BackendTransportManager.Send(new PlayerGetProbesRequest());
        }
        catch (Exception e)
        {
            Plugin.LogError($"ProbeCache failed to send PlayerGetProbesRequest: {e.Message}");
        }
    }

    // Raised on the main thread by BackendTransportManager.
    private static void OnPlayerGetProbesResponded(PlayerGetProbesResponded message)
    {
        try
        {
            var response = message.Response;
            if (response == null || !response.success) return;
            var probes = response.data?.probes;
            if (probes == null || probes.Length == 0) return;

            lock (_lock) _probes = probes;
            Plugin.LogDebug($"Captured {probes.Length} probe(s) from PlayerGetProbesResponded");

            TrySaveToDisk(probes);
            OnProbesUpdated?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.LogError($"ProbeCache failed to read PlayerGetProbesResponded: {e.Message}");
        }
    }

    private static void TryLoadFromDisk()
    {
        try
        {
            if (!File.Exists(CachePath)) return;
            var json = File.ReadAllText(CachePath);
            var probes = JsonSerializer.Deserialize<Probe[]>(json);
            if (probes != null) _probes = probes;
        }
        catch (Exception e)
        {
            Plugin.LogError($"ProbeCache load failed: {e.Message}");
        }
    }

    private static void TrySaveToDisk(Probe[] probes)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var json = JsonSerializer.Serialize(probes);
            File.WriteAllText(CachePath, json);
        }
        catch (Exception e)
        {
            Plugin.LogError($"ProbeCache save failed: {e.Message}");
        }
    }
}
