using System;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class IceSwapper
{
    private static Texture originalTexture;

    public static void SetIceTexture()
    {
        try
        {
            ReskinRegistry.ReskinEntry reskinEntry = ReskinProfileManager.currentProfile.ice;

            GameObject iceBottomGameObject = GameObject.Find("Ice Bottom");

            if (iceBottomGameObject == null)
            {
                Plugin.LogError($"Could not locate Ice Bottom GameObject.");
                return;
            }
        
            MeshRenderer iceBottomMeshRenderer = iceBottomGameObject.GetComponent<MeshRenderer>();

            if (iceBottomMeshRenderer == null)
            {
                Plugin.LogError("No MeshRenderer found on GameObject Ice Bottom.");
                return;
            }
        
            RuntimeRevert.TrackMaterial(iceBottomMeshRenderer.material);

            if (originalTexture == null)
            {
                originalTexture = iceBottomMeshRenderer.material.GetTexture("_BaseMap");
            }
        
            // If setting to unchanged,
            if (reskinEntry == null || reskinEntry.Path == null)
            {
                iceBottomMeshRenderer.material.SetTexture("_BaseMap", originalTexture);
                iceBottomMeshRenderer.material.SetTexture("baseColorTexture", originalTexture);
            }
            else
            {
                Texture2D texture2D = TextureManager.GetTexture(reskinEntry);
                iceBottomMeshRenderer.material.SetTexture("_BaseMap", texture2D);
                iceBottomMeshRenderer.material.SetTexture("baseColorTexture", texture2D);
            }

            // The game update flipped the ice mesh's UV orientation, so custom ice
            // textures read backwards. Rotate the mapping 180 degrees to restore it.
            Vector2 flipScale = new Vector2(-1f, -1f);
            Vector2 flipOffset = new Vector2(1f, 1f);
            iceBottomMeshRenderer.material.SetTextureScale("_BaseMap", flipScale);
            iceBottomMeshRenderer.material.SetTextureOffset("_BaseMap", flipOffset);
            iceBottomMeshRenderer.material.SetTextureScale("baseColorTexture", flipScale);
            iceBottomMeshRenderer.material.SetTextureOffset("baseColorTexture", flipOffset);

            // Since b1572 the rink lines and logos are MeshDecals drawn on top of the ice.
            // A custom ice texture carries its own markings, so hide the decals while one is set.
            bool customIce = reskinEntry != null && reskinEntry.Path != null;
            SetIceDecalsVisible(iceBottomMeshRenderer, !customIce);
            SetIceTopTintVisible(!customIce);

            return;
        }
        catch (Exception e)
        {
            Plugin.LogError($"Error when setting ice texture: {e.Message}");
        }
    }

    private static void SetIceDecalsVisible(MeshRenderer iceBottom, bool visible)
    {
        GameObject iceTopGameObject = GameObject.Find("Ice Top");
        MeshRenderer iceTop = iceTopGameObject != null ? iceTopGameObject.GetComponent<MeshRenderer>() : null;

        int changed = 0;
        foreach (MeshDecal decal in UnityEngine.Object.FindObjectsByType<MeshDecal>(FindObjectsInactive.Include))
        {
            MeshRenderer target = decal.Target;
            if (target == null || (target != iceBottom && target != iceTop))
                continue;

            MeshRenderer decalRenderer = decal.GetComponent<MeshRenderer>();
            if (decalRenderer == null || decalRenderer.enabled == visible)
                continue;

            RuntimeRevert.TrackRendererEnabled(decalRenderer);
            decalRenderer.enabled = visible;
            changed++;
        }

        if (changed > 0)
            Plugin.Log($"{(visible ? "Showed" : "Hid")} {changed} ice decal(s)");
    }

    // Since b1572 the transparent Ice Top layer has a faint white tint (base color alpha
    // ~0.1) that washes out a custom ice texture. Zero its alpha while custom ice is set;
    // the layer stays on because it also carries the ice reflections and smoothness.
    private static Color? originalIceTopColor;

    private static void SetIceTopTintVisible(bool visible)
    {
        GameObject iceTopGameObject = GameObject.Find("Ice Top");
        MeshRenderer iceTop = iceTopGameObject != null ? iceTopGameObject.GetComponent<MeshRenderer>() : null;
        if (iceTop == null)
            return;

        Material mat = iceTop.material;
        if (!mat.HasProperty("_BaseColor"))
            return;

        RuntimeRevert.TrackMaterial(mat);

        if (originalIceTopColor == null)
            originalIceTopColor = mat.GetColor("_BaseColor");

        Color color = originalIceTopColor.Value;
        if (!visible)
            color.a = 0f;

        mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color"))
            mat.SetColor("_Color", color);
    }

    public static bool UpdateIceSmoothness()
    {
        GameObject iceTopGameObject = GameObject.Find("Ice Top");

        if (iceTopGameObject == null)
        {
            Plugin.LogError($"Could not locate Ice Top GameObject.");
            return false;
        }
        
        MeshRenderer iceTopMeshRenderer = iceTopGameObject.GetComponent<MeshRenderer>();

        if (iceTopMeshRenderer == null)
        {
            Plugin.LogError("No MeshRenderer found on GameObject Ice Top.");
            return false;
        }
        
        RuntimeRevert.TrackMaterial(iceTopMeshRenderer.material);
        iceTopMeshRenderer.material.SetFloat("_Smoothness", ReskinProfileManager.currentProfile.iceSmoothness);

        return true;
    }

    /// <summary>
    /// Runtime disable. The ice materials and decal visibility are reverted by
    /// RuntimeRevert; this drops the captured originals so a re-enable (possibly in a
    /// different scene) re-captures them.
    /// </summary>
    public static void Teardown()
    {
        originalTexture = null;
        originalIceTopColor = null;
    }
}