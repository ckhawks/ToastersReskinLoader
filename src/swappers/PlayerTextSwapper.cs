using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class PlayerTextSwapper
{
    static readonly FieldInfo _usernameTextField = typeof(PlayerTorso)
        .GetField("usernameText",
            BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo _numberTextField = typeof(PlayerTorso)
        .GetField("numberText",
            BindingFlags.Instance | BindingFlags.NonPublic);

    // Vanilla color and shared font material of every jersey text TRL has touched, so a
    // runtime disable can hand the lettering back. The game never re-sets either.
    private sealed class TextState
    {
        public Color Color;
        public Material SharedMaterial;
    }

    private static readonly Dictionary<TMP_Text, TextState> _originalText = new Dictionary<TMP_Text, TextState>();

    /// <summary>Records a jersey text's vanilla look before TRL first changes it.</summary>
    internal static void TrackText(TMP_Text text)
    {
        if (text == null || _originalText.ContainsKey(text)) return;

        if (_originalText.Count > 0 && _originalText.Count % 64 == 0)
            PruneDestroyed();

        _originalText[text] = new TextState
        {
            Color = text.color,
            SharedMaterial = text.fontSharedMaterial,
        };
    }

    private static void PruneDestroyed()
    {
        var dead = new List<TMP_Text>();
        foreach (var kv in _originalText)
            if (kv.Key == null) dead.Add(kv.Key);
        foreach (var t in dead) _originalText.Remove(t);
    }

    /// <summary>
    /// Restores every tracked jersey text to its vanilla color and font material (which
    /// also drops TRL's number outline). Idempotent.
    /// </summary>
    public static void Teardown()
    {
        foreach (var kv in _originalText)
        {
            try
            {
                TMP_Text text = kv.Key;
                if (text == null) continue;
                text.color = kv.Value.Color;
                // ApplyNumberOutline gave the text its own material instance via
                // fontMaterial; pointing it back at the shared one drops the outline.
                // TMP frees the orphaned instance when the text is destroyed.
                if (kv.Value.SharedMaterial != null && text.fontSharedMaterial != kv.Value.SharedMaterial)
                    text.fontSharedMaterial = kv.Value.SharedMaterial;
            }
            catch (Exception e)
            {
                Plugin.LogError($"Error restoring jersey text: {e.Message}");
            }
        }
        _originalText.Clear();
    }

    public static void SetPlayerTextColors(Player player)
    {
        try
        {
            if (player?.PlayerBody?.PlayerMesh?.PlayerTorso == null)
            {
                Plugin.LogError("Player or PlayerTorso is null");
                return;
            }

            PlayerTorso playerTorso = player.PlayerBody.PlayerMesh.PlayerTorso;

            Color textColor;
            Color outlineColor;
            float outlineWidth;
            if (player.Team == PlayerTeam.Blue)
            {
                if (player.Role == PlayerRole.Goalie)
                {
                    textColor = ReskinProfileManager.currentProfile.blueGoalieLetteringColor;
                    outlineColor = ReskinProfileManager.currentProfile.blueGoalieNumberOutlineColor;
                    outlineWidth = ReskinProfileManager.currentProfile.blueGoalieNumberOutlineWidth;
                }
                else
                {
                    textColor = ReskinProfileManager.currentProfile.blueSkaterLetteringColor;
                    outlineColor = ReskinProfileManager.currentProfile.blueSkaterNumberOutlineColor;
                    outlineWidth = ReskinProfileManager.currentProfile.blueSkaterNumberOutlineWidth;
                }
            }
            else if (player.Team == PlayerTeam.Red)
            {
                if (player.Role == PlayerRole.Goalie)
                {
                    textColor = ReskinProfileManager.currentProfile.redGoalieLetteringColor;
                    outlineColor = ReskinProfileManager.currentProfile.redGoalieNumberOutlineColor;
                    outlineWidth = ReskinProfileManager.currentProfile.redGoalieNumberOutlineWidth;
                }
                else
                {
                    textColor = ReskinProfileManager.currentProfile.redSkaterLetteringColor;
                    outlineColor = ReskinProfileManager.currentProfile.redSkaterNumberOutlineColor;
                    outlineWidth = ReskinProfileManager.currentProfile.redSkaterNumberOutlineWidth;
                }
            }
            else
            {
                textColor = Color.white;
                outlineColor = Color.black;
                outlineWidth = 0f;
            }

            var usernameText = (TMP_Text)_usernameTextField.GetValue(playerTorso);
            var numberText = (TMP_Text)_numberTextField.GetValue(playerTorso);

            if (usernameText != null)
            {
                TrackText(usernameText);
                usernameText.color = textColor;
            }

            if (numberText != null)
            {
                TrackText(numberText);
                numberText.color = textColor;
                ApplyNumberOutline(numberText, outlineColor, outlineWidth);
            }

            Plugin.LogDebug($"Set {player.Username} lettering color to {textColor}, outline {outlineColor} width {outlineWidth}");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Error setting player text colors: {ex.Message}");
        }
    }

    // Applies an outline to a TMP_Text by getting a unique material instance via
    // fontMaterial (TMP creates a per-component instance on access) so the change
    // doesn't bleed onto other text using the same shared material.
    public static void ApplyNumberOutline(TMP_Text text, Color color, float width)
    {
        try
        {
            TrackText(text);
            var mat = text.fontMaterial;
            if (mat == null) return;
            if (mat.HasProperty(ShaderUtilities.ID_OutlineColor))
                mat.SetColor(ShaderUtilities.ID_OutlineColor, color);
            if (mat.HasProperty(ShaderUtilities.ID_OutlineWidth))
                mat.SetFloat(ShaderUtilities.ID_OutlineWidth, Mathf.Clamp01(width));
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Error applying number outline: {ex.Message}");
        }
    }

    public static void UpdateTeamLettering(PlayerTeam team, PlayerRole? role = null)
    {
        var players = UnityEngine.Object.FindObjectsByType<Player>();
        foreach (var player in players)
        {
            if (player.Team == team)
            {
                if (role == null || player.Role == role)
                {
                    SetPlayerTextColors(player);
                }
            }
        }
    }

    public static void OnBlueSkaterLetteringColorChanged() => UpdateTeamLettering(PlayerTeam.Blue, PlayerRole.Attacker);
    public static void OnRedSkaterLetteringColorChanged() => UpdateTeamLettering(PlayerTeam.Red, PlayerRole.Attacker);
    public static void OnBlueGoalieLetteringColorChanged() => UpdateTeamLettering(PlayerTeam.Blue, PlayerRole.Goalie);
    public static void OnRedGoalieLetteringColorChanged() => UpdateTeamLettering(PlayerTeam.Red, PlayerRole.Goalie);

    public static void OnBlueSkaterNumberOutlineChanged() => UpdateTeamLettering(PlayerTeam.Blue, PlayerRole.Attacker);
    public static void OnRedSkaterNumberOutlineChanged() => UpdateTeamLettering(PlayerTeam.Red, PlayerRole.Attacker);
    public static void OnBlueGoalieNumberOutlineChanged() => UpdateTeamLettering(PlayerTeam.Blue, PlayerRole.Goalie);
    public static void OnRedGoalieNumberOutlineChanged() => UpdateTeamLettering(PlayerTeam.Red, PlayerRole.Goalie);
}
