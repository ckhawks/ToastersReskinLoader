using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ToasterReskinLoader.swappers;

public static class ArenaSwapper
{
    private static List<GameObject> hiddenOutdoorObjects = new List<GameObject>();
    private static List<GameObject> hiddenScoreboardObjects = new List<GameObject>();
    private static List<GameObject> hiddenBannerObjects = new List<GameObject>();

    public static void UpdateCrowdState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.crowdEnabled)
            {
                ShowCrowdObjects();
            }
            else
            {
                HideCrowdObjects();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating crowd state: {e.Message}");
        }
    }

    public static void UpdateHangarState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.hangarEnabled)
            {
                ShowOutdoorObjects();
            }
            else
            {
                HideOutdoorObjects();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating hanger state: {e.Message}");
        }

        // The holiday snow and sky go with the building.
        UpdateHolidayDecorations();
    }

    public static void UpdateScoreboardState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.scoreboardEnabled)
            {
                ShowScoreboardObjects();
            }
            else
            {
                HideScoreboardObjects();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating scoreboard state: {e.Message}");
        }
    }

    public static void UpdateGlassState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.glassEnabled)
            {
                ShowGlassObjects();
            }
            else
            {
                HideGlassObjects();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating glass state: {e.Message}");
        }
    }

    public static void UpdateBannersState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.bannersEnabled)
            {
                ShowTrackedObjects(hiddenBannerObjects);
            }
            else
            {
                HideObjectsByName(namesOfBannerObjects, hiddenBannerObjects);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating banners state: {e.Message}");
        }
    }

    // B1692+ hangs four speaker models from the hangar ridge ("Speaker Blue Inner",
    // "Speaker Red Outer", ...). Each also carries the music AudioSource under
    // "Sounds/Music Sound", so only the renderers are hidden — never SetActive(false),
    // which would silence the rink music.
    private const string SpeakerNamePrefix = "Speaker ";
    private static readonly List<Renderer> hiddenSpeakerRenderers = new List<Renderer>();

    public static void UpdateSpeakersState()
    {
        try
        {
            if (ReskinProfileManager.currentProfile.speakersEnabled)
            {
                foreach (var r in hiddenSpeakerRenderers)
                    if (r != null) r.enabled = true;
                hiddenSpeakerRenderers.Clear();
                return;
            }

            foreach (var t in Object.FindObjectsByType<Transform>())
            {
                if (!t.name.StartsWith(SpeakerNamePrefix, StringComparison.Ordinal)) continue;
                foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                {
                    if (r.enabled) { r.enabled = false; hiddenSpeakerRenderers.Add(r); }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating speakers state: {e.Message}");
        }
    }

    // Arena holiday decorations (b1692), each a HolidayDecoration under the "Hangar" root:
    //   "Christmas Lights" — string lights, own toggle (holidayLightsEnabled).
    //   "Christmas Snow" and "Christmas Sky" (a SkyboxOverride) — go with the hangar toggle;
    //   snow and a holiday sky with no building around them looked wrong.
    // The locker room's "Christmas Tree" is also a HolidayDecoration but holds the claimable
    // presents, so it is left alone. HolidayDecoration.ShowFor re-activates the object on
    // every HolidayChanged, so the hide lives in a postfix on it; updating re-runs ShowFor.
    private const string ChristmasLightsName = "Christmas Lights";
    private static readonly string[] HangarDecorationNames =
    {
        "Christmas Snow",
        "Christmas Sky",
    };
    private static readonly MethodInfo _holidayDecorationShowForMethod =
        AccessTools.Method(typeof(HolidayDecoration), "ShowFor");

    public static void UpdateHolidayLightsState() => UpdateHolidayDecorations();

    private static void UpdateHolidayDecorations()
    {
        try
        {
            foreach (var decoration in Object.FindObjectsByType<HolidayDecoration>(
                         FindObjectsInactive.Include))
            {
                if (decoration.name != ChristmasLightsName && !HangarDecorationNames.Contains(decoration.name))
                    continue;
                _holidayDecorationShowForMethod.Invoke(decoration, new object[] { GlobalStateManager.Holiday });
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating holiday decorations: {e.Message}");
        }

        // Switching the holiday sky on or off swaps RenderSettings.skybox.
        SkyboxSwapper.UpdateSkybox();
    }

    private static bool IsHiddenByProfile(HolidayDecoration decoration)
    {
        var profile = ReskinProfileManager.currentProfile;
        if (decoration.name == ChristmasLightsName) return !profile.holidayLightsEnabled;
        if (HangarDecorationNames.Contains(decoration.name)) return !profile.hangarEnabled;
        return false;
    }

    [HarmonyPatch(typeof(HolidayDecoration), "ShowFor")]
    public static class HolidayDecorationShowForPatch
    {
        [HarmonyPostfix]
        public static void Postfix(HolidayDecoration __instance)
        {
            if (IsHiddenByProfile(__instance))
                __instance.gameObject.SetActive(false);
        }
    }

    // B1494 added four hanging banners (Blue Left/Right, Red Left/Right), all
    // children of one "Banners" node in the level prefab.
    private static string[] namesOfBannerObjects = new[]
    {
        "Banners",
    };

    private static string[] namesOfOutdoorObjects = new[]
    {
        "hangar",
        "Rafter",

        "Doors",
        "Small Roof Rafters",
        "Small Side Rafters",
        "Window Frames",
        "Windows",

        "Side Rafter Ties",
        "Hangar"
    };

    private static string[] namesOfScoreboardObjects = new[]
    {
        "scoreboard",
        "Scoreboard",
        "Scoreboard (1)",
        "Red Score",
        "Blue Score",
        "Period",
        "Minute",
        "Second"
    };

    /// <summary>
    /// Finds all GameObjects matching the given names, adds them to the tracking list,
    /// deactivates them, and optionally runs an extra action on each (e.g. disable renderers).
    /// </summary>
    private static void HideObjectsByName(string[] names, List<GameObject> trackingList,
        Action<GameObject> onHide = null, Predicate<GameObject> skip = null)
    {
        UnityEngine.Object[] allObjects =
            UnityEngine.Object.FindObjectsByType(typeof(GameObject));

        foreach (Object obj in allObjects)
        {
            GameObject gameObject = (GameObject)obj;
            if (gameObject == null || gameObject.transform == null)
                continue;

            if (names.Contains(gameObject.name) && (skip == null || !skip(gameObject)))
            {
                if (!trackingList.Contains(gameObject))
                    trackingList.Add(gameObject);
                onHide?.Invoke(gameObject);
                gameObject.SetActive(false);
            }
        }
    }

    /// <summary>
    /// Re-activates all objects in the tracking list and optionally runs an extra action
    /// on each (e.g. re-enable renderers), then clears the list.
    /// </summary>
    private static void ShowTrackedObjects(List<GameObject> trackingList,
        Action<GameObject> onShow = null)
    {
        foreach (GameObject obj in trackingList)
        {
            if (obj == null || obj.transform == null) continue;
            obj.SetActive(true);
            onShow?.Invoke(obj);
        }

        trackingList.Clear();
    }

    private static void SetMeshRendererEnabled(GameObject go, bool enabled)
    {
        MeshRenderer mr = go.GetComponent<MeshRenderer>();
        if (mr != null) mr.enabled = enabled;
    }

    private static void SetAllRenderersEnabled(GameObject go, bool enabled)
    {
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            r.enabled = enabled;
    }

    private static readonly List<GameObject> hiddenCrowdMembers = new List<GameObject>();
    private static readonly List<MeshRenderer> hiddenBoothRenderers = new List<MeshRenderer>();

    // Bleacher / booth (stands) materials — from the crowd_booth model. The booth
    // nodes aren't reliably named, so we hide them by material instead.
    private static readonly string[] namesOfBoothMaterials =
        { "Base", "Railing", "Seat", "Step Trim", "Wood Cover" };

    private static void HideCrowdObjects()
    {
        // Crowd people via the CrowdManager/CrowdMember system.
        foreach (var member in Object.FindObjectsByType<CrowdMember>())
        {
            if (member != null && member.gameObject.activeSelf)
            {
                member.gameObject.SetActive(false);
                hiddenCrowdMembers.Add(member.gameObject);
            }
        }
        // Bleachers / booth located by their distinctive materials.
        foreach (var mr in FindRenderersByMaterial(namesOfBoothMaterials))
        {
            if (mr.enabled) { mr.enabled = false; hiddenBoothRenderers.Add(mr); }
        }
    }

    private static void ShowCrowdObjects()
    {
        foreach (var go in hiddenCrowdMembers) if (go != null) go.SetActive(true);
        hiddenCrowdMembers.Clear();
        foreach (var mr in hiddenBoothRenderers) if (mr != null) mr.enabled = true;
        hiddenBoothRenderers.Clear();
    }

    // B1692's "Hangar" root holds the building model ("hangar") next to the holiday
    // decorations (lights, snow, sky), which have their own toggle. Skip any matched
    // container that holds a decoration; its building child is hidden by name anyway.
    public static void HideOutdoorObjects() =>
        HideObjectsByName(namesOfOutdoorObjects, hiddenOutdoorObjects,
            go => SetMeshRendererEnabled(go, false),
            go => go.GetComponentInChildren<HolidayDecoration>(true) != null);

    public static void ShowOutdoorObjects() =>
        ShowTrackedObjects(hiddenOutdoorObjects,
            go => SetMeshRendererEnabled(go, true));

    // B1494 made Scoreboard.TurnOn/TurnOff private (the scoreboard drives itself
    // from GameStateChanged), so they are invoked by reflection.
    private static readonly MethodInfo _scoreboardTurnOnMethod =
        AccessTools.Method(typeof(Scoreboard), "TurnOn");
    private static readonly MethodInfo _scoreboardTurnOffMethod =
        AccessTools.Method(typeof(Scoreboard), "TurnOff");

    private static void InvokeScoreboard(GameObject go, MethodInfo method)
    {
        Scoreboard scoreboard = go.GetComponent<Scoreboard>();
        if (scoreboard != null && method != null)
            method.Invoke(scoreboard, null);
    }

    public static void HideScoreboardObjects() =>
        HideObjectsByName(namesOfScoreboardObjects, hiddenScoreboardObjects, go =>
        {
            InvokeScoreboard(go, _scoreboardTurnOffMethod);
            SetAllRenderersEnabled(go, false);
        });

    public static void ShowScoreboardObjects() =>
        ShowTrackedObjects(hiddenScoreboardObjects, go =>
        {
            SetAllRenderersEnabled(go, true);
            InvokeScoreboard(go, _scoreboardTurnOnMethod);
        });

    private static readonly List<MeshRenderer> hiddenGlassRenderers = new List<MeshRenderer>();

    public static void HideGlassObjects()
    {
        // The "hide glass" toggle removes the barrier glass and its pillars.
        foreach (var mr in FindRenderersByMaterial("Glass", "Pillars"))
        {
            if (mr.enabled) { mr.enabled = false; hiddenGlassRenderers.Add(mr); }
        }
    }

    public static void ShowGlassObjects()
    {
        foreach (var mr in hiddenGlassRenderers)
            if (mr != null) mr.enabled = true;
        hiddenGlassRenderers.Clear();
    }

    // B1494: RegisterCrowdPosition is private and called from OnCrowdPositionSpawned.
    [HarmonyPatch(typeof(CrowdManager), "RegisterCrowdPosition")]
    public static class CrowdManagerRegisterCrowdPosition
    {
        [HarmonyPostfix]
        public static void Postfix(CrowdManager __instance)
        {
            UpdateCrowdState();
        }
    }

    // ── Material-based arena lookup ──────────────────────────────────────
    //
    // B1117 rebuilt the rink model (the barrier glass is generated dynamically),
    // renaming/nesting the mesh nodes so GameObject.Find("Glass"/"Pillars"/…) no
    // longer resolves. The MATERIAL names are stable (Glass, Pillars, Barrier,
    // Barrier Top, Barrier Bottom, Ice Bottom/Top), so we locate arena surfaces by
    // material instead — resilient to the node restructure.

    private static List<MeshRenderer> FindRenderersByMaterial(params string[] materialNames)
    {
        var result = new List<MeshRenderer>();
        foreach (var mr in Object.FindObjectsByType<MeshRenderer>())
        {
            if (mr == null) continue;
            var mats = mr.sharedMaterials;
            if (mats == null) continue;
            foreach (var m in mats)
            {
                if (m != null && MaterialNameMatchesAny(m.name, materialNames)) { result.Add(mr); break; }
            }
        }
        return result;
    }

    private static bool MaterialNameMatchesAny(string actual, string[] targets)
    {
        if (string.IsNullOrEmpty(actual)) return false;
        int idx = actual.IndexOf(" (Instance)", StringComparison.Ordinal);
        if (idx >= 0) actual = actual.Substring(0, idx);
        actual = actual.Trim();
        foreach (var t in targets)
            if (actual.Equals(t, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void SetSurfaceColorByMaterial(string materialName, Color color)
    {
        var renderers = FindRenderersByMaterial(materialName);
        if (renderers.Count == 0)
        {
            Plugin.LogWarning($"Arena: no renderer found with material '{materialName}'.");
            return;
        }
        foreach (var mr in renderers)
        {
            var mat = mr.material; // instanced so we don't tint the shared asset globally
            if (mat == null) continue;
            RuntimeRevert.TrackMaterial(mat);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        }
    }

    public static void UpdateBoards()
    {
        try
        {
            var p = ReskinProfileManager.currentProfile;
            SetSurfaceColorByMaterial("Barrier", p.boardsMiddleColor);
            SetSurfaceColorByMaterial("Barrier Top", p.boardsBorderTopColor);
            SetSurfaceColorByMaterial("Barrier Bottom", p.boardsBorderBottomColor);
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating boards: {e.Message}");
        }
    }

    public static void UpdateGlassAndPillars()
    {
        try
        {
            var p = ReskinProfileManager.currentProfile;

            // Glass smoothness — every renderer using the Glass material.
            foreach (var mr in FindRenderersByMaterial("Glass"))
            {
                var mat = mr.material;
                if (mat != null && mat.HasProperty("_Smoothness"))
                {
                    RuntimeRevert.TrackMaterial(mat);
                    mat.SetFloat("_Smoothness", p.glassSmoothness);
                }
            }

            // Pillars color.
            SetSurfaceColorByMaterial("Pillars", p.pillarsColor);
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating glass and pillars: {e.Message}");
        }
    }

    static readonly FieldInfo _crowdDensityField = typeof(CrowdManager)
        .GetField("crowdDensity",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static CrowdManager _densityOwner;
    private static float _originalCrowdDensity;

    // B1494 made Register/UnregisterCrowdPosition private.
    static readonly MethodInfo _registerCrowdPositionMethod =
        AccessTools.Method(typeof(CrowdManager), "RegisterCrowdPosition");
    static readonly MethodInfo _unregisterCrowdPositionMethod =
        AccessTools.Method(typeof(CrowdManager), "UnregisterCrowdPosition");

    public static void UpdateSpectators()
    {
        try
        {
            if (_crowdDensityField == null)
            {
                Plugin.LogError($"Could not locate _crowdDensityField");
                return;
            }

            if (_registerCrowdPositionMethod == null || _unregisterCrowdPositionMethod == null)
            {
                Plugin.LogError($"Could not locate CrowdManager Register/UnregisterCrowdPosition");
                return;
            }

            var crowdManager = core.GameSingleton<CrowdManager>.Instance;
            if (crowdManager == null)
                return;

            // Remember the scene's own density (per CrowdManager) for a runtime disable.
            if (!ReferenceEquals(_densityOwner, crowdManager))
            {
                _densityOwner = crowdManager;
                _originalCrowdDensity = (float)_crowdDensityField.GetValue(crowdManager);
            }

            // Update density
            _crowdDensityField.SetValue(crowdManager,
                ReskinProfileManager.currentProfile.spectatorDensity);

            // Get all CrowdPosition objects and re-register them
            // First, unregister all existing ones
            CrowdPosition[] positions = Object.FindObjectsByType<CrowdPosition>();
            foreach (var pos in positions)
            {
                _unregisterCrowdPositionMethod.Invoke(crowdManager, new object[] { pos });
            }

            // Then re-register if crowd is enabled (density filtering happens in RegisterCrowdPosition)
            if (ReskinProfileManager.currentProfile.crowdEnabled)
            {
                foreach (var pos in positions)
                {
                    _registerCrowdPositionMethod.Invoke(crowdManager, new object[] { pos });
                }
            }

            Plugin.LogDebug($"Update spectators complete.");
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating spectators: {e.Message}");
        }
    }

    private static Texture _netOriginalTexture;

    public static void SetNetTexture()
    {
        try
        {
            // Find all GameObjects in the scene
            UnityEngine.Object[] allObjects =
                UnityEngine.Object.FindObjectsByType(typeof(GameObject));

            ReskinRegistry.ReskinEntry reskinEntry = ReskinProfileManager.currentProfile.net;

            int netCount = 0;
            // Iterate through all objects
            foreach (Object obj in allObjects)
            {
                if (netCount == 2) return; // stop checking objects
                // Try to cast the object to a GameObject
                GameObject gameObject = (GameObject)obj;
                if (gameObject == null || gameObject.transform == null)
                {
                    continue;
                }

                if (gameObject.name.Equals("Net Cloth"))
                {
                    SkinnedMeshRenderer netMeshRenderer = gameObject.GetComponent<SkinnedMeshRenderer>();
                    if (netMeshRenderer == null)
                    {
                        Debug.LogError("No SkinnedMeshRenderer found on GameObject Net Cloth.");
                        return;
                    }

                    RuntimeRevert.TrackMaterial(netMeshRenderer.material);

                    if (_netOriginalTexture == null)
                    {
                        _netOriginalTexture = netMeshRenderer.material.GetTexture("_BaseMap");
                    }

                    // If setting to unchanged,
                    if (reskinEntry == null || reskinEntry.Path == null)
                    {
                        netMeshRenderer.material.SetTexture("_BaseMap", _netOriginalTexture);
                    }
                    else
                    {
                        netMeshRenderer.material.SetTexture("_BaseMap", TextureManager.GetTexture(reskinEntry));
                    }

                    netCount++;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to set net texture: {e}");
        }
    }

    private static Color? _originalBlueGoalFrameColor;
    private static Color? _originalRedGoalFrameColor;

    public static void UpdateGoalFrameColors()
    {
        try
        {
            var goals = Object.FindObjectsByType(typeof(Goal));
            var profile = ReskinProfileManager.currentProfile;

            foreach (Object obj in goals)
            {
                Goal goal = (Goal)obj;

                // B1117 renamed/restructured the goal frame node (was a direct "Frame"
                // child). Locate the frame renderer by its team-colored material instead
                // ("Blue Goal" / "Red Goal") so we're resilient to the node name.
                MeshRenderer mr = goal.GetComponentsInChildren<MeshRenderer>(true)
                    .FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.name.Contains("Goal"));
                if (mr == null) continue;

                bool isBlue = goal.gameObject.name.Contains("Blue");

                RuntimeRevert.TrackMaterial(mr.material);

                // Cache original colors
                if (isBlue && _originalBlueGoalFrameColor == null)
                    _originalBlueGoalFrameColor = mr.material.GetColor("_BaseColor");
                else if (!isBlue && _originalRedGoalFrameColor == null)
                    _originalRedGoalFrameColor = mr.material.GetColor("_BaseColor");

                bool teamEnabled = isBlue
                    ? TeamColorSwapper.IsEnabled(PlayerTeam.Blue)
                    : TeamColorSwapper.IsEnabled(PlayerTeam.Red);
                if (teamEnabled)
                {
                    Color color = isBlue ? profile.blueTeamColor : profile.redTeamColor;
                    mr.material.SetColor("_BaseColor", color);
                    mr.material.SetColor("_Color", color);
                }
                else
                {
                    Color original = isBlue
                        ? _originalBlueGoalFrameColor ?? Color.white
                        : _originalRedGoalFrameColor ?? Color.white;
                    mr.material.SetColor("_BaseColor", original);
                    mr.material.SetColor("_Color", original);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to update goal frame colors: {e.Message}");
        }
    }

    // ── Runtime disable ──────────────────────────────────────────────────

    /// <summary>
    /// Shows everything the arena toggles hid and puts the crowd back at the scene's own
    /// density. Run after Harmony is unpatched (the scoreboard and holiday-decoration
    /// patches would otherwise block the restore) and after SkyboxSwapper.Teardown.
    /// Arena material tints are reverted by RuntimeRevert. Each step is isolated and the
    /// whole thing is idempotent.
    /// </summary>
    public static void Teardown()
    {
        RunTeardownStep("crowd", ShowCrowdObjects);
        RunTeardownStep("hangar", ShowOutdoorObjects);
        RunTeardownStep("scoreboard", () =>
        {
            bool hadHidden = hiddenScoreboardObjects.Count > 0;
            ShowScoreboardObjects();
            // ShowScoreboardObjects turns the digits on; vanilla only shows them in
            // certain phases, so match the current one.
            if (hadHidden) SyncScoreboardsToGamePhase();
        });
        RunTeardownStep("banners", () => ShowTrackedObjects(hiddenBannerObjects));
        RunTeardownStep("speakers", () =>
        {
            foreach (var r in hiddenSpeakerRenderers)
                if (r != null) r.enabled = true;
            hiddenSpeakerRenderers.Clear();
        });
        RunTeardownStep("glass", ShowGlassObjects);
        RunTeardownStep("holiday decorations", () =>
        {
            // With the ShowFor postfix gone this is vanilla: shown only for the
            // current holiday.
            foreach (var decoration in Object.FindObjectsByType<HolidayDecoration>(FindObjectsInactive.Include))
            {
                if (decoration.name != ChristmasLightsName && !HangarDecorationNames.Contains(decoration.name))
                    continue;
                _holidayDecorationShowForMethod?.Invoke(decoration, new object[] { GlobalStateManager.Holiday });
            }
        });
        RunTeardownStep("spectators", RestoreCrowdDensity);

        _densityOwner = null;
        _netOriginalTexture = null;
        _originalBlueGoalFrameColor = null;
        _originalRedGoalFrameColor = null;
    }

    private static void RunTeardownStep(string name, Action step)
    {
        try { step(); }
        catch (Exception e) { Plugin.LogError($"[Arena] Teardown step '{name}' failed: {e.Message}"); }
    }

    private static void SyncScoreboardsToGamePhase()
    {
        bool on;
        switch (GlobalStateManager.GameState.Phase)
        {
            case GamePhase.PreGame:
            case GamePhase.FaceOff:
            case GamePhase.Play:
            case GamePhase.BlueScore:
            case GamePhase.RedScore:
            case GamePhase.Replay:
            case GamePhase.Intermission:
            case GamePhase.GameOver:
            case GamePhase.PostGame:
                on = true;
                break;
            default:
                on = false;
                break;
        }

        MethodInfo method = on ? _scoreboardTurnOnMethod : _scoreboardTurnOffMethod;
        if (method == null) return;
        foreach (var scoreboard in Object.FindObjectsByType<Scoreboard>())
            method.Invoke(scoreboard, null);
    }

    private static void RestoreCrowdDensity()
    {
        var crowdManager = core.GameSingleton<CrowdManager>.Instance;
        if (crowdManager == null || !ReferenceEquals(crowdManager, _densityOwner)) return;
        if (_crowdDensityField == null || _registerCrowdPositionMethod == null || _unregisterCrowdPositionMethod == null)
            return;

        _crowdDensityField.SetValue(crowdManager, _originalCrowdDensity);

        // Re-roll the crowd at the vanilla density (the crowd may also have been
        // emptied by the crowd toggle, which only unregisters positions).
        CrowdPosition[] positions = Object.FindObjectsByType<CrowdPosition>();
        foreach (var pos in positions)
            _unregisterCrowdPositionMethod.Invoke(crowdManager, new object[] { pos });
        foreach (var pos in positions)
            _registerCrowdPositionMethod.Invoke(crowdManager, new object[] { pos });
    }

    [HarmonyPatch(typeof(Scoreboard), "TurnOn")]
    public static class ScoreboardTurnOnPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(Scoreboard __instance)
        {
            if (!ReskinProfileManager.currentProfile.scoreboardEnabled)
            {
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(Scoreboard), "TurnOff")]
    public static class ScoreboardTurnOffPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(Scoreboard __instance)
        {
            if (!ReskinProfileManager.currentProfile.scoreboardEnabled)
            {
                return false;
            }

            return true;
        }
    }
}