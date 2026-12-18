using System;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class SkyboxSwapper
{
    private static Material _originalSkybox;
    private static Material _skyboxInstance;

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
