// PatchPlayerUsernameColors.cs
//
// Re-colors the floating world-space player username labels by team. UpdateUsername
// (b1235: StyleUsername) is called by vanilla when a row is added and on every
// repaint; we postfix it to apply our color.
// Update is also postfixed (cheap) so a team swap or a setting toggle takes
// effect on the next minimap tick without waiting for a respawn.

using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.swappers;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.hud;

public static class PatchPlayerUsernameColors
{
    // b1494: rows live in a KeyedElementList<PlayerBody> (was a
    // Dictionary<PlayerBody, VisualElement> "playerBodyVisualElementMap").
    private static readonly FieldInfo _rowsField = typeof(UIUsernames)
        .GetField("usernameRows", BindingFlags.Instance | BindingFlags.NonPublic);

    // Drop references to UIUsernames instances destroyed by a scene change so
    // the tracking set doesn't accumulate stale entries.
    public static void ResetTracking() => PatchUpdate._applied.Clear();

    // Plugin-disable revert: clears our inline color from every floating username label
    // (the game never colors them inline) and forgets the tracked views.
    public static void Teardown()
    {
        try
        {
            var ui = GameSingleton<UIManager>.Instance;
            var usernames = ui != null ? ui.GetComponent<UIUsernames>() : null;
            if (usernames != null && _rowsField?.GetValue(usernames) is KeyedElementList<PlayerBody> rows)
            {
                foreach (var kvp in rows)
                {
                    var label = kvp.Value?.Q<Label>("UsernameLabel");
                    if (label != null) label.style.color = new StyleColor(StyleKeyword.Null);
                }
            }
        }
        catch (System.Exception e) { Plugin.LogWarning("[UsernameColors] teardown failed: " + e.Message); }

        PatchUpdate._applied.Clear();
    }

    private static Color GetTeamColor(PlayerTeam team)
    {
        // Use the user's custom team color when custom team colors are enabled;
        // otherwise fall back to the game's vanilla team color so usernames stay
        // team-colored and match the rest of the UI when overrides are off.
        return TeamColorSwapper.GetOverrideColor(team) ?? TeamColorSwapper.GetDefaultTeamColor(team);
    }

    private static void ApplyTo(VisualElement playerVisualElement, PlayerBody playerBody)
    {
        if (playerVisualElement == null || playerBody == null || playerBody.Player == null) return;

        var label = playerVisualElement.Q<Label>("UsernameLabel");
        if (label == null) return;

        var cfg = Settings.Current;
        if (cfg == null || !cfg.enablePlayerUsernameTeamColors)
        {
            // Restore vanilla — clear our override.
            label.style.color = new StyleColor(StyleKeyword.Null);
            return;
        }

        var team = playerBody.Player.Team;
        if (team != PlayerTeam.Blue && team != PlayerTeam.Red)
        {
            label.style.color = new StyleColor(StyleKeyword.Null);
            return;
        }

        label.style.color = GetTeamColor(team);
    }

    [HarmonyPatch(typeof(UIUsernames), "UpdateUsername")]
    private class PatchUpdateUsername
    {
        private static void Postfix(PlayerBody playerBody, VisualElement visualElement)
        {
            ApplyTo(visualElement, playerBody);
        }
    }

    [HarmonyPatch(typeof(UIUsernames), "Update")]
    private class PatchUpdate
    {
        // Instances we've applied team colors to. While the feature is off and
        // we haven't touched an instance, skip the per-frame map walk + per-label
        // UQuery entirely. When it's toggled off we still run one final pass so
        // ApplyTo restores vanilla, then drop the instance and go quiet.
        internal static readonly HashSet<UIUsernames> _applied = new HashSet<UIUsernames>();

        private static void Postfix(UIUsernames __instance)
        {
            var cfg = Settings.Current;
            bool enabled = cfg != null && cfg.enablePlayerUsernameTeamColors;
            if (!enabled && !_applied.Contains(__instance)) return;

            if (_rowsField == null) return;
            if (_rowsField.GetValue(__instance) is not KeyedElementList<PlayerBody> rows) return;
            foreach (var kvp in rows)
                if (kvp.Key != null) ApplyTo(kvp.Value, kvp.Key);

            if (enabled) _applied.Add(__instance);
            else _applied.Remove(__instance);
        }
    }
}
