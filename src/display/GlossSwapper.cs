using System.Collections.Generic;
using ToasterReskinLoader.core;
using UnityEngine;

using ToasterReskinLoader.swappers;

namespace ToasterReskinLoader.display;

/// <summary>
/// Adjusts material smoothness / roughness on URP Lit and glTF-PBR materials in the scene
/// so the user can tone down or eliminate environment-reflection gloss on sticks, players,
/// and pucks. After recent game updates, surfaces pick up a strong reflection from the ice
/// at grazing angles — this swapper lets the user dial that back.
///
/// Materials are tracked once seen so the slider/toggle UI can re-apply current settings
/// or restore originals without rescanning the whole scene every change.
/// </summary>
public static class GlossSwapper
{
    // Gloss settings live in the QoL profile now (personal/perf).
    private static SettingsConfig Cfg => Settings.Current;

    private class Tracked
    {
        public Material material;
        public ObjectCategory category;
        public float originalSmoothness;
        public float originalRoughness;
        public float originalSpecular;
        public float originalEnvRefl;
        public float originalGlossy;
        public bool hadSpecHighlightsOn;
        public bool hadEnvReflOn;
        public bool hadMetallicGlossMap;
        public bool hadSpecGlossMap;
        public bool hadSmoothnessAlbedoAlpha;

        // B1117: the stick shader's shine is a Clear Coat layer (and metallic), not
        // _Smoothness — so we also scale those down to actually dull sticks/tape/pucks.
        public bool hasMetallic;
        public float originalMetallic;
        public bool hasClearCoat;
        public float originalClearCoatOpacity;
        public bool hasClearCoatSmoothness;
        public float originalClearCoatSmoothness;
    }

    public enum ObjectCategory { Other, Stick, Player, Puck }

    private static readonly Dictionary<EntityId, Tracked> _tracked = new Dictionary<EntityId, Tracked>();
    private static readonly HashSet<EntityId> _trackedRendererIds = new HashSet<EntityId>();
    private static readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();

    // Renderers given a gloss MaterialPropertyBlock, so a runtime disable can clear it.
    private static readonly HashSet<Renderer> _blockRenderers = new HashSet<Renderer>();

    /// <summary>
    /// Scans every active mesh / skinned-mesh renderer in the scene and applies the
    /// configured gloss settings to materials in enabled categories. Already-processed
    /// renderers are skipped so steady-state cost is essentially zero.
    /// </summary>
    public static void Scan()
    {
        if (!ShouldScan()) return;

        var meshes = Object.FindObjectsByType<MeshRenderer>();
        foreach (var r in meshes) ProcessRenderer(r);

        var skinned = Object.FindObjectsByType<SkinnedMeshRenderer>();
        foreach (var r in skinned) ProcessRenderer(r);
    }

    private static bool _scanScheduled;
    private const float ScanDebounceSeconds = 0.15f;

    /// <summary>
    /// Reset on scene change. If the coroutine host (UIManager) is destroyed
    /// mid-wait, ScanAfterDelay never resumes and _scanScheduled would stay
    /// latched, silently dropping all future scan requests.
    /// </summary>
    public static void ResetScanScheduled() => _scanScheduled = false;

    /// <summary>
    /// Coalesces multiple scan requests fired in the same short window into a single
    /// scene-wide scan. Per-player spawn postfixes (PlayerBody.Server_Spawn,
    /// Stick.ApplyCustomizations) burst-fire at round start — calling Scan() directly
    /// each time triggers ~2N FindObjectsOfType passes for N players. Use this from
    /// hot paths; use Scan() directly when the caller is already user-paced.
    /// </summary>
    public static void RequestScan()
    {
        if (!ShouldScan()) return;
        if (_scanScheduled) return;

        var runner = GameSingleton<UIManager>.Instance;
        if (runner == null) { Scan(); return; }

        _scanScheduled = true;
        runner.StartCoroutine(ScanAfterDelay());
    }

    private static System.Collections.IEnumerator ScanAfterDelay()
    {
        yield return new WaitForSeconds(ScanDebounceSeconds);
        _scanScheduled = false;
        // A scan queued just before a runtime disable must not re-gloss the scene.
        if (RuntimeRevert.IsTornDown) yield break;
        Scan();
    }

