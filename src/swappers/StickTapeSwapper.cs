using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace ToasterReskinLoader.swappers;

// Stick tape on b1676+. The game no longer models tape: each StickMesh has a shaft and a
// blade TapeRenderer that winds a TapePattern (a list of TapeLayers) around the stick in
// code. A layer's colour is baked into the wound mesh's vertex colours, and its material
// (the "Stick Tape Cloth" Tape shader) multiplies _Texture by that colour. UVs are in
// tape-strip space: U runs along the strip, one unit per tape width, V across it.
//
// TRL keeps the vanilla tape's shape (spiral, knob, end wraps) and only changes its look:
//   "RGB"      — every layer recoloured to one colour, vanilla material.
//   "Textured" — every layer's material copied with _Texture swapped for the reskin's
//                tile, and its colour set to white so the tile shows as authored.
// Multi-colour laps and shape settings are deliberately left to the game's own tapes.
//
// The override is stored per TapeRenderer and applied in a prefix on SetPattern, so it
// survives the game re-setting the tape (locker room edits, respawns).
public static class StickTapeSwapper
{
    public const string TapeReskinType = "tape";

    private const string TextureProperty = "_Texture";

    private static readonly Color32 White = new Color32(255, 255, 255, 255);

    private static readonly AccessTools.FieldRef<TapeRenderer, TapePattern> PatternField =
        AccessTools.FieldRefAccess<TapeRenderer, TapePattern>("pattern");

    // TapeMeshCache keeps one mesh per (placement, winding, pattern) forever. RGB patterns are
    // rebuilt on every colour change, so their meshes are purged once no renderer uses them.
    private static readonly System.Reflection.FieldInfo MeshCacheField =
        AccessTools.Field(typeof(TapeMeshCache), "meshes");

    private readonly struct TapeOverride
    {
        public TapeOverride(string mode, ReskinRegistry.ReskinEntry entry, Color32 color)
        {
            Mode = mode;
            Entry = entry;
            Color = color;
        }

        public string Mode { get; }
        public ReskinRegistry.ReskinEntry Entry { get; }
        public Color32 Color { get; }
    }

    // The game's own pattern for each renderer, as last set by the game.
    private static readonly Dictionary<TapeRenderer, TapePattern> VanillaPatterns = new();
    private static readonly Dictionary<TapeRenderer, TapeOverride> Overrides = new();
    // The pattern TRL built for each overridden renderer.
    private static readonly Dictionary<TapeRenderer, TapePattern> AppliedPatterns = new();
    private static readonly HashSet<TapePattern> OwnPatterns = new();

    private static readonly Dictionary<(TapePattern, string), TapePattern> TexturedPatterns = new();
    private static readonly Dictionary<(Material, string), Material> TexturedMaterials = new();

    // Called when the locker room loads.
    public static void ClearTapeCache()
    {
        foreach (var renderer in VanillaPatterns.Keys.Where(r => r == null).ToList())
        {
            VanillaPatterns.Remove(renderer);
            Overrides.Remove(renderer);
            AppliedPatterns.Remove(renderer);
        }
    }

