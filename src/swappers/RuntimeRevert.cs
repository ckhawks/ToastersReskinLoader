using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ToasterReskinLoader.swappers;

/// <summary>
/// Records the pre-TRL state of game objects that the swappers change in place, so it
/// can all be put back when the mod is disabled from the Mods menu without a restart.
///
/// Callers record an object immediately before their first write to it. The first
/// record for an object wins, so the ledger always holds the vanilla value even when
/// the swapper later writes to the same object many times.
///
/// Materials are snapshotted whole (shader, every property, keywords, render queue) and
/// restored in place, so any game code holding a reference to the material instance
/// keeps working. Objects destroyed in the meantime (scene changes, despawns) are
/// skipped and their snapshots freed.
/// </summary>
public static class RuntimeRevert
{
    /// <summary>
    /// True from a teardown until the next <see cref="SwapperManager.Setup"/>. Deferred
    /// work that was queued before the disable (scheduled UI styling, coroutines) checks
    /// it so it doesn't re-apply TRL visuals after they were reverted.
    /// </summary>
    public static bool IsTornDown { get; private set; }

    internal static void MarkTornDown() => IsTornDown = true;
    internal static void MarkActive() => IsTornDown = false;

    // Unity objects override Equals/GetHashCode; key on the managed reference instead
    // so a destroyed object can still be found and removed.
    private sealed class RefComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly RefComparer<T> Instance = new RefComparer<T>();
        public bool Equals(T a, T b) => ReferenceEquals(a, b);
        public int GetHashCode(T o) => RuntimeHelpers.GetHashCode(o);
    }

    private sealed class MaterialState
    {
        public Shader Shader;
        public Material Snapshot;
        public string RenderType;
    }

    private static readonly Dictionary<Material, MaterialState> Materials =
        new Dictionary<Material, MaterialState>(RefComparer<Material>.Instance);
    private static readonly Dictionary<Renderer, bool> RendererEnabled =
        new Dictionary<Renderer, bool>(RefComparer<Renderer>.Instance);
    private static readonly Dictionary<Behaviour, bool> BehaviourEnabled =
        new Dictionary<Behaviour, bool>(RefComparer<Behaviour>.Instance);
    private static readonly Dictionary<Transform, Vector3> LocalScales =
        new Dictionary<Transform, Vector3>(RefComparer<Transform>.Instance);

    // Snapshots of materials destroyed by a scene change would otherwise pile up for
    // the whole session, so dead entries are swept every so often.
    private const int PruneInterval = 256;
    private static int _addsSincePrune;

    /// <summary>Records a material's full state before TRL first modifies it.</summary>
    public static void TrackMaterial(Material material)
    {
        if (material == null) return;
        if (Materials.ContainsKey(material)) return;

        try
        {
            var snapshot = new Material(material)
            {
                name = material.name + " (TRL snapshot)",
                hideFlags = HideFlags.HideAndDontSave,
            };
            Materials[material] = new MaterialState
            {
                Shader = material.shader,
                Snapshot = snapshot,
                RenderType = material.GetTag("RenderType", false, string.Empty),
            };
            CountAdd();
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"[Revert] Could not snapshot material '{material.name}': {e.Message}");
        }
    }

    /// <summary>Records a renderer's enabled flag before TRL first toggles it.</summary>
    public static void TrackRendererEnabled(Renderer renderer)
    {
        if (renderer == null) return;
        if (RendererEnabled.ContainsKey(renderer)) return;
        RendererEnabled[renderer] = renderer.enabled;
        CountAdd();
    }

    /// <summary>Records a component's enabled flag (lights etc.) before TRL first toggles it.</summary>
    public static void TrackBehaviourEnabled(Behaviour behaviour)
    {
        if (behaviour == null) return;
        if (BehaviourEnabled.ContainsKey(behaviour)) return;
        BehaviourEnabled[behaviour] = behaviour.enabled;
        CountAdd();
    }

    /// <summary>Records a transform's local scale before TRL first changes it.</summary>
    public static void TrackLocalScale(Transform transform)
    {
        if (transform == null) return;
        if (LocalScales.ContainsKey(transform)) return;
        LocalScales[transform] = transform.localScale;
        CountAdd();
    }

    private static void CountAdd()
    {
        if (++_addsSincePrune < PruneInterval) return;
        _addsSincePrune = 0;
        PruneDestroyed();
    }

    /// <summary>Drops entries whose object no longer exists. Cheap; safe to call on scene load.</summary>
    public static void PruneDestroyed()
    {
        try
        {
            var deadMaterials = new List<Material>();
            foreach (var kv in Materials)
                if (kv.Key == null) deadMaterials.Add(kv.Key);
            foreach (var m in deadMaterials)
            {
                DestroySnapshot(Materials[m]);
                Materials.Remove(m);
            }

            RemoveDead(RendererEnabled);
            RemoveDead(BehaviourEnabled);
            RemoveDead(LocalScales);
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"[Revert] Prune failed: {e.Message}");
        }
    }

    private static void RemoveDead<TKey, TValue>(Dictionary<TKey, TValue> map) where TKey : Object
    {
        List<TKey> dead = null;
        foreach (var kv in map)
            if (kv.Key == null) (dead ??= new List<TKey>()).Add(kv.Key);
        if (dead == null) return;
        foreach (var k in dead) map.Remove(k);
    }

    private static void DestroySnapshot(MaterialState state)
    {
        if (state?.Snapshot != null)
            Object.Destroy(state.Snapshot);
    }

    /// <summary>
    /// Puts every recorded object back to its vanilla state and clears the ledger.
    /// Each entry is isolated, so one failure doesn't stop the rest. Idempotent.
    /// </summary>
    public static void RevertAll()
    {
        int materials = 0;
        foreach (var kv in Materials)
        {
            Material material = kv.Key;
            MaterialState state = kv.Value;
            try
            {
                if (material != null && state.Snapshot != null)
                {
                    if (state.Shader != null && material.shader != state.Shader)
                        material.shader = state.Shader;
                    // Copies property values, keywords and render queue.
                    material.CopyPropertiesFromMaterial(state.Snapshot);
                    material.SetOverrideTag("RenderType", state.RenderType ?? string.Empty);
                    materials++;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError($"[Revert] Material restore failed: {e.Message}");
            }
            finally
            {
                try { DestroySnapshot(state); } catch { }
            }
        }
        Materials.Clear();

        foreach (var kv in RendererEnabled)
        {
            try { if (kv.Key != null) kv.Key.enabled = kv.Value; }
            catch (Exception e) { Plugin.LogError($"[Revert] Renderer restore failed: {e.Message}"); }
        }
        RendererEnabled.Clear();

        foreach (var kv in BehaviourEnabled)
        {
            try { if (kv.Key != null) kv.Key.enabled = kv.Value; }
            catch (Exception e) { Plugin.LogError($"[Revert] Component restore failed: {e.Message}"); }
        }
        BehaviourEnabled.Clear();

        foreach (var kv in LocalScales)
        {
            try { if (kv.Key != null) kv.Key.localScale = kv.Value; }
            catch (Exception e) { Plugin.LogError($"[Revert] Scale restore failed: {e.Message}"); }
        }
        LocalScales.Clear();

        _addsSincePrune = 0;
        Plugin.Log($"[Revert] Restored {materials} material(s) to vanilla.");
    }
}