    /// <summary>
    /// Re-applies current settings to all tracked materials. Use when the user changes
    /// the slider or a category toggle so the visual updates without a full rescan.
    /// </summary>
    public static void ReapplyAll()
    {
        var dead = new List<EntityId>();
        foreach (var kv in _tracked)
            if (kv.Value.material == null) dead.Add(kv.Key);
        foreach (var id in dead) _tracked.Remove(id);

        foreach (var t in _tracked.Values) ApplyOrRestoreMaterial(t);

        // Force a rescan so newly enabled categories pick up renderers we previously skipped
        _trackedRendererIds.Clear();
        Scan();
    }

    /// <summary>
    /// Restores every tracked material to its original gloss settings. Used when the
    /// feature is disabled entirely.
    /// </summary>
    public static void RestoreAll()
    {
        foreach (var t in _tracked.Values) Restore(t);
        _tracked.Clear();
        _trackedRendererIds.Clear();
    }

    private static void ProcessRenderer(Renderer r)
    {
        if (r == null) return;
        EntityId rid = r.GetEntityId();
        if (_trackedRendererIds.Contains(rid)) return;

        var mats = r.sharedMaterials;
        if (mats == null || mats.Length == 0) return;

        ObjectCategory cat = Categorize(r, mats);
        bool glossOn = Cfg?.glossRemoverEnabled ?? false;
        bool enabled = glossOn && CategoryEnabled(cat);

        // Gloss material tweaks only run when the gloss remover is on. Scan() can also be
        // driven by the per-category reflection kill alone (see ShouldScan), in which
        // case we skip material changes and only touch reflection-probe usage below.
        bool anyHandled = false;
        foreach (var mat in mats)
        {
            if (!glossOn) break;
            if (mat == null || mat.shader == null) continue;
            if (!HasGlossControl(mat)) continue;

            EntityId mid = mat.GetEntityId();
            if (!_tracked.TryGetValue(mid, out Tracked t))
            {
                // These are usually shared material assets, so a change outlives the
                // scene; record the full vanilla state for a runtime disable.
                RuntimeRevert.TrackMaterial(mat);
                t = new Tracked
                {
                    material = mat,
                    category = cat,
                    originalSmoothness = mat.HasProperty("_Smoothness") ? mat.GetFloat("_Smoothness") :
                                         mat.HasProperty("_Glossiness") ? mat.GetFloat("_Glossiness") : 0.5f,
                    originalRoughness = mat.HasProperty("roughnessFactor") ? mat.GetFloat("roughnessFactor") : 0.5f,
                    originalSpecular = mat.HasProperty("_SpecularHighlights") ? mat.GetFloat("_SpecularHighlights") : 1f,
                    originalEnvRefl = mat.HasProperty("_EnvironmentReflections") ? mat.GetFloat("_EnvironmentReflections") : 1f,
                    originalGlossy = mat.HasProperty("_GlossyReflections") ? mat.GetFloat("_GlossyReflections") : 1f,
                    hadSpecHighlightsOn = mat.IsKeywordEnabled("_SPECULARHIGHLIGHTS_ON") || !mat.IsKeywordEnabled("_SPECULARHIGHLIGHTS_OFF"),
                    hadEnvReflOn = mat.IsKeywordEnabled("_ENVIRONMENTREFLECTIONS_ON") || !mat.IsKeywordEnabled("_ENVIRONMENTREFLECTIONS_OFF"),
                    hadMetallicGlossMap = mat.IsKeywordEnabled("_METALLICSPECGLOSSMAP") || mat.IsKeywordEnabled("_METALLICGLOSSMAP"),
                    hadSpecGlossMap = mat.IsKeywordEnabled("_SPECGLOSSMAP"),
                    hadSmoothnessAlbedoAlpha = mat.IsKeywordEnabled("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A"),
                    hasMetallic = mat.HasProperty("_Metallic"),
                    originalMetallic = mat.HasProperty("_Metallic") ? mat.GetFloat("_Metallic") : 0f,
                    hasClearCoat = mat.HasProperty("_Clear_Coat_Opacity"),
                    originalClearCoatOpacity = mat.HasProperty("_Clear_Coat_Opacity") ? mat.GetFloat("_Clear_Coat_Opacity") : 0f,
                    hasClearCoatSmoothness = mat.HasProperty("_Clear_Coat_Smoothness"),
                    originalClearCoatSmoothness = mat.HasProperty("_Clear_Coat_Smoothness") ? mat.GetFloat("_Clear_Coat_Smoothness") : 0f,
                };
                _tracked[mid] = t;
            }
            ApplyOrRestoreMaterial(t);
            anyHandled = true;
        }

        if (enabled && anyHandled)
        {
            WritePropertyBlock(r);
            _blockRenderers.Add(r);
        }

        // Reflection-probe usage for the per-category kill. Scoped to reflectable
        // categories (stick/player/puck) so we don't track every rink renderer, and so
        // toggling a category back on restores its original usage on the next scan.
        if (cat != ObjectCategory.Other) ApplyProbeUsage(r, cat);

        _trackedRendererIds.Add(rid);
    }

