using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.core;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.swappers;

namespace ToasterReskinLoader.display;

/// <summary>
/// Customizes minimap appearance: player number text color (per-team),
/// puck icon color, player icon scale, and puck icon scale.
/// Minimap player element structure: Player > Body > Local, NumberLabel
/// b1494: UIMinimap keeps its rows in KeyedElementLists (playerRows, stickRows,
/// puckRows) and paints them from Render via the private UpdatePlayer /
/// UpdateStick / CreatePuck callbacks, which are what we postfix now.
/// </summary>
public static class MinimapSwapper
{
    // Minimap settings live in the QoL profile now (HUD). Non-null fallback so the per-frame
    // tinting code can't NRE before the QoL runner has bootstrapped.
    private static readonly SettingsConfig _fallback = new SettingsConfig();
    private static SettingsConfig Cfg => Settings.Current ?? _fallback;

    // KeyedElementList<PlayerBody, UIMinimap.PlayerRow>. PlayerRow is a private
    // nested struct, so this list is walked by reflection (see ForEachPlayerRow).
    private static readonly FieldInfo PlayerRowsField = typeof(UIMinimap)
        .GetField("playerRows", BindingFlags.Instance | BindingFlags.NonPublic);

    // KeyedElementList<Puck> (row = the puck TemplateContainer).
    private static readonly FieldInfo PuckRowsField = typeof(UIMinimap)
        .GetField("puckRows", BindingFlags.Instance | BindingFlags.NonPublic);

    // KeyedElementList<Stick, VisualElement> (row = the .minimapStick element).
    private static readonly FieldInfo StickRowsField = typeof(UIMinimap)
        .GetField("stickRows", BindingFlags.Instance | BindingFlags.NonPublic);

    // Vanilla UIMinimap.PuckMaxHeight / PuckMinScale (private consts; were
    // Constants.MINIMAP_PUCK_MAX_HEIGHT / MINIMAP_PUCK_MIN_SCALE).
    private const float PuckMaxHeight = 8f;
    private const float PuckMinScale = 0.6f;

    private static readonly FieldInfo UpdateRateField = typeof(UIMinimap)
        .GetField("updateRate", BindingFlags.Instance | BindingFlags.NonPublic);

    private static UIMinimap _updateRateOwner;
    private static int _originalUpdateRate;

    // Vanilla painter for the puck dot, put back on a runtime disable.
    private static readonly MethodInfo VanillaDrawPuckDotMethod =
        AccessTools.Method(typeof(UIMinimap), "DrawPuckDot");

    /// <summary>
    /// Runtime disable: clears every inline style TRL (this class and TeamColorSwapper)
    /// put on the minimap rows, restores the vanilla puck painter and refresh rate, and
    /// undoes any rotation. Run after Harmony is unpatched so the per-frame postfixes
    /// can't re-apply. Each part is isolated; idempotent.
    /// </summary>
    public static void Teardown()
    {
        var minimap = GetMinimap();

        if (minimap != null)
        {
            try
            {
                ForEachPlayerRow(minimap, (body, root) =>
                {
                    VisualElement playerEl = root.Q("Player");
                    if (playerEl != null) playerEl.style.scale = StyleKeyword.Null;
                    var numberLabel = root.Q<Label>("NumberLabel");
                    if (numberLabel != null) numberLabel.style.color = StyleKeyword.Null;
                    VisualElement bodyEl = root.Q("Body");
                    if (bodyEl != null) bodyEl.style.unityBackgroundImageTintColor = StyleKeyword.Null;
                });
            }
            catch (Exception e) { Plugin.LogError($"MinimapSwapper teardown (players) failed: {e.Message}"); }

            try
            {
                if (StickRowsField?.GetValue(minimap) is KeyedElementList<Stick, VisualElement> stickRows)
                {
                    foreach (var kvp in stickRows)
                    {
                        if (kvp.Value == null) continue;
                        kvp.Value.style.backgroundColor = StyleKeyword.Null;
                        if (kvp.Value.parent != null) kvp.Value.parent.style.scale = StyleKeyword.Null;
                    }
                }
            }
            catch (Exception e) { Plugin.LogError($"MinimapSwapper teardown (sticks) failed: {e.Message}"); }

            try
            {
                if (PuckRowsField?.GetValue(minimap) is KeyedElementList<Puck> puckRows)
                {
                    var vanillaPainter = VanillaDrawPuckDotMethod != null
                        ? (Action<MeshGenerationContext>)Delegate.CreateDelegate(typeof(Action<MeshGenerationContext>), VanillaDrawPuckDotMethod)
                        : null;
                    foreach (var kvp in puckRows)
                    {
                        if (kvp.Value == null) continue;
                        VisualElement dot = kvp.Value.Q(className: "minimapPuck") ?? kvp.Value;
                        dot.style.scale = StyleKeyword.Null;
                        if (vanillaPainter != null) dot.generateVisualContent = vanillaPainter;
                        dot.MarkDirtyRepaint();
                    }
                }
            }
            catch (Exception e) { Plugin.LogError($"MinimapSwapper teardown (pucks) failed: {e.Message}"); }

            try
            {
                if (UpdateRateField != null && ReferenceEquals(_updateRateOwner, minimap))
                    UpdateRateField.SetValue(minimap, _originalUpdateRate);
            }
            catch (Exception e) { Plugin.LogError($"MinimapSwapper teardown (refresh rate) failed: {e.Message}"); }
        }

        try { PatchMinimapRotation.Teardown(minimap); }
        catch (Exception e) { Plugin.LogError($"MinimapSwapper teardown (rotation) failed: {e.Message}"); }

        _updateRateOwner = null;
    }

