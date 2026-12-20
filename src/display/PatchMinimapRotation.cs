// PatchMinimapRotation.cs
//
// Optional minimap rotation modes:
//   "off"           — vanilla, no rotation
//   "rotate90"      — fixed 90° turn (useful when most action is along the X axis)
//   "followPlayer"  — the map pans so the local player sits at the centre of the minimap
//                     window and yaws so the player's facing is "up"
//
// rotate90 turns the whole widget by rotating the `minimap` element (vanilla never
// touches its rotate, so there's no conflict). followPlayer instead transforms the
// inner map layers (background + content) so the widget stays where the player's
// minimap-position settings put it — vanilla's SetPosition owns minimap.translate /
// transformOrigin for screen placement, so we must not clobber them.
//
// Hooked to UIMinimap.Update so the transform is re-applied every minimap tick
// (only ~30Hz given the vanilla update accumulator). Per-tick is required since the
// player moves; mode changes in the menu apply immediately, no restart.

using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.core;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.swappers;

namespace ToasterReskinLoader.display;

public static class PatchMinimapRotation
{
    private static readonly FieldInfo _minimapField = typeof(UIMinimap)
        .GetField("minimap", BindingFlags.Instance | BindingFlags.NonPublic);

    // The three map layers that must pan/rotate together in followPlayer mode: the plain
    // backing, the rink lines/markings, and the icon container.
    private static readonly FieldInfo _backgroundField = typeof(UIMinimap)
        .GetField("background", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo _foregroundField = typeof(UIMinimap)
        .GetField("foreground", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo _contentField = typeof(UIMinimap)
        .GetField("content", BindingFlags.Instance | BindingFlags.NonPublic);

    // b1494: MinimapMarker rows (new) live in their own layer beside content and
    // are placed with the same minimap offset, so they pan/rotate with the map.
    private static readonly FieldInfo _markersField = typeof(UIMinimap)
        .GetField("markers", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly Rotate _identityRotate = new Rotate(new Angle(0f, AngleUnit.Degree));

    // followPlayer pans/rotates the map past the minimap's frame, but the minimap (and a
    // parent above it) clip with overflow:hidden, so the off-frame part vanishes. We turn
    // clipping off up the whole ancestor chain while following, saving each element's
    // original overflow so it can be restored when follow mode is switched off.
    private static readonly Dictionary<VisualElement, StyleEnum<Overflow>> _savedOverflow = new();

    // Drop references to UIMinimap instances destroyed by a scene change so the
    // tracking set doesn't accumulate stale entries.
    public static void ResetTracking()
    {
        PatchUIMinimapUpdate._rotated.Clear();
        _savedOverflow.Clear();
    }

    /// <summary>
    /// Runtime disable: clears the rotate/translate/origin TRL put on the minimap and its
    /// layers, restores the clipping it turned off and un-rotates the number labels.
    /// Run after Harmony is unpatched (the Update postfix would redo it every tick).
    /// Called from MinimapSwapper.Teardown; idempotent.
    /// </summary>
    public static void Teardown(UIMinimap current)
    {
        var instances = new HashSet<UIMinimap>(PatchUIMinimapUpdate._rotated);
        if (current != null) instances.Add(current);

        foreach (var inst in instances)
        {
            if (inst == null) continue;
            try
            {
                if (_minimapField?.GetValue(inst) is VisualElement minimap)
                    minimap.style.rotate = StyleKeyword.Null;
                ClearLayerTransform(_contentField?.GetValue(inst) as VisualElement);
                ClearLayerTransform(_backgroundField?.GetValue(inst) as VisualElement);
                ClearLayerTransform(_foregroundField?.GetValue(inst) as VisualElement);
                ClearLayerTransform(_markersField?.GetValue(inst) as VisualElement);
                MinimapSwapper.ForEachPlayerRow(inst, (body, rootEl) =>
                {
                    var label = rootEl.Q<Label>("NumberLabel");
                    if (label != null) label.style.rotate = StyleKeyword.Null;
                });
            }
            catch (System.Exception e)
            {
                Plugin.LogError($"PatchMinimapRotation teardown failed: {e.Message}");
            }
        }

        foreach (var kvp in _savedOverflow)
        {
            try { if (kvp.Key != null) kvp.Key.style.overflow = kvp.Value; }
            catch { }
        }

        _savedOverflow.Clear();
        PatchUIMinimapUpdate._rotated.Clear();
    }

    private static void ClearLayerTransform(VisualElement el)
    {
        if (el == null) return;
        el.style.rotate = StyleKeyword.Null;
        el.style.translate = StyleKeyword.Null;
        el.style.transformOrigin = StyleKeyword.Null;
    }

    [HarmonyPatch(typeof(UIMinimap), "Update")]
    private class PatchUIMinimapUpdate
    {
        // Instances we've transformed. While rotation is off and we haven't touched
        // an instance, skip the per-frame reflection. When switched back to "off" we
        // run one more pass to reset the layers/labels to identity, then drop it.
        internal static readonly HashSet<UIMinimap> _rotated = new HashSet<UIMinimap>();

        private static void Postfix(UIMinimap __instance)
        {
            var cfg = Settings.Current;
            if (cfg == null) return;

            string mode = cfg.minimapRotationMode;
            bool active = mode == "rotate90" || mode == "followPlayer";
            if (!active && !_rotated.Contains(__instance)) return;

            if (_minimapField?.GetValue(__instance) is not VisualElement minimap) return;
            var content = _contentField?.GetValue(__instance) as VisualElement;
            var background = _backgroundField?.GetValue(__instance) as VisualElement;
            var foreground = _foregroundField?.GetValue(__instance) as VisualElement;
            var markers = _markersField?.GetValue(__instance) as VisualElement;

            if (mode == "followPlayer" &&
                TryComputeFollow(__instance, content, out float deg, out Translate translate, out TransformOrigin origin))
            {
                // Pan + rotate the map layers around the local player; leave `minimap`
                // alone so its screen-placement transform (SetPosition) is preserved.
                minimap.style.rotate = _identityRotate;
                // Let the panned/rotated map show outside the minimap's frame instead of
                // being clipped by it (or a clipping parent).
                SetChainOverflowVisible(minimap);
                ApplyLayerTransform(content, deg, translate, origin);
                ApplyLayerTransform(background, deg, translate, origin);
                ApplyLayerTransform(foreground, deg, translate, origin);
                ApplyLayerTransform(markers, deg, translate, origin);
                CounterRotateLabels(__instance, deg);
                _rotated.Add(__instance);
                return;
            }

            if (mode == "rotate90")
            {
                // Whole-widget 90° turn applied to `minimap` (vanilla never sets its rotate).
                ResetLayerTransform(content);
                ResetLayerTransform(background);
                ResetLayerTransform(foreground);
                ResetLayerTransform(markers);
                RestoreChainOverflow();
                minimap.style.rotate = new Rotate(new Angle(-90f, AngleUnit.Degree));
                CounterRotateLabels(__instance, -90f);
                _rotated.Add(__instance);
                return;
            }

            // "off", or followPlayer before the local player exists: reset anything we set.
            ResetLayerTransform(content);
            ResetLayerTransform(background);
            ResetLayerTransform(foreground);
            ResetLayerTransform(markers);
            minimap.style.rotate = _identityRotate;
            RestoreChainOverflow();
            CounterRotateLabels(__instance, 0f);
            _rotated.Remove(__instance);
        }

        // Builds the transform that centres the local player and points their facing "up".
        // Mirrors UIMinimap.WorldPositionToMinimapPosition so the player's map point is
        // computed exactly as the game places the icon.
        private static bool TryComputeFollow(UIMinimap inst, VisualElement content,
            out float deg, out Translate translate, out TransformOrigin origin)
        {
            deg = 0f; translate = default; origin = default;
            if (content == null) return false;

            var local = PlayerRegistry.LocalPlayer;
            var body = local != null ? local.PlayerBody : null;
            if (body == null) return false;

            float w = content.resolvedStyle.width;
            float h = content.resolvedStyle.height;
            if (float.IsNaN(w) || float.IsNaN(h) || w <= 0f || h <= 0f) return false;

            var bounds = inst.Bounds;
            if (bounds.size.x == 0f || bounds.size.z == 0f) return false;

            // UIMinimap mirrors world positions (and turns player icons 180°) for any
            // local team other than Blue, so do the same here. b1494: the view has no
            // Team field any more; it reads the local player's team (UIView.LocalTeam).
            PlayerTeam team = local.Team;
            Vector3 pos = team == PlayerTeam.Blue ? body.transform.position : -body.transform.position;
            float yaw = body.transform.rotation.eulerAngles.y;
            if (team != PlayerTeam.Blue) yaw += 180f;
            // +180 over the naive -yaw: with the map upright the local player's arrow points
            // "down", so we turn an extra half-turn to bring their facing to the top.
            deg = 180f - yaw;

            float normX = (pos.x + bounds.center.x) / bounds.size.x;
            float normZ = (pos.z + bounds.center.z) / bounds.size.z;
            float pixelX = w * normX;
            float pixelY = h * normZ;

            // The icon's base position is the layer centre, offset by (-pixelX, +pixelY)
            // (the translate the game applies). That offset point is where the player is.
            float px = w * 0.5f - pixelX;
            float py = h * 0.5f + pixelY;

            // Pivot the rotation on the player, then shift the player point to the window
            // centre: translate = centre - playerPoint = (pixelX, -pixelY).
            origin = new TransformOrigin(new Length(px), new Length(py));
            translate = new Translate(new Length(pixelX), new Length(-pixelY));
            return true;
        }

        private static void ApplyLayerTransform(VisualElement el, float deg, Translate translate, TransformOrigin origin)
        {
            if (el == null) return;
            el.style.transformOrigin = origin;
            el.style.translate = translate;
            el.style.rotate = new Rotate(new Angle(deg, AngleUnit.Degree));
        }

        private static void ResetLayerTransform(VisualElement el)
        {
            if (el == null) return;
            el.style.rotate = _identityRotate;
            el.style.translate = new Translate(new Length(0f), new Length(0f));
            el.style.transformOrigin = new TransformOrigin(Length.Percent(50f), Length.Percent(50f));
        }

        // Counter-rotate the player number labels so they stay upright regardless of the
        // map/widget rotation (they're descendants of the rotated element).
        private static void CounterRotateLabels(UIMinimap inst, float deg)
        {
            // b1494: rows are a KeyedElementList<PlayerBody, PlayerRow>; walk the row roots.
            MinimapSwapper.ForEachPlayerRow(inst, (body, rootEl) =>
            {
                var label = rootEl.Q<Label>("NumberLabel");
                if (label != null)
                    label.style.rotate = new Rotate(new Angle(-deg, AngleUnit.Degree));
            });
        }

        // Walk from the minimap up to the panel root, turning off clipping so the map can
        // render outside its frame. Each element's original overflow is saved once so
        // RestoreChainOverflow can put it back exactly.
        private static void SetChainOverflowVisible(VisualElement from)
        {
            for (var el = from; el != null; el = el.parent)
            {
                if (!_savedOverflow.ContainsKey(el))
                    _savedOverflow[el] = el.style.overflow;
                el.style.overflow = Overflow.Visible;
            }
        }

        private static void RestoreChainOverflow()
        {
            if (_savedOverflow.Count == 0) return;
            foreach (var kvp in _savedOverflow)
                kvp.Key.style.overflow = kvp.Value;
            _savedOverflow.Clear();
        }
    }
}