    // ── Global environment reflections ───────────────────────────────────
    // The rink cubemap that mirrors onto glossy surfaces (puck, stick, helmet) is the
    // contribution of the scene's ReflectionProbe(s). On URP Lit in a built game the
    // per-material _ENVIRONMENTREFLECTIONS_OFF keyword is stripped, and the global
    // RenderSettings.reflectionIntensity only scales the skybox ambient — neither
    // touches a placed probe. Scaling each ReflectionProbe.intensity directly is the
    // reliable lever: at 0 the probe contributes nothing (matte), so surfaces keep their
    // direct light highlights but drop the pasted-on rink reflection. Scene-wide, opt-in.
    //
    // Probes are recreated per scene, so Apply() must be re-called from the scene-loaded
    // hook (see SwapperManager). Slider acts as a multiplier of each probe's original
    // intensity so relative probe balance is preserved.

    private class ReflProbeState { public ReflectionProbe probe; public float origIntensity; }
    private static readonly Dictionary<EntityId, ReflProbeState> _probes = new Dictionary<EntityId, ReflProbeState>();

    public static void ApplyReflectionIntensity()
    {
        var cfg = Cfg;
        if (cfg == null) return;

        var probes = Object.FindObjectsByType<ReflectionProbe>();
        float mul = cfg.reflectionReduceEnabled ? Mathf.Clamp01(cfg.reflectionIntensity) : 1f;

        foreach (var p in probes)
        {
            if (p == null) continue;
            EntityId id = p.GetEntityId();
            if (!_probes.TryGetValue(id, out var st))
            {
                st = new ReflProbeState { probe = p, origIntensity = p.intensity };
                _probes[id] = st;
            }
            p.intensity = st.origIntensity * mul;
        }
    }

    // ── Per-category reflection removal ───────────────────────────────────
    // Finer-grained alternative to the global slider: strip the rink reflection from
    // only chosen categories. Two parts working together:
    //   1. Renderers in a killed category get reflectionProbeUsage = Off, so they stop
    //      sampling the rink probe. On their own they'd then fall back to the scene's
    //      default reflection (the blue sky) — hence...
    //   2. ...the scene default reflection is swapped for a 1x1 black cubemap while any
    //      category is killed, so the fallback is nothing. Probe-covered renderers in
    //      non-killed categories still use the real probe and are unaffected.
    // The black default only touches renderers that AREN'T using a probe, so it's mostly
    // scoped to the categories we turned off — with the caveat that any other
    // probe-less surface in the scene loses its reflection too.

    private static bool ReflKillForCategory(ObjectCategory cat)
    {
        var p = Cfg;
        if (p == null) return false;
        switch (cat)
        {
            case ObjectCategory.Stick: return p.reflKillSticks;
            case ObjectCategory.Player: return p.reflKillPlayers;
            case ObjectCategory.Puck: return p.reflKillPucks;
            default: return false;
        }
    }

    private static bool AnyReflKill()
    {
        var p = Cfg;
        return p != null && (p.reflKillSticks || p.reflKillPlayers || p.reflKillPucks);
    }

    private static bool ShouldScan()
        => (Cfg?.glossRemoverEnabled ?? false) || AnyReflKill();

    private class ProbeUsageState { public Renderer renderer; public UnityEngine.Rendering.ReflectionProbeUsage usage; }
    private static readonly Dictionary<EntityId, ProbeUsageState> _probeUsage = new Dictionary<EntityId, ProbeUsageState>();

    private static void ApplyProbeUsage(Renderer r, ObjectCategory cat)
    {
        EntityId rid = r.GetEntityId();
        if (!_probeUsage.TryGetValue(rid, out var st))
        {
            st = new ProbeUsageState { renderer = r, usage = r.reflectionProbeUsage };
            _probeUsage[rid] = st;
        }
        var target = ReflKillForCategory(cat)
            ? UnityEngine.Rendering.ReflectionProbeUsage.Off
            : st.usage;
        if (r.reflectionProbeUsage != target)
        {
            ToasterReskinLoader.Plugin.LogDebug(
                $"[GlossProbe] {cat} '{r.gameObject.name}' {r.reflectionProbeUsage} -> {target} (orig={st.usage})");
            r.reflectionProbeUsage = target;
        }
    }

