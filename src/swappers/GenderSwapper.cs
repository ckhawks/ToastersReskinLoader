using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

public static class GenderSwapper
{
    private static AssetBundle genderBundle;
    private static GameObject femaleTorsoPrefab;
    private static GameObject maleTorsoPrefab;
    private static GameObject femaleGroinPrefab;
    private static bool loadFailed;

    private const string BUNDLE_NAME = "gender";
    private const string FEMALE_TORSO_PATH = "assets/toaster's rink/torsofemale.fbx";
    private const string MALE_TORSO_PATH = "assets/toaster's rink/torsomale.fbx";
    private const string FEMALE_GROIN_PATH = "assets/toaster's rink/groinfemale.fbx";

    // Track spawned replacement objects per player (clientId -> torso/groin instances)
    private static Dictionary<ulong, GameObject> spawnedTorsos = new Dictionary<ulong, GameObject>();
    private static Dictionary<ulong, GameObject> spawnedGroins = new Dictionary<ulong, GameObject>();

    public static readonly Color[] SKIN_TONES = new Color[]
    {
        new Color(1.00f, 0.87f, 0.75f), // Light / fair
        new Color(0.96f, 0.80f, 0.69f), // Light-medium
        new Color(0.87f, 0.72f, 0.53f), // Medium / olive
        new Color(0.76f, 0.57f, 0.38f), // Medium-dark / tan
        new Color(0.60f, 0.40f, 0.24f), // Dark brown
        new Color(0.44f, 0.27f, 0.14f), // Deep brown
    };

    public static readonly Color[] HAIR_COLORS = new Color[]
    {
        new Color(0.10f, 0.07f, 0.05f), // Black
        new Color(0.30f, 0.16f, 0.07f), // Dark brown
        new Color(0.55f, 0.32f, 0.14f), // Medium brown
        new Color(0.65f, 0.45f, 0.25f), // Light brown
        new Color(0.85f, 0.65f, 0.30f), // Dirty blonde
        new Color(0.95f, 0.80f, 0.45f), // Blonde
        new Color(0.62f, 0.22f, 0.10f), // Auburn / red
        new Color(0.75f, 0.75f, 0.75f), // Grey
    };

    public static void Initialize()
    {
        if (loadFailed) return;
        if (femaleTorsoPrefab != null) return;

        try
        {
            string bundlePath = Path.Combine(
                Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
                BUNDLE_NAME);

            if (!File.Exists(bundlePath))
            {
                Plugin.LogWarning($"[Gender] Asset bundle not found at: {bundlePath}");
                loadFailed = true;
                return;
            }

            genderBundle = AssetBundle.LoadFromFile(bundlePath);
            if (genderBundle == null)
            {
                Plugin.LogError("[Gender] Failed to load asset bundle.");
                loadFailed = true;
                return;
            }

            string[] allAssets = genderBundle.GetAllAssetNames();
            Plugin.LogDebug($"[Gender] Bundle contains {allAssets.Length} assets");
            foreach (string asset in allAssets)
                Plugin.LogDebug($"[Gender]   - {asset}");

            femaleTorsoPrefab = genderBundle.LoadAsset<GameObject>(FEMALE_TORSO_PATH);
            maleTorsoPrefab = genderBundle.LoadAsset<GameObject>(MALE_TORSO_PATH);
            femaleGroinPrefab = genderBundle.LoadAsset<GameObject>(FEMALE_GROIN_PATH);

            if (femaleTorsoPrefab == null || femaleGroinPrefab == null)
            {
                Plugin.LogError("[Gender] Failed to load one or more prefabs from bundle.");
                loadFailed = true;
                return;
            }

            Plugin.Log($"[Gender] Loaded prefabs - femaleTorso: {femaleTorsoPrefab.name}, " +
                        $"maleTorso: {maleTorsoPrefab?.name ?? "null"}, " +
                        $"femaleGroin: {femaleGroinPrefab.name}");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[Gender] Error loading asset bundle: {ex.Message}\n{ex.StackTrace}");
            loadFailed = true;
        }
    }