    // Peak scale the puck reaches at max height when elevation is reversed (grow-with-height).
    // Mirrors vanilla's 0.6 shrink floor with a comparable growth on the other side.
    private const float PuckElevationMaxScale = 1.75f;

    /// <summary>
    /// Applies the configured refresh rate to the minimap's update loop.
    /// </summary>
    public static void ApplyRefreshRate()
    {
        try
        {
            var minimap = GetMinimap();
            if (minimap == null) return;

            if (UpdateRateField == null) return;

            // Remember the view's own rate so a runtime disable can put it back.
            if (!ReferenceEquals(_updateRateOwner, minimap))
            {
                _updateRateOwner = minimap;
                _originalUpdateRate = (int)UpdateRateField.GetValue(minimap);
            }

            int rate = Cfg.minimapRefreshRate;
            UpdateRateField.SetValue(minimap, rate);
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"MinimapSwapper.ApplyRefreshRate error: {e.Message}");
        }
    }

    /// <summary>
    /// Re-applies all minimap customizations to currently visible elements.
    /// </summary>
    public static void RefreshAll()
    {
        try
        {
            var minimap = GetMinimap();
            if (minimap == null) return;
            var profile = Cfg;
            if (profile == null) return;

            // Refresh player elements (style the row Root).
            ForEachPlayerRow(minimap, (body, root) =>
            {
                if (!body || !body.Player) return;
                ApplyPlayerStyle(root, body.Player.Team, body.Player.IsLocalPlayer, profile);
            });

            // Refresh puck elements
            if (PuckRowsField?.GetValue(minimap) is KeyedElementList<Puck> puckRows)
            {
                foreach (var kvp in puckRows)
                    ApplyPuckStyle(kvp.Value, profile);
            }

            // Refresh stick elements
            if (StickRowsField?.GetValue(minimap) is KeyedElementList<Stick, VisualElement> stickRows)
            {
                foreach (var kvp in stickRows)
                    ApplyStickStyle(kvp.Value, profile);
            }
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"MinimapSwapper.RefreshAll error: {e.Message}");
        }
    }

    private static UIMinimap GetMinimap()
    {
        var uiManager = GameSingleton<UIManager>.Instance;
        return uiManager != null ? uiManager.GetComponent<UIMinimap>() : null;
    }

    // playerRows is KeyedElementList<PlayerBody, PlayerRow> with a private
    // PlayerRow struct, so walk its Rows dictionary untyped and read each
    // row's Root property by reflection.
    private static PropertyInfo _rowsProp;
    private static PropertyInfo _kvKeyProp;
    private static PropertyInfo _kvValueProp;
    private static PropertyInfo _rowRootProp;

    internal static void ForEachPlayerRow(UIMinimap minimap, Action<PlayerBody, VisualElement> action)
    {
        object list = PlayerRowsField?.GetValue(minimap);
        if (list == null) return;
        _rowsProp ??= list.GetType().GetProperty("Rows", BindingFlags.Instance | BindingFlags.Public);
        if (!(_rowsProp?.GetValue(list) is System.Collections.IEnumerable rows)) return;
        foreach (object kv in rows)
        {
            if (kv == null) continue;
            var kvType = kv.GetType();
            _kvKeyProp ??= kvType.GetProperty("Key");
            _kvValueProp ??= kvType.GetProperty("Value");
            var body = _kvKeyProp?.GetValue(kv) as PlayerBody;
            object row = _kvValueProp?.GetValue(kv);
            VisualElement root = GetPlayerRowRoot(row);
            if (root != null) action(body, root);
        }
    }

    private static VisualElement GetPlayerRowRoot(object row)
    {
        if (row == null) return null;
        _rowRootProp ??= row.GetType().GetProperty("Root", BindingFlags.Instance | BindingFlags.Public);
        return _rowRootProp?.GetValue(row) as VisualElement;
    }

    // Scales the stick icon. Vanilla rewrites the .minimapStick element's scale every frame for
    // elevation foreshortening (X only), so we scale its parent instead — vanilla only translates the
    // parent, never scales it, so our uniform scale composes on top and survives. The parent's origin
    // sits on the blade world position, so scaling keeps the icon anchored (still matches the world).
    private static void ApplyStickStyle(VisualElement stickEl, SettingsConfig profile)
    {
        VisualElement parent = stickEl?.parent;
        if (parent == null) return;

        float scale = profile.minimapStickScale;
        if (Math.Abs(scale - 1f) > 0.001f)
            parent.style.scale = new StyleScale(new Scale(new Vector2(scale, scale)));
        else
            parent.style.scale = new StyleScale(new Scale(Vector2.one));
    }

    private static void ApplyPlayerStyle(VisualElement rootEl, PlayerTeam team, bool isLocalPlayer, SettingsConfig profile)
    {
        if (rootEl == null) return;

        VisualElement playerEl = rootEl.Q("Player");
        if (playerEl == null) return;

        // Number text color
        var numberLabel = playerEl.Q<Label>("NumberLabel");
        if (numberLabel != null)
        {
            Color textColor = team == PlayerTeam.Red ? profile.redMinimapNumberColor : profile.blueMinimapNumberColor;
            numberLabel.style.color = textColor;
        }

        // Local player icon color override
        if (isLocalPlayer && profile.localPlayerMinimapIconEnabled)
        {
            VisualElement bodyEl = rootEl.Q("Body");
            if (bodyEl != null)
            {
                Color iconColor = team == PlayerTeam.Red
                    ? profile.redLocalPlayerMinimapIconColor
                    : profile.blueLocalPlayerMinimapIconColor;
                bodyEl.style.unityBackgroundImageTintColor = iconColor;
            }
        }

        // Player icon scale
        float scale = profile.minimapPlayerScale;
        if (Math.Abs(scale - 1f) > 0.001f)
            playerEl.style.scale = new StyleScale(new Scale(new Vector2(scale, scale)));
        else
            playerEl.style.scale = new StyleScale(new Scale(Vector2.one));
    }

    private static void ApplyPuckStyle(VisualElement puckEl, SettingsConfig profile)
    {
        if (puckEl == null) return;

        // Puck scale. B1117: UIMinimap.Update rewrites the root element's scale every frame
        // (elevation falloff, or Vector2.one), so scaling the root here is clobbered instantly.
        // Scale the inner .minimapPuck dot instead — the base game never touches it, so our
        // scale composes on top of the root's elevation scale.
        VisualElement dot = puckEl.Q(className: "minimapPuck") ?? puckEl;
        float scale = profile.minimapPuckScale;
        if (Math.Abs(scale - 1f) > 0.001f)
            dot.style.scale = new StyleScale(new Scale(new Vector2(scale, scale)));
        else
            dot.style.scale = new StyleScale(new Scale(Vector2.one));

        // Puck color. B1117: the dot is painter-drawn (UIMinimap.DrawPuckDot fills black), so it
        // has no background image to tint. Override generateVisualContent with our own painter that
        // fills with the configured color, then force a repaint so a settings change takes effect.
        dot.generateVisualContent = DrawPuckDotTinted;
        dot.MarkDirtyRepaint();
    }

    // Mirrors UIMinimap.DrawPuckDot (a single-radius arc stays round regardless of pixel rounding)
    // but fills with the configured minimap puck color instead of hard-coded black.
    private static void DrawPuckDotTinted(MeshGenerationContext context)
    {
        Rect rect = context.visualElement.contentRect;
        if (rect.width <= 0f || rect.height <= 0f)
            return;

        float radius = Mathf.Min(rect.width, rect.height) / 2f;

        Painter2D painter = context.painter2D;
        painter.fillColor = Cfg.minimapPuckColor;
        painter.BeginPath();
        painter.Arc(rect.center, radius, new Angle(0f, AngleUnit.Degree), new Angle(360f, AngleUnit.Degree));
        painter.Fill();
    }

    // ── Harmony Patches ─────────────────────────────────────────────────

    // UpdatePlayer(PlayerBody, PlayerRow) runs when a row is added and on every
    // minimap Render. PlayerRow is private, so it is taken as a boxed object.
    [HarmonyPatch(typeof(UIMinimap), "UpdatePlayer")]
    public static class MinimapUpdatePlayerPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PlayerBody playerBody, object row)
        {
            try
            {
                if (!playerBody || !playerBody.Player) return;
                var profile = Cfg;
                if (profile == null) return;

                ApplyPlayerStyle(GetPlayerRowRoot(row), playerBody.Player.Team, playerBody.Player.IsLocalPlayer, profile);
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"MinimapSwapper.UpdatePlayer error: {e.Message}");
            }
        }
    }

    // CreatePuck(Puck) builds the puck row; pucks have no update callback, so
    // style once on creation (RefreshAll covers later settings changes).
    [HarmonyPatch(typeof(UIMinimap), "CreatePuck")]
    public static class MinimapCreatePuckPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Puck puck, VisualElement __result)
        {
            try
            {
                if (!puck) return;
                var profile = Cfg;
                if (profile == null) return;

                ApplyPuckStyle(__result, profile);
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"MinimapSwapper.CreatePuck error: {e.Message}");
            }
        }
    }

    // UpdateStick(Stick, VisualElement) runs when a row is added and on every
    // minimap Render; the element is the .minimapStick (row root is its parent).
    [HarmonyPatch(typeof(UIMinimap), "UpdateStick")]
    public static class MinimapUpdateStickPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Stick stick, VisualElement stickElement)
        {
            try
            {
                if (!stick) return;
                var profile = Cfg;
                if (profile == null) return;

                ApplyStickStyle(stickElement, profile);
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"MinimapSwapper.UpdateStick error: {e.Message}");
            }
        }
    }

    // Reworks the vanilla puck elevation indicator (shrink + fade as the puck rises). Vanilla rewrites
    // the puck root's scale/opacity every Update from height, so we override in a postfix: reverse the
    // size direction (grow with height) and/or drop the fade, per the user's settings. When both are at
    // their defaults (shrink + fade) we do nothing and let vanilla own it.
    [HarmonyPatch(typeof(UIMinimap), "Update")]
    public static class MinimapPuckElevationPatch
    {
        [HarmonyPostfix]
        public static void Postfix(UIMinimap __instance)
        {
            try
            {
                if (!SettingsManager.ShowMinimapPuckElevation) return;
                var profile = Cfg;
                if (profile == null) return;

                bool reverse = profile.minimapPuckElevationReverse;
                bool transparency = profile.minimapPuckElevationTransparency;
                if (!reverse && transparency) return; // matches vanilla — leave it alone

                if (!(PuckRowsField?.GetValue(__instance) is KeyedElementList<Puck> map)) return;

                foreach (var kvp in map)
                {
                    Puck puck = kvp.Key;
                    VisualElement root = kvp.Value;
                    if (!puck || root == null) continue;

                    float t = Mathf.Clamp01(
                        Mathf.Abs(puck.transform.position.y) / PuckMaxHeight
                    );
                    float scale = reverse
                        ? Mathf.Lerp(1.0f, PuckElevationMaxScale, t)
                        : Mathf.Lerp(1.0f, PuckMinScale, t);
                    float opacity = transparency ? Mathf.Lerp(1.0f, PuckMinScale, t) : 1.0f;

                    root.style.scale = new StyleScale(new Scale(new Vector2(scale, scale)));
                    root.style.opacity = opacity;
                }
            }
            catch (Exception e)
            {
                Plugin.LogDebug($"MinimapSwapper.PuckElevation error: {e.Message}");
            }
        }
    }
}