    private static void RestoreAllProbeUsage()
    {
        foreach (var st in _probeUsage.Values)
            if (st.renderer != null) st.renderer.reflectionProbeUsage = st.usage;
        _probeUsage.Clear();
    }

    // Black cubemap swapped in as the scene default reflection while any category is
    // killed, so probe-off renderers reflect nothing instead of the sky.
    private static Cubemap _blackCube;
    private static bool _defaultReflCaptured;
    private static UnityEngine.Rendering.DefaultReflectionMode _origReflMode;
    private static Texture _origCustomRefl;

    private static Cubemap BlackCube()
    {
        if (_blackCube == null)
        {
            _blackCube = new Cubemap(1, TextureFormat.RGB24, false);
            for (int face = 0; face < 6; face++)
                _blackCube.SetPixel((CubemapFace)face, 0, 0, Color.black);
            _blackCube.Apply();
        }
        return _blackCube;
    }

    /// <summary>
    /// Swaps the scene's default reflection for a black cubemap while any per-category
    /// reflection kill is active (restoring the game's original otherwise). Call from the
    /// same places as ApplyReflectionIntensity — these settings reset per scene load.
    /// </summary>
    public static void ApplyReflectionKill()
    {
        if (AnyReflKill())
        {
            if (!_defaultReflCaptured)
            {
                _origReflMode = RenderSettings.defaultReflectionMode;
                _origCustomRefl = RenderSettings.customReflectionTexture;
                _defaultReflCaptured = true;
            }
            RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = BlackCube();
            // Changes to the default reflection don't take effect until the environment
            // is rebuilt — without this the swap (and the restore below) silently no-ops.
            DynamicGI.UpdateEnvironment();
        }
        else if (_defaultReflCaptured)
        {
            RenderSettings.defaultReflectionMode = _origReflMode;
            RenderSettings.customReflectionTexture = _origCustomRefl;
            _defaultReflCaptured = false;
            DynamicGI.UpdateEnvironment();
        }
    }

    /// <summary>
    /// Re-applies per-category reflection kill after a settings change: swaps the black
    /// default reflection in/out, then re-scans to update each renderer's probe usage.
    /// When nothing is left to scan (no gloss, no kill), restores probe usage directly.
    /// </summary>
    public static void OnReflKillChanged()
    {
        ApplyReflectionKill();
        _trackedRendererIds.Clear();
        bool scanned = ShouldScan();
        int trackedProbes = _probeUsage.Count;
        if (scanned) Scan();
        else RestoreAllProbeUsage();
        ToasterReskinLoader.Plugin.Log(
            $"[GlossReflKill] anyKill={AnyReflKill()} scanned={scanned} probeRenderersBefore={trackedProbes}");
    }

    /// <summary>
    /// Clears per-scene reflection tracking. Probes, renderers, and the RenderSettings
    /// default reflection all reset on scene load, so the captured originals are stale
    /// and must be re-captured against the new scene.
    /// </summary>
    public static void ResetReflectionTracking()
    {
        _probes.Clear();
        _probeUsage.Clear();
        _defaultReflCaptured = false;
        _blockRenderers.RemoveWhere(r => r == null);
    }

