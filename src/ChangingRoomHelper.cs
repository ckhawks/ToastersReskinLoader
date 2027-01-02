using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.swappers;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ToasterReskinLoader;

public static class ChangingRoomHelper
{
    private static LockerRoomStick lockerRoomStick;
    private static LockerRoomPlayer lockerRoomPlayer;
    private static LockerRoomCamera lockerRoomCamera;

    // Saved user settings to restore on menu close
    private static PlayerTeam savedTeam;
    private static PlayerRole savedRole;
    private static bool hasOverride;

    // Reflection fields
    static readonly FieldInfo _attackerStickMeshField = typeof(LockerRoomStick)
        .GetField("attackerStickMesh", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo _goalieStickMeshField = typeof(LockerRoomStick)
        .GetField("goalieStickMesh", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo _playerMeshField = typeof(LockerRoomPlayer)
        .GetField("playerMesh", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo _usernameTextField = typeof(PlayerTorso)
        .GetField("usernameText", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo _numberTextField = typeof(PlayerTorso)
        .GetField("numberText", BindingFlags.Instance | BindingFlags.NonPublic);

    // B1494: SettingsManager.Team/Role are read-only properties over private static fields.
    // Writing the fields directly keeps the old "preview without persisting" behaviour
    // (AppearanceTeam/RoleChangeRequested would save the value to disk).
    static readonly FieldInfo _settingsTeamField = AccessTools.Field(typeof(SettingsManager), "team");
    static readonly FieldInfo _settingsRoleField = AccessTools.Field(typeof(SettingsManager), "role");

    // B1494: the locker room model repaints itself from settings in these private methods
    // (replacing the old public SetJerseyID/SetHeadgearID/ShowRoleStick/... calls).
    static readonly MethodInfo _playerApplySettingsMethod = AccessTools.Method(typeof(LockerRoomPlayer), "ApplySettings");
    static readonly MethodInfo _stickApplySettingsMethod = AccessTools.Method(typeof(LockerRoomStick), "ApplySettings");
    static readonly MethodInfo _setRotationFromPresetMethod = AccessTools.Method(typeof(LockerRoomPlayer), "SetRotationFromPreset");
    private static bool loggedReflectionMissing;

    public static StickMesh GetStickMesh(PlayerRole role)
    {
        if (lockerRoomStick == null) return null;
        return role == PlayerRole.Goalie
            ? (StickMesh)_goalieStickMeshField.GetValue(lockerRoomStick)
            : (StickMesh)_attackerStickMeshField.GetValue(lockerRoomStick);
    }

    public static PlayerMesh GetPlayerMesh()
    {
        if (lockerRoomPlayer == null) return null;
        return (PlayerMesh)_playerMeshField?.GetValue(lockerRoomPlayer);
    }

    public static bool IsInMainMenu()
    {
        return UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "locker_room";
    }

    // ==================== PREVIEW CONTEXT ====================

    /// <summary>
    /// Switches the locker room model to show a specific team+role.
    /// Saves the user's real settings so they can be restored later.
    /// Fires game events so the game's controllers update the model,
    /// then our Harmony postfixes apply our textures.
    /// </summary>
    public static void SetPreviewContext(PlayerTeam team, PlayerRole role)
    {
        if (!IsInMainMenu()) return;
        Scan();

        // Save original settings on first override
        if (!hasOverride)
        {
            savedTeam = SettingsManager.Team;
            savedRole = SettingsManager.Role;
            hasOverride = true;
        }

        // Set the fields directly (no SaveManager persist) and fire the change events
        // so LockerRoomPlayer/LockerRoomStick repaint the model + stick
        bool teamChanged = SettingsManager.Team != team;
        bool roleChanged = SettingsManager.Role != role;
        SetTeamRoleWithoutSaving(team, role);

        // If neither changed, the events won't fire and our patches won't run.
        // Force a refresh in that case.
        if (!teamChanged && !roleChanged)
            ForceModelRefresh();

        // Apply everything our patches might miss (colors, tapes, lettering)
        ApplyCustomizationsAfterGameUpdate(team, role);
    }

    /// <summary>
    /// Restores the locker room model to the user's real settings.
    /// Called when closing the reskin menu.
    /// </summary>
    public static void ResetPreviewContext()
    {
        if (!hasOverride) return;

        hasOverride = false;
        bool changed = SettingsManager.Team != savedTeam || SettingsManager.Role != savedRole;
        SetTeamRoleWithoutSaving(savedTeam, savedRole);

        // Restore the model even if nothing changed (events only fire on a real change)
        if (!changed)
        {
            Scan();
            ForceModelRefresh();
        }

        // Apply our customizations for the restored context
        ApplyCustomizationsAfterGameUpdate(savedTeam, savedRole);
    }

    /// <summary>
    /// Re-applies all our customizations for the current preview context.
    /// Called by UI callbacks after any dropdown/slider/color change.
    /// </summary>
    public static void RefreshPreview()
    {
        if (!IsInMainMenu()) return;
        Scan();

        var team = SettingsManager.Team;
        var role = SettingsManager.Role;

        // Force the game to re-apply its defaults so our postfixes re-fire
        ForceModelRefresh();

        // Apply everything our patches might miss
        ApplyCustomizationsAfterGameUpdate(team, role);
    }

    // ==================== INTERNAL ====================

    private static void LogReflectionMissingOnce(string what)
    {
        if (loggedReflectionMissing) return;
        loggedReflectionMissing = true;
        Plugin.LogWarning($"[ChangingRoomHelper] {what} not found in this game build; locker room preview may not update");
    }

    /// <summary>
    /// Sets SettingsManager.Team/Role without saving them, then raises TeamChanged/RoleChanged
    /// (only for values that changed, like the game does) so the locker room model and stick repaint.
    /// Falls back to the persisting request events if the private fields are missing.
    /// </summary>
    private static void SetTeamRoleWithoutSaving(PlayerTeam team, PlayerRole role)
    {
        PlayerTeam oldTeam = SettingsManager.Team;
        PlayerRole oldRole = SettingsManager.Role;

        if (_settingsTeamField == null || _settingsRoleField == null)
        {
            LogReflectionMissingOnce("SettingsManager.team/role");
            if (oldTeam != team) EventManager.Trigger(new AppearanceTeamChangeRequested(team));
            if (oldRole != role) EventManager.Trigger(new AppearanceRoleChangeRequested(role));
            return;
        }

        _settingsTeamField.SetValue(null, team);
        _settingsRoleField.SetValue(null, role);

        if (oldTeam != team) EventManager.Trigger(new TeamChanged(oldTeam, team));
        if (oldRole != role) EventManager.Trigger(new RoleChanged(oldRole, role));
    }

    /// <summary>
    /// Forces the game's locker room model to re-apply from the current settings by invoking
    /// the private LockerRoomPlayer/LockerRoomStick.ApplySettings. This triggers our Harmony
    /// postfixes on LockerRoomPlayer.ApplySettings and LockerRoomStick.SetSkinID.
    /// </summary>
    private static void ForceModelRefresh()
    {
        if (lockerRoomPlayer != null)
        {
            if (_playerApplySettingsMethod != null) _playerApplySettingsMethod.Invoke(lockerRoomPlayer, null);
            else LogReflectionMissingOnce("LockerRoomPlayer.ApplySettings");
        }

        if (lockerRoomStick != null)
        {
            if (_stickApplySettingsMethod != null) _stickApplySettingsMethod.Invoke(lockerRoomStick, null);
            else LogReflectionMissingOnce("LockerRoomStick.ApplySettings");
        }
    }

    private static void SetRotationFromPreset(LockerRoomPlayer player, string preset)
    {
        if (player == null) return;
        if (_setRotationFromPresetMethod != null) _setRotationFromPresetMethod.Invoke(player, new object[] { preset });
        else LogReflectionMissingOnce("LockerRoomPlayer.SetRotationFromPreset");
    }

    /// <summary>
    /// Applies customizations that our Harmony postfixes don't cover:
    /// colors (helmet, cage, leg pads), lettering, stick tape overrides.
    /// </summary>
    private static void ApplyCustomizationsAfterGameUpdate(PlayerTeam team, PlayerRole role)
    {
        try
        {
            var playerMesh = GetPlayerMesh();
            if (playerMesh != null)
            {
                // Helmet/mask/cage colors (patches apply textures but not standalone colors)
                ApplyHelmetColors(playerMesh, team, role);

                // Leg pad colors
                ApplyLegPadColors(playerMesh, team);

                // Lettering colors
                ApplyLetteringColor(playerMesh, team, role);
            }

            // Stick tape
            StickMesh stickMesh = GetStickMesh(role);
            if (stickMesh != null)
            {
                StickTapeSwapper.ApplyTapeToStickMesh(stickMesh, team, role);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error in ApplyCustomizationsAfterGameUpdate: {e.Message}");
        }
    }

    /// <summary>
    /// Applies helmet/mask/cage color overrides. The head hierarchy contains these renderers:
    ///   Goalie: "Helmet Cage &amp; Neck Guard (Goalie)" (main shell), "Cage", "Neck Guard"
    ///   Skater: "Helmet ..." (excludes cage/neck variants)
    /// Colors are only applied when no custom texture is set for that piece.
    /// </summary>
    private static void ApplyHelmetColors(PlayerMesh playerMesh, PlayerTeam team, PlayerRole role)
    {
        if (playerMesh.PlayerHead == null) return;

        var renderers = playerMesh.PlayerHead.GetComponentsInChildren<Renderer>(true);
        foreach (var renderer in renderers)
        {
            if (renderer == null) continue;
            string name = renderer.gameObject.name.ToLower();

            if (role == PlayerRole.Goalie)
            {
                // Main goalie mask shell: "Helmet Cage & Neck Guard (Goalie)"
                if (name.Contains("helmet") && name.Contains("goalie"))
                {
                    var entry = team == PlayerTeam.Blue
                        ? ReskinProfileManager.currentProfile.blueGoalieHelmet
                        : ReskinProfileManager.currentProfile.redGoalieHelmet;
                    if (entry == null || entry.Path == null)
                    {
                        SetMaterialColor(renderer.material, team == PlayerTeam.Blue
                            ? ReskinProfileManager.currentProfile.blueGoalieHelmetColor
                            : ReskinProfileManager.currentProfile.redGoalieHelmetColor);
                    }
                }
                // Standalone cage: "Cage"
                else if (name == "cage")
                {
                    SetMaterialColor(renderer.material, team == PlayerTeam.Blue
                        ? ReskinProfileManager.currentProfile.blueGoalieCageColor
                        : ReskinProfileManager.currentProfile.redGoalieCageColor);
                }
                // Standalone neck guard: "Neck Guard"
                else if (name == "neck guard")
                {
                    var entry = team == PlayerTeam.Blue
                        ? ReskinProfileManager.currentProfile.blueGoalieMask
                        : ReskinProfileManager.currentProfile.redGoalieMask;
                    if (entry == null || entry.Path == null)
                    {
                        SetMaterialColor(renderer.material, team == PlayerTeam.Blue
                            ? ReskinProfileManager.currentProfile.blueGoalieMaskColor
                            : ReskinProfileManager.currentProfile.redGoalieMaskColor);
                    }
                }
            }
            else
            {
                // Skater helmet color (only when no custom texture)
                if (name.Contains("helmet") && !name.Contains("cage") && !name.Contains("neck"))
                {
                    var entry = team == PlayerTeam.Blue
                        ? ReskinProfileManager.currentProfile.blueSkaterHelmet
                        : ReskinProfileManager.currentProfile.redSkaterHelmet;
                    if (entry == null || entry.Path == null)
                    {
                        SetMaterialColor(renderer.material, team == PlayerTeam.Blue
                            ? ReskinProfileManager.currentProfile.blueSkaterHelmetColor
                            : ReskinProfileManager.currentProfile.redSkaterHelmetColor);
                    }
                }
            }
        }
    }

    private static void ApplyLegPadColors(PlayerMesh playerMesh, PlayerTeam team)
    {
        // Leg pad default colors (when no custom texture) — applied per-pad independently
        if (playerMesh.PlayerLegPadLeft == null || playerMesh.PlayerLegPadRight == null) return;

        var leftEntry = team == PlayerTeam.Blue
            ? ReskinProfileManager.currentProfile.blueLegPadLeft
            : ReskinProfileManager.currentProfile.redLegPadLeft;
        var rightEntry = team == PlayerTeam.Blue
            ? ReskinProfileManager.currentProfile.blueLegPadRight
            : ReskinProfileManager.currentProfile.redLegPadRight;

        Color padColor = team == PlayerTeam.Blue
            ? ReskinProfileManager.currentProfile.blueLegPadDefaultColor
            : ReskinProfileManager.currentProfile.redLegPadDefaultColor;

        if (leftEntry == null || leftEntry.Path == null)
        {
            var leftRenderer = playerMesh.PlayerLegPadLeft.GetComponent<Renderer>();
            if (leftRenderer != null) SetMaterialColor(leftRenderer.material, padColor);
        }

        if (rightEntry == null || rightEntry.Path == null)
        {
            var rightRenderer = playerMesh.PlayerLegPadRight.GetComponent<Renderer>();
            if (rightRenderer != null) SetMaterialColor(rightRenderer.material, padColor);
        }
    }

    private static void ApplyLetteringColor(PlayerMesh playerMesh, PlayerTeam team, PlayerRole role)
    {
        if (playerMesh.PlayerTorso == null) return;

        Color textColor;
        Color outlineColor;
        float outlineWidth;
        if (team == PlayerTeam.Blue)
        {
            if (role == PlayerRole.Goalie)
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
        else if (team == PlayerTeam.Red)
        {
            if (role == PlayerRole.Goalie)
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
        else return;

        try
        {
            var usernameText = (TMPro.TMP_Text)_usernameTextField?.GetValue(playerMesh.PlayerTorso);
            var numberText = (TMPro.TMP_Text)_numberTextField?.GetValue(playerMesh.PlayerTorso);
            if (usernameText != null)
            {
                PlayerTextSwapper.TrackText(usernameText);
                usernameText.color = textColor;
            }
            if (numberText != null)
            {
                PlayerTextSwapper.TrackText(numberText);
                numberText.color = textColor;
                PlayerTextSwapper.ApplyNumberOutline(numberText, outlineColor, outlineWidth);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error applying lettering color: {e.Message}");
        }
    }

    /// <summary>
    /// Sets color on a material using all known property names for b310 shaders.
    /// </summary>
    private static void SetMaterialColor(Material mat, Color color)
    {
        RuntimeRevert.TrackMaterial(mat);
        mat.color = color;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", color);
    }

    // ==================== FACIAL HAIR ====================

    public static void SetBeardID(int beardID)
    {
        if (!IsInMainMenu()) return;
        Scan();
        if (lockerRoomPlayer != null)
            GetPlayerMesh()?.SetBeardID(beardID);
    }

    public static void SetMustacheID(int mustacheID)
    {
        if (!IsInMainMenu()) return;
        Scan();
        if (lockerRoomPlayer != null)
            GetPlayerMesh()?.SetMustacheID(mustacheID);
    }

    /// <summary>
    /// Logs mustache and beard ID-to-GameObject mappings from the locker room PlayerHead.
    /// Call once to discover the actual ID assignments.
    /// </summary>
    public static void LogFacialHairMappings()
    {
        if (!IsInMainMenu()) return;
        Scan();
        var playerMesh = GetPlayerMesh();
        if (playerMesh?.PlayerHead == null) return;

        // Use reflection to access the serialized lists
        var headType = typeof(PlayerHead);
        var mustachesField = headType.GetField("mustaches", BindingFlags.Instance | BindingFlags.NonPublic);
        var beardsField = headType.GetField("beards", BindingFlags.Instance | BindingFlags.NonPublic);

        if (mustachesField != null)
        {
            var mustaches = (System.Collections.IList)mustachesField.GetValue(playerMesh.PlayerHead);
            Plugin.Log($"[FacialHair] Mustache mappings ({mustaches.Count}):");
            foreach (var m in mustaches)
            {
                var idField2 = m.GetType().GetField("ID");
                var goField2 = m.GetType().GetField("GameObject");
                int id = (int)idField2.GetValue(m);
                GameObject go = (GameObject)goField2.GetValue(m);
                Plugin.Log($"[FacialHair]   ID={id} -> {go?.name ?? "null"}");
            }
        }

        if (beardsField != null)
        {
            var beards = (System.Collections.IList)beardsField.GetValue(playerMesh.PlayerHead);
            Plugin.Log($"[FacialHair] Beard mappings ({beards.Count}):");
            foreach (var b in beards)
            {
                var idField2 = b.GetType().GetField("ID");
                var goField2 = b.GetType().GetField("GameObject");
                int id = (int)idField2.GetValue(b);
                GameObject go = (GameObject)goField2.GetValue(b);
                Plugin.Log($"[FacialHair]   ID={id} -> {go?.name ?? "null"}");
            }
        }
    }

    // ==================== CAMERA ====================

    public static void ShowStick()
    {
        if (!IsInMainMenu()) return;
        Scan();
        if (lockerRoomCamera != null)
            lockerRoomCamera.SetPosition("stickCloseUp");
        if (lockerRoomPlayer != null)
            lockerRoomPlayer.AllowRotation = false;
    }

    public static void ShowBody()
    {
        if (!IsInMainMenu()) return;
        Scan();
        try
        {
            if (lockerRoomCamera != null)
                lockerRoomCamera.SetPosition("bodyCloseUp");
            if (lockerRoomPlayer != null)
                lockerRoomPlayer.AllowRotation = true;
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error ShowBody(): {e.Message}");
        }
    }

    public static void ShowBaseFocus()
    {
        if (!IsInMainMenu()) return;
        Scan();
        if (lockerRoomCamera != null)
            lockerRoomCamera.SetPosition("bodyCloseUp");
        if (lockerRoomPlayer != null)
        {
            lockerRoomPlayer.AllowRotation = false;
            SetRotationFromPreset(lockerRoomPlayer, "front");
        }
    }

    public static void Unfocus()
    {
        if (!IsInMainMenu()) return;
        Scan();
        if (lockerRoomCamera != null)
            lockerRoomCamera.SetPosition("default");
        if (lockerRoomPlayer != null)
        {
            lockerRoomPlayer.AllowRotation = false;
            SetRotationFromPreset(lockerRoomPlayer, "front");
        }
    }

    // ==================== SCANNING ====================

    public static void Scan()
    {
        if (!IsInMainMenu()) return;

        if (lockerRoomStick == null)
        {
            var sticks = Object.FindObjectsByType<LockerRoomStick>();
            foreach (var s in sticks)
            {
                if (!PartyLineup.IsPartyStickClone(s))
                {
                    lockerRoomStick = s;
                    break;
                }
            }
        }

        if (lockerRoomCamera == null)
        {
            var cameras = Object.FindObjectsByType<LockerRoomCamera>();
            if (cameras.Length > 0) lockerRoomCamera = cameras[0];
        }

        if (lockerRoomPlayer == null)
        {
            var players = Object.FindObjectsByType<LockerRoomPlayer>();
            foreach (var p in players)
            {
                if (!PartyLineup.IsPartyPlayerClone(p))
                {
                    lockerRoomPlayer = p;
                    break;
                }
            }
        }
    }

    // ==================== HARMONY PATCHES ====================

    // Patch LockerRoomStick.SetSkinID to apply our custom stick skin
    [HarmonyPatch(typeof(LockerRoomStick), nameof(LockerRoomStick.SetSkinID))]
    public static class LockerRoomStickSetSkinIDPatch
    {
        [HarmonyPostfix]
        public static void Postfix(LockerRoomStick __instance, int skinID, PlayerTeam team, PlayerRole role)
        {
            if (PartyLineup.IsPartyStickClone(__instance)) return;
            try
            {
                lockerRoomStick = __instance;

                StickMesh stickMesh = role == PlayerRole.Goalie
                    ? (StickMesh)_goalieStickMeshField.GetValue(__instance)
                    : (StickMesh)_attackerStickMeshField.GetValue(__instance);

                if (stickMesh == null) return;

                ReskinRegistry.ReskinEntry reskinEntry = null;
                switch (team)
                {
                    case PlayerTeam.Blue:
                        reskinEntry = role == PlayerRole.Attacker
                            ? ReskinProfileManager.currentProfile.stickAttackerBluePersonal
                            : ReskinProfileManager.currentProfile.stickGoalieBluePersonal;
                        break;
                    case PlayerTeam.Red:
                        reskinEntry = role == PlayerRole.Attacker
                            ? ReskinProfileManager.currentProfile.stickAttackerRedPersonal
                            : ReskinProfileManager.currentProfile.stickGoalieRedPersonal;
                        break;
                }

                if (reskinEntry != null)
                {
                    StickSwapper.SetStickMeshTexture(stickMesh, reskinEntry, role);
                }
            }
            catch (Exception e)
            {
                Plugin.LogError($"Error in LockerRoomStickSetSkinIDPatch: {e}");
            }
        }
    }

    // ==================== RUNTIME DISABLE ====================

    /// <summary>
    /// Hands the locker room back to the game when TRL is disabled at runtime. Run after
    /// Harmony is unpatched: it puts back the user's real team/role if the reskin menu
    /// was previewing another one, then has LockerRoomPlayer/LockerRoomStick repaint from
    /// settings, which with our postfixes gone restores the vanilla jersey, headgear,
    /// stick skin and tape. Safe to call outside the locker room and more than once.
    /// </summary>
    public static void Teardown()
    {
        try
        {
            if (hasOverride)
            {
                hasOverride = false;
                SetTeamRoleWithoutSaving(savedTeam, savedRole);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[ChangingRoomHelper] Restoring team/role failed: {e.Message}");
        }

        try
        {
            if (IsInMainMenu())
            {
                Scan();
                ForceModelRefresh();
                if (lockerRoomCamera != null)
                    lockerRoomCamera.SetPosition("default");
                if (lockerRoomPlayer != null)
                {
                    lockerRoomPlayer.AllowRotation = false;
                    SetRotationFromPreset(lockerRoomPlayer, "front");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[ChangingRoomHelper] Locker room repaint failed: {e.Message}");
        }

        lockerRoomStick = null;
        lockerRoomPlayer = null;
        lockerRoomCamera = null;
        loggedReflectionMissing = false;
    }

    // ==================== LEGACY COMPAT (called from Plugin.OnEnable) ====================

    /// <summary>
    /// Called on initial load to apply customizations to the already-loaded locker room.
    /// </summary>
    public static void ApplyInitialCustomizations()
    {
        if (!IsInMainMenu()) return;
        Scan();

        var team = SettingsManager.Team;
        var role = SettingsManager.Role;

        ForceModelRefresh();
        ApplyCustomizationsAfterGameUpdate(team, role);
    }
}
