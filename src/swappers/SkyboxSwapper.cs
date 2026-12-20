using System;
using System.Reflection;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class SkyboxSwapper
{
    private static Material _originalSkybox;
    private static Material _skyboxInstance;

    // SkyboxOverride (holiday sky) remembers whatever sky was showing when it switched
    // on, and puts it back when it switches off. If that was our instance, it has to be
    // pointed at the scene's own sky before the instance is destroyed.
    private static readonly FieldInfo _overrideSceneSkyboxField = typeof(SkyboxOverride)
        .GetField("sceneSkybox", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Runtime disable: shows the scene's own sky again and frees TRL's sky instance.
    /// Run before ArenaSwapper.Teardown, which may switch a holiday sky back on.
    /// Idempotent.
    /// </summary>
    public static void Teardown()
    {
        try
        {
            if (_skyboxInstance != null)
            {
                if (_originalSkybox != null)
                {
                    if (RenderSettings.skybox == _skyboxInstance)
                        RenderSettings.skybox = _originalSkybox;

                    if (_overrideSceneSkyboxField != null)
                    {
                        foreach (var holidaySky in UnityEngine.Object.FindObjectsByType<SkyboxOverride>(FindObjectsInactive.Include))
                        {
                            if (_overrideSceneSkyboxField.GetValue(holidaySky) as Material == _skyboxInstance)
                                _overrideSceneSkyboxField.SetValue(holidaySky, _originalSkybox);
                        }
                    }
                }

                UnityEngine.Object.Destroy(_skyboxInstance);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when restoring skybox: {e.Message}");
        }

        _skyboxInstance = null;
        _originalSkybox = null;
    }

    public static void UpdateSkybox()
    {
        try
        {
            // A holiday sky (b1692 SkyboxOverride, e.g. "Christmas Sky") replaces the scene's
            // sky while it is active. TRL's settings are for the scene's own procedural sky,
            // so leave a holiday sky showing instead of cloning over it.
            var holidaySky = UnityEngine.Object.FindAnyObjectByType<SkyboxOverride>();
            if (holidaySky != null && holidaySky.isActiveAndEnabled && holidaySky.Skybox != null)
            {
                RenderSettings.skybox = holidaySky.Skybox;
                return;
            }

            if (RenderSettings.skybox == null)
            {
                Plugin.LogWarning("No skybox material found in RenderSettings.");
                return;
            }

            // Whatever is showing, unless it is our own instance, is the scene's sky: a new
            // scene or a holiday sky switching off puts the scene's sky back.
            if (RenderSettings.skybox != _skyboxInstance)
            {
                _originalSkybox = RenderSettings.skybox;
            }

            // Destroy previous instance to avoid material leak
            if (_skyboxInstance != null)
            {
                UnityEngine.Object.Destroy(_skyboxInstance);
            }

            // Create a fresh instance from the original
            _skyboxInstance = new Material(_originalSkybox);
            RenderSettings.skybox = _skyboxInstance;

            _skyboxInstance.SetFloat("_AtmosphereThickness", ReskinProfileManager.currentProfile.skyboxAtmosphereThickness);
            _skyboxInstance.SetFloat("_Exposure", ReskinProfileManager.currentProfile.skyboxExposure);
            _skyboxInstance.SetFloat("_SunDisk", ReskinProfileManager.currentProfile.skyboxSunDisk);
            _skyboxInstance.SetFloat("_SunSize", ReskinProfileManager.currentProfile.skyboxSunSize);
            _skyboxInstance.SetFloat("_SunSizeConvergence", ReskinProfileManager.currentProfile.skyboxSunSizeConvergence);

            _skyboxInstance.SetColor("_GroundColor", ReskinProfileManager.currentProfile.skyboxGroundColor);
            _skyboxInstance.SetColor("_SkyTint", ReskinProfileManager.currentProfile.skyboxSkyTint);
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when updating skybox: {e.Message}");
        }
    }
}