    /// <summary>
    /// Runtime disable: restores every material, probe intensity, per-renderer probe
    /// usage and the scene default reflection TRL changed, clears the gloss property
    /// blocks and frees the black cubemap. Stops any pending debounced scan. Idempotent.
    /// </summary>
    public static void Teardown()
    {
        _scanScheduled = false;

        try { RestoreAll(); }
        catch (System.Exception e) { ToasterReskinLoader.Plugin.LogError($"[Gloss] Material restore failed: {e.Message}"); }

        // Gloss only writes the renderer-wide block (never the indexed ones the game's
        // jersey texturer uses), and the game puts nothing else there on these
        // player/stick/puck renderers, so clearing it returns them to vanilla.
        foreach (var r in _blockRenderers)
        {
            try { if (r != null) r.SetPropertyBlock(null); }
            catch (System.Exception e) { ToasterReskinLoader.Plugin.LogError($"[Gloss] Property block clear failed: {e.Message}"); }
        }
        _blockRenderers.Clear();

        foreach (var st in _probes.Values)
        {
            try { if (st.probe != null) st.probe.intensity = st.origIntensity; }
            catch (System.Exception e) { ToasterReskinLoader.Plugin.LogError($"[Gloss] Probe restore failed: {e.Message}"); }
        }
        _probes.Clear();

        try { RestoreAllProbeUsage(); }
        catch (System.Exception e) { ToasterReskinLoader.Plugin.LogError($"[Gloss] Probe usage restore failed: {e.Message}"); }

        try
        {
            if (_defaultReflCaptured)
            {
                RenderSettings.defaultReflectionMode = _origReflMode;
                RenderSettings.customReflectionTexture = _origCustomRefl;
                _defaultReflCaptured = false;
                DynamicGI.UpdateEnvironment();
            }
        }
        catch (System.Exception e) { ToasterReskinLoader.Plugin.LogError($"[Gloss] Default reflection restore failed: {e.Message}"); }

        if (_blackCube != null)
        {
            Object.Destroy(_blackCube);
            _blackCube = null;
        }
        _origCustomRefl = null;
    }

    private static void WritePropertyBlock(Renderer r)
    {
        float s = Mathf.Clamp01(Cfg?.glossSmoothness ?? 0.5f);
        r.GetPropertyBlock(_block);
        _block.SetFloat("_Smoothness", s);
        _block.SetFloat("_Glossiness", s);
        _block.SetFloat("roughnessFactor", 1f - s);
        _block.SetFloat("_SpecularHighlights", s <= 0.01f ? 0f : 1f);
        _block.SetFloat("_EnvironmentReflections", s <= 0.01f ? 0f : 1f);
        r.SetPropertyBlock(_block);
    }

    private static bool HasGlossControl(Material mat)
    {
        return mat.HasProperty("_Smoothness")
            || mat.HasProperty("_Glossiness")
            || mat.HasProperty("roughnessFactor")
            || mat.HasProperty("_Metallic")
            || mat.HasProperty("_Clear_Coat_Opacity");
    }

    private static bool ContainsCI(string s, string needle) =>
        s.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0;

