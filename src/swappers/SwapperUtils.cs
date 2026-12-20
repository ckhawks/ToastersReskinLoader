using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class SwapperUtils
{
    private static readonly string[] TextureSlots = { "_MainTex", "_BaseMap", "baseColorTexture", "_Albedo" };

    /// <summary>
    /// Puts a URP/Lit material into alpha-blended transparent mode using the exact
    /// keyword set of the vanilla clear visor (_SURFACE_TYPE_TRANSPARENT +
    /// _ALPHAPREMULTIPLY_ON), so the shader variant is guaranteed to be in the build.
    ///
    /// Since the game's Unity 6.6 upgrade (URP 17.6), URP/Lit only outputs alpha when
    /// the _SURFACE_TYPE_TRANSPARENT keyword is on; the _Surface float is ignored.
    /// Those keywords are shader_feature, so only combinations some vanilla material
    /// uses survive stripping. No vanilla URP/Lit material is transparent and
    /// alpha-clipped, so _ALPHATEST_ON stays off, and any keywords carried over from
    /// the previous shader are cleared so they can't push us onto a stripped variant.
    /// </summary>
    /// <param name="zWrite">Write depth. Turn off for overlays like tape, whose clear
    /// pixels would otherwise hide whatever draws after them underneath.</param>
    /// <param name="queueOffset">Added to the Transparent queue, to force draw order
    /// between transparent materials (e.g. tape after the stick it wraps).</param>
    public static void MakeUrpLitTransparent(Material material, bool zWrite = true, int queueOffset = 0)
    {
        RuntimeRevert.TrackMaterial(material);
        material.shaderKeywords = System.Array.Empty<string>();
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.EnableKeyword("_ALPHAPREMULTIPLY_ON");

        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_BlendModePreserveSpecular", 1f);
        material.SetFloat("_AlphaClip", 0f);
        material.SetFloat("_AlphaToMask", 0f);
        material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
        material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", zWrite ? 1f : 0f);

        material.SetOverrideTag("RenderType", "Transparent");
        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + queueOffset;
    }

    /// <summary>
    /// Snapshot of a material's pre-swap texture state, captured per-slot so each slot
    /// can be restored to its own original value (not a single cached mainTexture).
    /// </summary>
    public class MaterialSnapshot
    {
        public Texture MainTexture;
        public Texture MainTex;
        public Texture BaseMap;
        public Texture BaseColorTexture;
        public Texture Albedo;

        public static MaterialSnapshot Capture(Material material)
        {
            // Captured right before the first swap, so this is also the point to record
            // the full vanilla state for a runtime disable.
            RuntimeRevert.TrackMaterial(material);
            return new MaterialSnapshot
            {
                MainTexture = material.mainTexture,
                MainTex = material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null,
                BaseMap = material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap") : null,
                BaseColorTexture = material.HasProperty("baseColorTexture") ? material.GetTexture("baseColorTexture") : null,
                Albedo = material.HasProperty("_Albedo") ? material.GetTexture("_Albedo") : null,
            };
        }
    }

    /// <summary>
    /// Applies a texture to a renderer's material using all known texture property names.
    /// Sets material color to white so the texture displays without tinting.
    /// This is the single source of truth for texture application across all swappers.
    /// </summary>
    public static void ApplyTextureToMaterial(Material material, Texture2D texture)
    {
        RuntimeRevert.TrackMaterial(material);
        material.mainTexture = texture;
        foreach (var slot in TextureSlots)
        {
            if (material.HasProperty(slot))
                material.SetTexture(slot, texture);
        }
        material.color = Color.white;
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", Color.white);
        if (material.HasProperty("_Color"))
            material.SetColor("_Color", Color.white);
    }

    /// <summary>
    /// Restores a renderer's material to its original per-slot texture state with a tint color.
    /// Each texture slot is restored independently so we don't pollute slots that were null
    /// pre-swap (e.g. a vanilla material that was just an albedo color with no texture).
    /// </summary>
    public static void RestoreOriginalTexture(Material material, MaterialSnapshot snapshot, Color tintColor)
    {
        RuntimeRevert.TrackMaterial(material);
        material.mainTexture = snapshot.MainTexture;
        if (material.HasProperty("_MainTex"))
            material.SetTexture("_MainTex", snapshot.MainTex);
        if (material.HasProperty("_BaseMap"))
            material.SetTexture("_BaseMap", snapshot.BaseMap);
        if (material.HasProperty("baseColorTexture"))
            material.SetTexture("baseColorTexture", snapshot.BaseColorTexture);
        if (material.HasProperty("_Albedo"))
            material.SetTexture("_Albedo", snapshot.Albedo);
        material.color = tintColor;
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", tintColor);
        if (material.HasProperty("_Color"))
            material.SetColor("_Color", tintColor);
    }
}