    /// <summary>
    /// Apply body model to locker room preview (no Player object, just PlayerMesh).
    /// </summary>
    public static void ApplyToPlayerMesh(PlayerMesh playerMesh, bool female)
    {
        ApplyToPlayerMesh(playerMesh, female, 0);
    }

    /// <summary>
    /// Apply body model to a PlayerMesh with a specific tracking key.
    /// Key 0 is used for the local player's locker room model.
    /// </summary>
    public static void ApplyToPlayerMesh(PlayerMesh playerMesh, bool female, ulong key)
    {
        if (femaleTorsoPrefab == null)
        {
            Initialize();
            if (femaleTorsoPrefab == null) return;
        }

        if (playerMesh == null) return;

        try
        {
            ApplyForMesh(playerMesh, female, key);
            Plugin.LogDebug($"[Gender] Applied {(female ? "female" : "male")} model (key={key})");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[Gender] Error applying to PlayerMesh (key={key}): {ex.Message}\n{ex.StackTrace}");
        }
    }

    /// <summary>
    /// Remove tracked gender swap objects for a specific key.
    /// </summary>
    public static void RemoveForKey(ulong key)
    {
        if (spawnedTorsos.TryGetValue(key, out var torso))
        {
            DestroyReplacement(torso);
            spawnedTorsos.Remove(key);
        }
        if (spawnedGroins.TryGetValue(key, out var groin))
        {
            DestroyReplacement(groin);
            spawnedGroins.Remove(key);
        }
    }