    private static ObjectCategory Categorize(Renderer r, Material[] mats)
    {
        // Walk up to 8 parents; most categorization wins are within 2–3 levels.
        Transform t = r.transform;
        for (int d = 0; d < 8 && t != null; d++, t = t.parent)
        {
            var n = t.gameObject != null ? t.gameObject.name : null;
            if (string.IsNullOrEmpty(n)) continue;

            if (ContainsCI(n, "stick") || ContainsCI(n, "blade")) return ObjectCategory.Stick;
            if (n.Equals("puck", System.StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("puck_", System.StringComparison.OrdinalIgnoreCase) ||
                n.EndsWith("_puck", System.StringComparison.OrdinalIgnoreCase) ||
                ContainsCI(n, "puckmesh") || ContainsCI(n, "puck ("))
                return ObjectCategory.Puck;
            if (ContainsCI(n, "body") || ContainsCI(n, "head") || ContainsCI(n, "hair") ||
                ContainsCI(n, "jersey") || ContainsCI(n, "helmet") || ContainsCI(n, "pant") ||
                ContainsCI(n, "skate") || ContainsCI(n, "glove") || ContainsCI(n, "legpad") ||
                ContainsCI(n, "mustache") || ContainsCI(n, "beard") || ContainsCI(n, "face") ||
                ContainsCI(n, "visor") || ContainsCI(n, "chestpad") || ContainsCI(n, "shoulder") ||
                ContainsCI(n, "strap") || ContainsCI(n, "torso") || ContainsCI(n, "groin"))
                return ObjectCategory.Player;
        }

        // Fallback to material name (cheap, only first material)
        if (mats.Length > 0 && mats[0] != null && !string.IsNullOrEmpty(mats[0].name))
        {
            var n = mats[0].name;
            if (ContainsCI(n, "stick") || ContainsCI(n, "blade")) return ObjectCategory.Stick;
            if (ContainsCI(n, "puck")) return ObjectCategory.Puck;
            if (ContainsCI(n, "helmet") || ContainsCI(n, "jersey") || ContainsCI(n, "body") || ContainsCI(n, "pad"))
                return ObjectCategory.Player;
        }

        return ObjectCategory.Other;
    }

    private static bool CategoryEnabled(ObjectCategory cat)
    {
        var p = Cfg;
        if (p == null) return false;
        switch (cat)
        {
            case ObjectCategory.Stick: return p.glossAffectSticks;
            case ObjectCategory.Player: return p.glossAffectPlayers;
            case ObjectCategory.Puck: return p.glossAffectPucks;
            default: return false;
        }
    }

    private static void ApplyOrRestoreMaterial(Tracked t)
    {
        if (t.material == null) return;
        if (CategoryEnabled(t.category)) ApplyGloss(t);
        else Restore(t);
    }

    private static void ApplyGloss(Tracked t)
    {
        var mat = t.material;
        float s = Mathf.Clamp01(Cfg?.glossSmoothness ?? 0.5f);
        float roughness = 1f - s;

        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", s);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", s);
        if (mat.HasProperty("roughnessFactor")) mat.SetFloat("roughnessFactor", roughness);

        // Scale metallic + clear coat toward matte as the slider drops. The stick
        // shader's shine is the Clear Coat layer, and metallic drives reflections on
        // tape/pucks — _Smoothness alone touches neither. At s=1 (original) these are
        // unchanged; at s=0 they go fully matte.
        if (t.hasMetallic) mat.SetFloat("_Metallic", t.originalMetallic * s);
        if (t.hasClearCoat) mat.SetFloat("_Clear_Coat_Opacity", t.originalClearCoatOpacity * s);
        if (t.hasClearCoatSmoothness) mat.SetFloat("_Clear_Coat_Smoothness", s);

        // URP ignores _Smoothness when a gloss-map texture is bound — disable those
        // keywords so the shader falls back to the float value we set.
        mat.DisableKeyword("_METALLICSPECGLOSSMAP");
        mat.DisableKeyword("_SPECGLOSSMAP");
        mat.DisableKeyword("_METALLICGLOSSMAP");
        mat.DisableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");

        bool off = s <= 0.01f;
        if (off)
        {
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            mat.DisableKeyword("_SPECULARHIGHLIGHTS_ON");
            mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            mat.DisableKeyword("_ENVIRONMENTREFLECTIONS_ON");
            if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
            if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 0f);
            if (mat.HasProperty("_GlossyReflections")) mat.SetFloat("_GlossyReflections", 0f);
        }
        else
        {
            mat.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_ON");
            mat.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_ON");
            if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 1f);
            if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", 1f);
            if (mat.HasProperty("_GlossyReflections")) mat.SetFloat("_GlossyReflections", 1f);
        }
    }

    private static void Restore(Tracked t)
    {
        var mat = t.material;
        if (mat == null) return;

        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", t.originalSmoothness);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", t.originalSmoothness);
        if (mat.HasProperty("roughnessFactor")) mat.SetFloat("roughnessFactor", t.originalRoughness);
        if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", t.originalSpecular);
        if (mat.HasProperty("_EnvironmentReflections")) mat.SetFloat("_EnvironmentReflections", t.originalEnvRefl);
        if (mat.HasProperty("_GlossyReflections")) mat.SetFloat("_GlossyReflections", t.originalGlossy);
        if (t.hasMetallic) mat.SetFloat("_Metallic", t.originalMetallic);
        if (t.hasClearCoat) mat.SetFloat("_Clear_Coat_Opacity", t.originalClearCoatOpacity);
        if (t.hasClearCoatSmoothness) mat.SetFloat("_Clear_Coat_Smoothness", t.originalClearCoatSmoothness);

        if (t.hadSpecHighlightsOn) { mat.EnableKeyword("_SPECULARHIGHLIGHTS_ON"); mat.DisableKeyword("_SPECULARHIGHLIGHTS_OFF"); }
        else { mat.DisableKeyword("_SPECULARHIGHLIGHTS_ON"); mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); }

        if (t.hadEnvReflOn) { mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_ON"); mat.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF"); }
        else { mat.DisableKeyword("_ENVIRONMENTREFLECTIONS_ON"); mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF"); }

        if (t.hadMetallicGlossMap) { mat.EnableKeyword("_METALLICSPECGLOSSMAP"); mat.EnableKeyword("_METALLICGLOSSMAP"); }
        if (t.hadSpecGlossMap) mat.EnableKeyword("_SPECGLOSSMAP");
        if (t.hadSmoothnessAlbedoAlpha) mat.EnableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
    }
}
