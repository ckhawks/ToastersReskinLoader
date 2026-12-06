using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.social.probe;

/// Runs a probe RTT sweep through the game's own probe measurement
/// (global::ProbePinger.MeasureAsync, b1494): TCP connect to probe.host:probe.port,
/// send "ping", keep the best round trip, 32 probes in flight, 5s overall
/// deadline. Measuring with the game's code keeps our numbers identical to what
/// matchmaking reports to the backend. Per-probe results arrive via OnResult on
/// a background thread; the UI marshals to the main thread.
///
/// Successor to BeaconPinger (Edgegap Beacons -> Probes migration).
public static class ProbePinger
{
    public const int RefreshCooldownMs = 5000;

    public class PingResult
    {
        public string ProbeId;
        public int? RttMs;     // null = failure / timeout
    }

    public static event Action<PingResult> OnResult;
    public static event Action OnSweepComplete;

    private static int _sweepInFlight = 0;
    private static DateTime _lastSweepUtc = DateTime.MinValue;

    public static bool IsSweeping => _sweepInFlight != 0;

    public static TimeSpan TimeUntilNextAllowedSweep()
    {
        var elapsed = DateTime.UtcNow - _lastSweepUtc;
        var cd = TimeSpan.FromMilliseconds(RefreshCooldownMs);
        return elapsed >= cd ? TimeSpan.Zero : cd - elapsed;
    }

    /// Kick off a one-shot sweep across the provided probes. No-op if a sweep
    /// is already running or we're still in cooldown.
    public static bool TryStartSweep(IReadOnlyList<Probe> probes)
    {
        if (Interlocked.CompareExchange(ref _sweepInFlight, 1, 0) != 0) return false;
        if (TimeUntilNextAllowedSweep() > TimeSpan.Zero)
        {
            Interlocked.Exchange(ref _sweepInFlight, 0);
            return false;
        }
        _lastSweepUtc = DateTime.UtcNow;

        Task.Run(() => SweepCoreAsync(probes));
        return true;
    }

    private static async Task SweepCoreAsync(IReadOnlyList<Probe> probes)
    {
        try
        {
            var valid = new List<Probe>(probes.Count);
            foreach (var p in probes)
                if (p != null) valid.Add(p);

            // MeasureAsync reports each probe once, with its best round trip or
            // null when it never answered before the deadline. Probes still
            // unanswered at the deadline are not reported at all, so the panel
            // keeps showing them as in flight until OnSweepComplete.
            await global::ProbePinger.MeasureAsync(valid, (probe, rtt) =>
            {
                try { OnResult?.Invoke(new PingResult { ProbeId = probe.id, RttMs = rtt }); }
                catch (Exception e) { Plugin.LogError($"OnResult handler threw: {e.Message}"); }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"Probe sweep failed: {e.Message}");
        }
        finally
        {
            try { OnSweepComplete?.Invoke(); }
            catch (Exception e) { Plugin.LogError($"OnSweepComplete handler threw: {e.Message}"); }
            Interlocked.Exchange(ref _sweepInFlight, 0);
        }
    }
}
