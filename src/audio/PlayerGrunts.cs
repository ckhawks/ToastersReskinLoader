using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Steamworks;
using ToasterReskinLoader.api;
using ToasterReskinLoader.core;
using UnityEngine;

namespace ToasterReskinLoader.audio;

internal static class PlayerGrunts
{
    private const string PresenceKey = "trl_grunt_semitones";
    private static readonly FieldInfo GruntSource = AccessTools.Field(typeof(PlayerBody), "gruntAudioSource");
    private static Coroutine refresh;
    private static AudioSource preview;
    private static bool published;

    internal static int Selection => GruntPitch.Clamp(Plugin.modSettings?.GruntPitchSemitones ?? 0);

    internal static void Initialize()
    {
        EventManager.Unsubscribe<PlayerSpawned>(OnPlayerSpawned);
        EventManager.Subscribe<PlayerSpawned>(OnPlayerSpawned);
        refresh ??= TickDriver.Runner.StartCoroutine(RefreshPresence());
    }

    internal static void Teardown()
    {
        EventManager.Unsubscribe<PlayerSpawned>(OnPlayerSpawned);
        if (refresh != null && TickDriver.Runner != null)
            TickDriver.Runner.StopCoroutine(refresh);
        refresh = null;
        if (preview != null)
        {
            preview.Stop();
            UnityEngine.Object.Destroy(preview);
        }
        preview = null;
        if (published && SteamManager.IsInitialized)
            SteamFriends.SetRichPresence(PresenceKey, "");
        published = false;
    }

    internal static void Select(int steps)
    {
        steps = GruntPitch.Clamp(steps);
        if (Plugin.modSettings.GruntPitchSemitones == steps) return;
        Plugin.modSettings.GruntPitchSemitones = steps;
        try { Plugin.modSettings.Save(); }
        catch (Exception e) { Plugin.LogWarning($"[Grunts] Could not save pitch: {e.Message}"); }
        if (PlayerRegistry.LocalPlayer != null) Publish();
    }

    private static void Publish()
    {
        try
        {
            if (!SteamManager.IsInitialized) return;
            if (SteamFriends.SetRichPresence(PresenceKey, GruntPitch.Encode(Selection)))
                published = Selection != 0;
        }
        catch (Exception e)
        {
            Plugin.LogWarning($"[Grunts] Could not share pitch: {e.Message}");
        }
    }

    private static bool TrySteamId(string id, out CSteamID steamId)
    {
        steamId = default;
        if (!ulong.TryParse(id, out ulong raw)) return false;
        steamId = new CSteamID(raw);
        return steamId.IsValid() && steamId.BIndividualAccount();
    }

    private static void OnPlayerSpawned(PlayerSpawned message) => Sync(message.Player);

    private static void Sync(Player player)
    {
        if (player == null || player.IsReplay || player.IsBot || !SteamManager.IsInitialized) return;
        if (player.IsLocalPlayer)
            Publish();
        else if (TrySteamId(player.SteamId, out var id))
            SteamFriends.RequestFriendRichPresence(id);
    }

    // Steam pushes friends' changes. Request other players on join and occasionally
    // during play so a mid-match change also reaches non-friends and late joiners.
    private static IEnumerator RefreshPresence()
    {
        var delay = new WaitForSecondsRealtime(30);
        while (true)
        {
            try
            {
                if (SteamManager.IsInitialized && PlayerRegistry.LocalPlayer != null)
                    foreach (var player in PlayerRegistry.GetPlayers())
                        Sync(player);
            }
            catch (Exception e)
            {
                Plugin.LogWarning($"[Grunts] Presence refresh failed: {e.Message}");
            }
            yield return delay;
        }
    }

    // The synchronized audio for skates, sticks and other impacts uses the same RPC.
    // Match the actual PlayerBody field rather than inferring ownership from a clip name.
    internal static float PlaybackPitch(float original, SynchronizedAudio sound)
    {
        try
        {
            var body = sound.GetComponentInParent<PlayerBody>(includeInactive: true);
            if (body == null || (GruntSource?.GetValue(body) as SynchronizedAudio) != sound)
                return original;
            var player = body.Player;
            if (player == null || player.IsBot) return original;
            if (player.IsLocalPlayer || AppearanceAPI.IsReplayOfLocalPlayer(player))
                return GruntPitch.Apply(original, Selection);
            if (SteamManager.IsInitialized && TrySteamId(AppearanceAPI.ResolveSteamIdForPlayer(player), out var id))
                return GruntPitch.Apply(original, GruntPitch.Decode(SteamFriends.GetFriendRichPresence(id, PresenceKey)));
        }
        catch (Exception e)
        {
            Plugin.LogWarning($"[Grunts] Could not resolve pitch: {e.Message}");
        }
        return original;
    }

    internal static bool Preview(int steps)
    {
        if (preview == null || preview.clip == null)
        {
            // The locker room has both body prefabs loaded even before joining a game.
            // Use their default clip consistently so consecutive auditions are comparable.
            if (TickDriver.Runner == null) return false;
            foreach (var body in Resources.FindObjectsOfTypeAll<PlayerBody>())
            {
                if (body.gameObject.scene.IsValid()) continue;
                var grunt = GruntSource?.GetValue(body) as SynchronizedAudio;
                if (grunt == null || !grunt.TryGetComponent<AudioSource>(out var template) || template.clip == null)
                    continue;
                if (preview == null) preview = TickDriver.Runner.gameObject.AddComponent<AudioSource>();
                preview.playOnAwake = false;
                preview.spatialBlend = 0;
                preview.outputAudioMixerGroup = template.outputAudioMixerGroup;
                preview.volume = 0.65f;
                preview.clip = template.clip;
                break;
            }
        }
        if (preview == null || preview.clip == null) return false;
        preview.Stop();
        preview.pitch = GruntPitch.Apply(1f, steps);
        preview.Play();
        return true;
    }
}