    /// <summary>
    /// Runtime disable. Puts every tape renderer TRL has touched back on the pattern the
    /// game last gave it, then frees TRL's patterns, their wound meshes and the textured
    /// tape materials. Run after Harmony is unpatched so the SetPattern prefix can't
    /// re-apply an override. Idempotent.
    /// </summary>
    public static void Teardown()
    {
        Overrides.Clear();

        foreach (var kv in VanillaPatterns)
        {
            try
            {
                if (kv.Key == null) continue;
                var vanilla = kv.Value;
                if (vanilla != null && OwnPatterns.Contains(vanilla)) vanilla = null;
                kv.Key.SetPattern(vanilla);
            }
            catch (Exception e)
            {
                Plugin.LogError($"Failed to restore tape on renderer: {e.Message}");
            }
        }

        var owned = OwnPatterns.ToList();
        VanillaPatterns.Clear();
        AppliedPatterns.Clear();
        TexturedPatterns.Clear();

        // Wound meshes of our patterns live in the game's TapeMeshCache forever unless
        // removed; nothing references them once the renderers above were re-wound.
        try
        {
            if (MeshCacheField?.GetValue(null) is System.Collections.IDictionary meshes)
            {
                var ownedSet = new HashSet<TapePattern>(owned);
                foreach (var key in meshes.Keys.Cast<object>().ToList())
                {
                    if (Traverse.Create(key).Field("Item3").GetValue() is not TapePattern p || !ownedSet.Contains(p))
                        continue;
                    if (meshes[key] is TapeMesh tapeMesh && tapeMesh.Mesh != null)
                        UnityEngine.Object.Destroy(tapeMesh.Mesh);
                    meshes.Remove(key);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to purge TRL tape meshes: {e.Message}");
        }

        foreach (var pattern in owned)
            if (pattern != null) UnityEngine.Object.Destroy(pattern);
        OwnPatterns.Clear();

        foreach (var material in TexturedMaterials.Values)
            if (material != null) UnityEngine.Object.Destroy(material);
        TexturedMaterials.Clear();

        loggedNoVanillaTape = false;
    }

    [HarmonyPatch(typeof(TapeRenderer), nameof(TapeRenderer.SetPattern))]
    private static class TapeRendererSetPatternPatch
    {
        [HarmonyPrefix]
        private static void Prefix(TapeRenderer __instance, ref TapePattern pattern)
        {
            if (pattern != null && OwnPatterns.Contains(pattern)) return;

            VanillaPatterns[__instance] = pattern;
            if (!Overrides.TryGetValue(__instance, out var tapeOverride)) return;

            try
            {
                var shape = GetShapePattern(__instance, pattern);
                if (shape == null) return;
                pattern = BuildPattern(__instance, shape, tapeOverride) ?? pattern;
            }
            catch (Exception e)
            {
                Plugin.LogError($"Failed to apply tape override on {__instance.name}: {e}");
            }
        }
    }

    // A player with no tape equipped (item -1, the b1676 default) has no pattern on the
    // renderer, so there is no shape to restyle and TRL tape would silently show nothing.
    // Fall back to a stock cloth tape's shape for that part of the stick.
    private const string FallbackTapeName = "White Cloth";

    private static TapePattern GetShapePattern(TapeRenderer renderer, TapePattern vanilla)
    {
        if (vanilla != null) return vanilla;

        var stickMesh = renderer.GetComponentInParent<StickMesh>(true);
        if (stickMesh == null) return null;

        bool isShaft = renderer == stickMesh.ShaftTapeRenderer;
        var patterns = stickMesh.Tapes
            .Where(tape => tape.IsDrawable)
            .Select(tape => isShaft ? tape.ShaftPattern : tape.BladePattern)
            .ToList();
        return patterns.FirstOrDefault(p => p.name.StartsWith(FallbackTapeName, StringComparison.Ordinal))
            ?? patterns.FirstOrDefault();
    }

    private static TapePattern BuildPattern(TapeRenderer renderer, TapePattern vanilla, TapeOverride tapeOverride)
    {
        switch (tapeOverride.Mode)
        {
            case "RGB":
                return TrackApplied(renderer, CreatePattern(vanilla, layer => CopyLayer(layer, layer.Material, tapeOverride.Color)));

            case "Textured":
                var entry = tapeOverride.Entry;
                if (entry?.Path == null || entry.Type != TapeReskinType) return null;
                if (!TexturedPatterns.TryGetValue((vanilla, entry.Path), out var textured) || textured == null)
                {
                    Texture texture = TextureManager.GetTexture(entry);
                    if (texture == null) return null;
                    textured = CreatePattern(vanilla, layer => CopyLayer(layer, GetTexturedMaterial(layer.Material, entry.Path, texture), White));
                    TexturedPatterns[(vanilla, entry.Path)] = textured;
                }
                return TrackApplied(renderer, textured);

            default:
                return null;
        }
    }

    private static TapePattern CreatePattern(TapePattern vanilla, Func<TapeLayer, TapeLayer> transform)
    {
        var pattern = TapePattern.Create(vanilla.Layers.Select(transform));
        pattern.name = $"{vanilla.name} (TRL)";
        OwnPatterns.Add(pattern);
        return pattern;
    }

    private static TapeLayer CopyLayer(TapeLayer source, Material material, Color32 color) => new TapeLayer
    {
        CoversWholeObject = source.CoversWholeObject,
        Position = source.Position,
        WrapCount = source.WrapCount,
        TurnCount = source.TurnCount,
        Material = material,
        Colors = new List<Color32> { color },
        Width = source.Width,
        Thickness = source.Thickness,
        Spacing = source.Spacing,
        Angle = source.Angle,
    };

    private static Material GetTexturedMaterial(Material source, string texturePath, Texture texture)
    {
        if (TexturedMaterials.TryGetValue((source, texturePath), out var cached) && cached != null)
            return cached;

        var material = new Material(source) { name = $"{source.name} (TRL)" };
        material.SetTexture(TextureProperty, texture);
        TexturedMaterials[(source, texturePath)] = material;
        return material;
    }

    private static TapePattern TrackApplied(TapeRenderer renderer, TapePattern pattern)
    {
        AppliedPatterns.TryGetValue(renderer, out var previous);
        AppliedPatterns[renderer] = pattern;
        ReleaseIfUnused(previous);
        return pattern;
    }

    // Only RGB patterns are disposable; textured ones are cached per (vanilla, texture).
    private static void ReleaseIfUnused(TapePattern pattern)
    {
        if (pattern == null || TexturedPatterns.ContainsValue(pattern)) return;
        if (AppliedPatterns.ContainsValue(pattern)) return;

        OwnPatterns.Remove(pattern);
        if (MeshCacheField?.GetValue(null) is not System.Collections.IDictionary meshes) return;
        foreach (var key in meshes.Keys.Cast<object>().ToList())
        {
            if (!ReferenceEquals(Traverse.Create(key).Field("Item3").GetValue(), pattern)) continue;
            if (meshes[key] is TapeMesh tapeMesh && tapeMesh.Mesh != null)
                UnityEngine.Object.Destroy(tapeMesh.Mesh);
            meshes.Remove(key);
        }
        UnityEngine.Object.Destroy(pattern);
    }

    private static void Apply(TapeRenderer renderer, string mode, ReskinRegistry.ReskinEntry entry, Color color)
    {
        if (renderer == null) return;

        if (!VanillaPatterns.TryGetValue(renderer, out var vanilla))
        {
            vanilla = PatternField(renderer);
            if (vanilla != null && OwnPatterns.Contains(vanilla)) return;
            VanillaPatterns[renderer] = vanilla;
        }

        if (mode is "RGB" or "Textured")
        {
            Overrides[renderer] = new TapeOverride(mode, entry, color);
        }
        else
        {
            Overrides.Remove(renderer);
            if (AppliedPatterns.TryGetValue(renderer, out var previous))
            {
                AppliedPatterns.Remove(renderer);
                ReleaseIfUnused(previous);
            }
        }

        renderer.SetPattern(vanilla);
    }

    /// <summary>
    /// Resolves the tape profile settings (mode, texture entry, color) for a given team, role, and tape part.
    /// </summary>
    private static (string mode, ReskinRegistry.ReskinEntry entry, Color color) GetTapeSettings(
        PlayerTeam team, PlayerRole role, string tapePart)
    {
        TeamLook look = TeamLooks.For(team);
        if (!TeamLooks.IsSide(team)) return ("Unchanged", null, Color.white);

        if (role == PlayerRole.Goalie)
        {
            return tapePart == "shaft"
                ? (look.GoalieShaftTapeMode ?? "Unchanged", look.GoalieShaftTape, look.GoalieShaftTapeColor)
                : (look.GoalieBladeTapeMode ?? "Unchanged", look.GoalieBladeTape, look.GoalieBladeTapeColor);
        }

        return tapePart == "shaft"
            ? (look.SkaterShaftTapeMode ?? "Unchanged", look.SkaterShaftTape, look.SkaterShaftTapeColor)
            : (look.SkaterBladeTapeMode ?? "Unchanged", look.SkaterBladeTape, look.SkaterBladeTapeColor);
    }

    public const string OwnershipRequirement = "Own at least one tape in Puck to use TRL tapes.";

    // TRL tape is only for players who own at least one tape in the game, so the game's own
    // tapes keep their value. With the shop catalog loaded this counts supporter and holiday
    // access rules too; before that, only owned copies.
    public static bool OwnsAnyVanillaTape()
    {
        var data = GlobalStateManager.PlayerState.PlayerData;
        if (data == null) return false;

        var tapes = ItemManager.GetItemsBySubcategory(AppearanceSubcategory.StickShaftTapes);
        if (tapes.Any(item => item.id != -1 && ItemManager.IsItemOwned(item, data))) return true;

        if (data.items == null) return false;
        var stickMesh = UnityEngine.Object.FindAnyObjectByType<StickMesh>(FindObjectsInactive.Include);
        if (stickMesh == null) return false;
        var tapeIds = new HashSet<int>(stickMesh.Tapes.Select(tape => tape.ID));
        return data.items.Any(item => tapeIds.Contains(item.itemId));
    }

    private static bool loggedNoVanillaTape;

    private static void ApplyToStickMesh(StickMesh stickMesh, PlayerTeam team, PlayerRole role)
    {
        var (bladeMode, bladeEntry, bladeColor) = GetTapeSettings(team, role, "blade");
        var (shaftMode, shaftEntry, shaftColor) = GetTapeSettings(team, role, "shaft");

        bool wantsTape = bladeMode != "Unchanged" || shaftMode != "Unchanged";
        if (wantsTape && !OwnsAnyVanillaTape())
        {
            if (!loggedNoVanillaTape)
            {
                loggedNoVanillaTape = true;
                Plugin.Log($"TRL tape skipped: {OwnershipRequirement}");
            }
            bladeMode = "Unchanged";
            shaftMode = "Unchanged";
        }

        Apply(stickMesh.BladeTapeRenderer, bladeMode, bladeEntry, bladeColor);
        Apply(stickMesh.ShaftTapeRenderer, shaftMode, shaftEntry, shaftColor);
    }

    // Set tape customization for personal player's stick only
    public static void SetStickTapeForPlayer(Stick stick)
    {
        try
        {
            if (stick?.StickMesh == null || stick.Player == null) return;

            PlayerTeam team = stick.Player.Team;
            if (team is not (PlayerTeam.Blue or PlayerTeam.Red)) return;

            ApplyToStickMesh(stick.StickMesh, team, stick.Player.Role);
            Plugin.LogDebug($"Applied tape customization for {stick.Player.Username}");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Error setting stick tape: {ex.Message}");
        }
    }

    /// <summary>
    /// Applies tape customization to a standalone StickMesh (e.g. locker room preview).
    /// </summary>
    public static void ApplyTapeToStickMesh(StickMesh stickMesh, PlayerTeam team, PlayerRole role)
    {
        try
        {
            if (stickMesh == null) return;
            ApplyToStickMesh(stickMesh, team, role);
            Plugin.LogDebug($"Applied locker room tape customization for {team} {role}");
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Error applying tape to locker room stick: {ex.Message}");
        }
    }

    private static Stick GetLocalPlayerStick()
    {
        try
        {
            Player localPlayer = PlayerRegistry.LocalPlayer;
            if (localPlayer?.Stick != null && localPlayer.PlayerBody?.PlayerMesh != null)
                return localPlayer.Stick;
        }
        catch (Exception ex)
        {
            Plugin.LogDebug($"Error getting local player stick: {ex.Message}");
        }

        return null;
    }

    // Update handlers for UI callbacks - apply changes to local player's stick if in game
    public static void OnBlueSkaterTapeChanged() => ApplyToLocalStick(PlayerTeam.Blue, PlayerRole.Attacker);

    public static void OnRedSkaterTapeChanged() => ApplyToLocalStick(PlayerTeam.Red, PlayerRole.Attacker);

    public static void OnBlueGoalieTapeChanged() => ApplyToLocalStick(PlayerTeam.Blue, PlayerRole.Goalie);

    public static void OnRedGoalieTapeChanged() => ApplyToLocalStick(PlayerTeam.Red, PlayerRole.Goalie);

    private static void ApplyToLocalStick(PlayerTeam lookSlot, PlayerRole role)
    {
        var stick = GetLocalPlayerStick();
        if (stick == null || !TeamLooks.IsSide(stick.Player.Team)) return;
        if (TeamLooks.SlotFor(stick.Player.Team) == lookSlot && stick.Player.Role == role)
            SetStickTapeForPlayer(stick);
    }

    public static void RefreshLocalTapes()
    {
        try
        {
            var local = PlayerRegistry.LocalPlayer;
            if (local == null) return;
            foreach (var player in PlayerRegistry.GetPlayers())
            {
                if (player == null || player.Stick == null) continue;
                bool isReplayLocal = player.IsReplay &&
                    local.OwnerClientId == player.OwnerClientId - 1337UL;
                if (!player.IsLocalPlayer && !isReplayLocal) continue;
                SetStickTapeForPlayer(player.Stick);
            }
        }
        catch (Exception e)
        {
            Plugin.LogDebug($"RefreshLocalTapes error: {e.Message}");
        }
    }
}