    /// <summary>
    /// Apply body model to an in-game player (uses their clientId as key for tracking spawned objects).
    /// </summary>
    public static void ApplyToPlayer(Player player, bool female)
    {
        if (femaleTorsoPrefab == null)
        {
            Initialize();
            if (femaleTorsoPrefab == null) return;
        }

        if (player?.PlayerBody?.PlayerMesh == null) return;

        try
        {
            ulong clientId = player.OwnerClientId;
            ApplyForMesh(player.PlayerBody.PlayerMesh, female, clientId);
            Plugin.LogDebug($"[Gender] Applied {(female ? "female" : "male")} model to {player.Username}");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"[Gender] Error applying to player: {ex.Message}\n{ex.StackTrace}");
        }
    }

    private static void ApplyForMesh(PlayerMesh playerMesh, bool female, ulong key)
    {
        Transform torsoChild = FindChildByName(playerMesh.PlayerTorso?.transform, "torso");
        Transform groinChild = FindChildByName(playerMesh.PlayerGroin?.transform, "groin");

        if (torsoChild == null || groinChild == null)
        {
            Plugin.LogWarning(
                $"[Gender] Could not find torso/groin children (torso={torsoChild != null}, groin={groinChild != null}). " +
                $"PlayerTorso children: [{DescribeChildren(playerMesh.PlayerTorso?.transform)}]; " +
                $"PlayerGroin children: [{DescribeChildren(playerMesh.PlayerGroin?.transform)}]");
            return;
        }

        MeshRenderer origTorsoRenderer = torsoChild.GetComponent<MeshRenderer>();
        MeshRenderer origGroinRenderer = groinChild.GetComponent<MeshRenderer>();

        DestroyForPlayer(key);

        // The originals are hidden while a female body is shown; record their vanilla
        // state so a runtime disable can show them again.
        RuntimeRevert.TrackRendererEnabled(origTorsoRenderer);
        RuntimeRevert.TrackRendererEnabled(origGroinRenderer);

        if (female)
        {
            GameObject newTorso = SpawnReplacement(femaleTorsoPrefab, torsoChild, origTorsoRenderer);
            GameObject newGroin = SpawnReplacement(femaleGroinPrefab, groinChild, origGroinRenderer);

            spawnedTorsos[key] = newTorso;
            spawnedGroins[key] = newGroin;

            if (origTorsoRenderer != null) origTorsoRenderer.enabled = false;
            if (origGroinRenderer != null) origGroinRenderer.enabled = false;
        }
        else
        {
            // Body Type 1 = the vanilla body. Keep the game's original mesh instead of
            // swapping in maleTorsoPrefab: the vanilla mesh is smooth-shaded, and our
            // replacement is not, so replacing it made Body Type 1 look faceted.
            if (origTorsoRenderer != null) origTorsoRenderer.enabled = true;
            if (origGroinRenderer != null) origGroinRenderer.enabled = true;
        }
    }

    /// <summary>
    /// Re-copies the jersey MaterialPropertyBlock(s) from a player's original (now
    /// disabled) torso/groin renderers onto their spawned female replacements.
    ///
    /// JerseySwapper writes reskins into the ORIGINAL PlayerTorso/PlayerGroin
    /// renderer, but for female bodies that renderer is disabled and a separate
    /// female replacement — carrying a one-time property-block copy taken at swap
    /// time — is what's actually visible. So after any jersey re-apply (reload,
    /// team/jersey change) the female replacement is stale, and if the reload
    /// destroyed the texture its block still points at, the jersey renders black.
    /// Calling this right after applying the jersey keeps the female body in sync.
    ///
    /// No-ops for male-bodied players (no spawned replacement) and at spawn time
    /// (the replacement doesn't exist yet — the gender swap copies the fresh block
    /// itself), so it only does work on the re-apply paths that were broken.
    /// </summary>
    public static void SyncJerseyBlocks(Player player)
    {
        if (player?.PlayerBody?.PlayerMesh == null) return;

        ulong key = player.OwnerClientId;
        var mesh = player.PlayerBody.PlayerMesh;
        try
        {
            SyncBlocks(spawnedTorsos, key, mesh.PlayerTorso?.transform, "torso");
            SyncBlocks(spawnedGroins, key, mesh.PlayerGroin?.transform, "groin");
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Gender] SyncJerseyBlocks failed: {e.Message}");
        }
    }

    private static void SyncBlocks(Dictionary<ulong, GameObject> map, ulong key, Transform parent, string childName)
    {
        if (parent == null) return;
        if (!map.TryGetValue(key, out var replacement) || replacement == null) return;

        Transform origChild = FindChildByName(parent, childName);
        MeshRenderer orig = origChild != null ? origChild.GetComponent<MeshRenderer>() : null;
        MeshRenderer dest = replacement.GetComponent<MeshRenderer>() ?? replacement.GetComponentInChildren<MeshRenderer>();
        if (orig == null || dest == null) return;

        // Mirror the indexed copy the gender swap does (SetPropertyBlock(block, i)):
        // the jersey lives in a per-index MaterialPropertyBlock, so read/write the
        // same slots across every material index.
        int blockCount = Mathf.Min(orig.sharedMaterials.Length, dest.sharedMaterials.Length);
        for (int i = 0; i < blockCount; i++)
        {
            var block = new MaterialPropertyBlock();
            orig.GetPropertyBlock(block, i);
            dest.SetPropertyBlock(block, i);
        }
    }

    /// <summary>
    /// Applies skin tone and facial hair color to a player's head renderers.
    /// Shared by both the locker room preview and in-game appearance application.
    /// </summary>
    public static void ApplyHeadColors(PlayerHead playerHead, Color skinTone, Color hairColor)
    {
        if (playerHead == null) return;

        var renderers = playerHead.GetComponentsInChildren<MeshRenderer>(true);
        foreach (var renderer in renderers)
        {
            string name = renderer.name.ToLower();
            Color color;
            if (name == "head")
                color = skinTone;
            else if (name.Contains("beard") || name.Contains("mustache"))
                color = hairColor;
            else
                continue;

            foreach (var mat in renderer.materials)
            {
                RuntimeRevert.TrackMaterial(mat);
                mat.color = color;
                if (mat.HasProperty("_BaseColor"))
                    mat.SetColor("_BaseColor", color);
                if (mat.HasProperty("baseColorFactor"))
                    mat.SetColor("baseColorFactor", color);
            }
        }
    }

    /// <summary>
    /// Recomputes smooth vertex normals. RecalculateNormals() alone leaves the mesh faceted
    /// because the FBX splits vertices at UV/hard-edge seams, so we first average the per-face
    /// normals across all vertices that share a position (welding by a quantized key), then
    /// write the averaged normal back to each. Operates on a mesh instance — never the asset.
    /// </summary>
    private static bool _warnedMeshNotReadable;

    private static void SmoothNormals(Mesh mesh)
    {
        mesh.RecalculateNormals();
        Vector3[] verts = mesh.vertices;
        Vector3[] normals = mesh.normals;
        if (verts.Length == 0 || normals.Length != verts.Length) return;

        // Weld vertices whose positions agree to ~0.001 units.
        var summed = new Dictionary<Vector3, Vector3>();
        var keys = new Vector3[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 k = new Vector3(
                Mathf.Round(verts[i].x * 1000f),
                Mathf.Round(verts[i].y * 1000f),
                Mathf.Round(verts[i].z * 1000f));
            keys[i] = k;
            summed.TryGetValue(k, out Vector3 sum);
            summed[k] = sum + normals[i];
        }

        for (int i = 0; i < verts.Length; i++)
            normals[i] = summed[keys[i]].normalized;

        mesh.normals = normals;
        mesh.RecalculateTangents();
    }

    private static GameObject SpawnReplacement(GameObject prefab, Transform originalChild, MeshRenderer originalRenderer)
    {
        // Parent to the same parent as the original (the bone)
        Transform parent = originalChild.parent;
        GameObject instance = UnityEngine.Object.Instantiate(prefab, parent);

        // Match the original's local transform, scaled up (FBX import scale)
        instance.transform.localPosition = originalChild.localPosition;
        instance.transform.localRotation = originalChild.localRotation * Quaternion.Euler(-90f, 180f, 0f);
        instance.transform.localScale = originalChild.localScale * 250f;

        Plugin.LogDebug($"[Gender] Spawned replacement: origChild localScale={originalChild.localScale}, lossyScale={originalChild.lossyScale}, instance localScale={instance.transform.localScale}, lossyScale={instance.transform.lossyScale}");

        // Smooth-shade the replacement so it matches vanilla shading. Our FBX exports with
        // flat (per-face) normals, which looks faceted next to the game's smooth bodies.
        // Requires the mesh to be CPU-readable: enable "Read/Write" on the FBX import (or bake
        // smooth normals at import) before rebuilding the gender bundle. When it's not readable
        // we skip rather than spam RecalculateNormals "Not allowed" errors.
        MeshFilter mf = instance.GetComponent<MeshFilter>() ?? instance.GetComponentInChildren<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            if (mf.sharedMesh.isReadable)
            {
                Mesh smoothed = UnityEngine.Object.Instantiate(mf.sharedMesh); // don't mutate the shared asset
                SmoothNormals(smoothed);
                mf.sharedMesh = smoothed;
            }
            else if (!_warnedMeshNotReadable)
            {
                _warnedMeshNotReadable = true;
                Plugin.LogWarning(
                    $"[Gender] Mesh '{mf.sharedMesh.name}' is not readable — cannot smooth normals at runtime. " +
                    "Enable Read/Write (or bake smooth normals) on the FBX import and rebuild the gender bundle.");
            }
        }

        // Copy materials from the original renderer to the new one
        MeshRenderer newRenderer = instance.GetComponent<MeshRenderer>();
        if (newRenderer == null)
            newRenderer = instance.GetComponentInChildren<MeshRenderer>();

        if (newRenderer != null && originalRenderer != null)
        {
            // Copy the original's materials array (preserves shader + textures)
            newRenderer.materials = originalRenderer.materials;

            // b1117: the jersey texture is applied by MeshRendererTexturer as a
            // MaterialPropertyBlock set with the INDEXED overload — SetPropertyBlock(block,
            // materialIndex). We must copy it with the same per-index overload; the non-indexed
            // GetPropertyBlock reads a different slot and comes back empty, leaving the
            // replacement untextured. Copy every material index to cover multi-material meshes.
            int blockCount = Mathf.Min(originalRenderer.sharedMaterials.Length, newRenderer.sharedMaterials.Length);
            for (int i = 0; i < blockCount; i++)
            {
                var block = new MaterialPropertyBlock();
                originalRenderer.GetPropertyBlock(block, i);
                newRenderer.SetPropertyBlock(block, i);
            }

            Plugin.LogDebug($"[Gender] Copied {originalRenderer.materials.Length} material(s) + property block from {originalRenderer.name} to {newRenderer.name}");
            foreach (var mat in newRenderer.materials)
            {
                Plugin.LogDebug($"[Gender]   Material: {mat.name}, Shader: {mat.shader.name}");
            }
        }

        // Set the layer to match the original
        instance.layer = originalChild.gameObject.layer;
        foreach (Transform child in instance.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = originalChild.gameObject.layer;

        return instance;
    }

    private static void DestroyForPlayer(ulong clientId)
    {
        if (spawnedTorsos.TryGetValue(clientId, out GameObject torso))
        {
            DestroyReplacement(torso);
            spawnedTorsos.Remove(clientId);
        }
        if (spawnedGroins.TryGetValue(clientId, out GameObject groin))
        {
            DestroyReplacement(groin);
            spawnedGroins.Remove(clientId);
        }
    }

    /// <summary>
    /// Comma-separated list of a transform's direct child names — used to diagnose
    /// hierarchy changes (e.g. a game update renaming the "torso"/"groin" child).
    /// </summary>
    private static string DescribeChildren(Transform parent)
    {
        if (parent == null) return "<null>";
        var names = new List<string>();
        for (int i = 0; i < parent.childCount; i++)
            names.Add(parent.GetChild(i).name);
        return string.Join(", ", names);
    }

    private static Transform FindChildByName(Transform parent, string childName)
    {
        if (parent == null) return null;

        for (int i = 0; i < parent.childCount; i++)
        {
            Transform child = parent.GetChild(i);
            if (child.name.Equals(childName, StringComparison.OrdinalIgnoreCase))
                return child;
        }
        return null;
    }

    public static void ClearCache()
    {
        // Destroy all spawned replacements
        foreach (var torso in spawnedTorsos.Values)
            DestroyReplacement(torso);
        foreach (var groin in spawnedGroins.Values)
            DestroyReplacement(groin);
        spawnedTorsos.Clear();
        spawnedGroins.Clear();
    }

    // A replacement owns a smoothed mesh copy (SpawnReplacement) that is not freed with
    // the GameObject. Its materials are NOT destroyed: they are the very instances of the
    // original torso/groin renderer (shared by the materials copy), which stays in use.
    private static void DestroyReplacement(GameObject replacement)
    {
        if (replacement == null) return;
        try
        {
            foreach (var mf in replacement.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh != null && mesh.name.EndsWith("(Clone)", StringComparison.Ordinal))
                    UnityEngine.Object.Destroy(mesh);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogDebug($"[Gender] Freeing replacement assets failed: {ex.Message}");
        }
        UnityEngine.Object.Destroy(replacement);
    }

    /// <summary>
    /// Full teardown for a runtime disable, called from SwapperManager.Destroy:
    /// destroys every replacement body and unloads the bundle. The vanilla torso/groin
    /// renderers hidden behind a female body are shown again by RuntimeRevert.RevertAll.
    /// Idempotent; Initialize() can run again afterwards.
    /// </summary>
    public static void Cleanup()
    {
        try { ClearCache(); }
        catch (Exception ex) { Plugin.LogError($"[Gender] Clearing replacements failed: {ex.Message}"); }

        if (genderBundle != null)
        {
            // Every instance is gone above, so the loaded assets can go too.
            genderBundle.Unload(true);
            genderBundle = null;
        }
        femaleTorsoPrefab = null;
        maleTorsoPrefab = null;
        femaleGroinPrefab = null;
        loadFailed = false;
        _warnedMeshNotReadable = false;
    }
}
