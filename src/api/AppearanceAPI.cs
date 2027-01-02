using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Steamworks;
using ToasterReskinLoader.swappers;
using ToasterReskinLoader.ui.sections;
using UnityEngine;
using UnityEngine.Networking;

namespace ToasterReskinLoader.api;

/// <summary>
/// HTTP client for the puckstats player appearance API.
/// Handles Steam ticket auth for POSTs and batch GETs for other players.
/// </summary>
public static class AppearanceAPI
{
    private const string BASE_URL = "https://puckstats.io";
    private const float DEBOUNCE_DELAY = 2f;

    private static MonoBehaviour coroutineRunner;
    private static Coroutine pendingPost;
    private static AppearancePayload pendingPayload;
    private static Coroutine heartbeatCoroutine;
    private static Coroutine timeTrackingCoroutine;

    /// <summary>
    /// True once we've gotten at least one successful response from the backend.
    /// Starts null (unknown), set to true/false after the first fetch attempt completes.
    /// </summary>
    public static bool? BackendReachable { get; private set; }

    // Steam ticket — fetched once at init, reused for all POSTs.
    // Requesting a ticket fires a global Steamworks callback that the game's
    // BackendManagerController also listens on, causing a re-auth + UI reset.
    // By caching the ticket we only trigger that once.
    private static string cachedTicket;
    private static bool ticketRequested;
    private static HAuthTicket requestedHandle = HAuthTicket.Invalid;
    private static Callback<GetTicketForWebApiResponse_t> ticketCallback;

    // Shared with UsageAnalyticsAPI so it can ride this class's single Steam ticket +
    // coroutine runner instead of requesting its own (which would re-fire the global
    // Steamworks auth callback). See UsageAnalyticsAPI.
    internal static MonoBehaviour Runner => coroutineRunner;
    internal static string CachedTicket => cachedTicket;
    internal static string BaseUrl => BASE_URL;

    public static void Initialize(MonoBehaviour runner)
    {
        coroutineRunner = runner;
        ticketCallback = Callback<GetTicketForWebApiResponse_t>.Create(OnGetTicketForWebApiResponse);

        // Request the ticket immediately so it's ready before the first POST
        RequestTicket();

        // Fetch the local player's saved appearance and unlocks from the server
        FetchLocalPlayerAppearance();
        FetchLocalPlayerUnlocks();

        // Start the XP heartbeat loop and time tracking
        heartbeatCoroutine = coroutineRunner.StartCoroutine(HeartbeatLoop());
        timeTrackingCoroutine = coroutineRunner.StartCoroutine(TimeTrackingLoop());
    }

    public static void Cleanup()
    {
        // Retire every coroutine still in flight (fetches, redeems): each checks the epoch
        // after its request returns and bails instead of applying appearances or firing
        // callbacks into a disabled plugin. The runner is the game's UIManager, so its
        // coroutines can't simply all be stopped.
        epoch++;

        if (coroutineRunner != null)
        {
            try
            {
                if (heartbeatCoroutine != null)
                    coroutineRunner.StopCoroutine(heartbeatCoroutine);
                if (timeTrackingCoroutine != null)
                    coroutineRunner.StopCoroutine(timeTrackingCoroutine);
                // A change made inside the debounce window is not uploaded; it is still in
                // the local profile and goes up with the next change after re-enable.
                if (pendingPost != null)
                    coroutineRunner.StopCoroutine(pendingPost);
            }
            catch (Exception e)
            {
                Plugin.LogError($"[AppearanceAPI] Stopping coroutines failed: {e.Message}");
            }
        }
        try { UsageAnalyticsAPI.Cleanup(); } // stop its pending debounce while our runner is still set
        catch (Exception e) { Plugin.LogError($"[AppearanceAPI] UsageAnalyticsAPI cleanup failed: {e.Message}"); }
        heartbeatCoroutine = null;
        timeTrackingCoroutine = null;
        pendingPost = null;
        pendingPayload = null;
        ticketCallback?.Dispose();
        ticketCallback = null;
        coroutineRunner = null;
        // The cached ticket is kept: requesting a new one fires the global Steamworks
        // callback that makes the game re-authenticate and reset its UI (see above), so a
        // re-enable reuses it. Only an outstanding request with no answer is forgotten.
        ticketRequested = cachedTicket != null;
        BackendReachable = null;

        // Per-session caches; the next Initialize fetches them again.
        appearanceCache.Clear();
        requestedIds.Clear();
        initialFetchDone = false;
        inGameSeconds = 0f;
        inWarmupSeconds = 0f;
        inMenuSeconds = 0f;
        inputCount = 0;
    }

    // Bumped by Cleanup. Coroutines capture it at start and drop their result when it has
    // moved on, so a request that lands after the plugin was disabled changes nothing.
    private static int epoch;

    /// <summary>
    /// Queue a debounced POST of the player's appearance.
    /// Resets the timer each time it's called — only fires after DEBOUNCE_DELAY seconds of no changes.
    /// </summary>
    public static void QueuePostAppearance(int bodyType, Color skinTone, Color hairColor, int hatId, int hat2Id, int hairId)
    {
        if (coroutineRunner == null) return;

        pendingPayload = new AppearancePayload
        {
            body_type = bodyType,
            skin_tone = new ColorPayload { r = skinTone.r, g = skinTone.g, b = skinTone.b },
            hair_color = new ColorPayload { r = hairColor.r, g = hairColor.g, b = hairColor.b },
            hat_id = hatId,
            hat2_id = hat2Id,
            hair_id = hairId,
        };

        // Reset debounce timer
        if (pendingPost != null)
            coroutineRunner.StopCoroutine(pendingPost);

        pendingPost = coroutineRunner.StartCoroutine(DebouncedPost());
    }

    private static IEnumerator DebouncedPost()
    {
        int startEpoch = epoch;
        yield return new WaitForSeconds(DEBOUNCE_DELAY);
        if (startEpoch != epoch) yield break;

        var payload = pendingPayload;
        pendingPost = null;

        if (payload == null) yield break;

        yield return WaitForTicket();

        if (cachedTicket == null)
        {
            Plugin.LogError("[AppearanceAPI] No Steam ticket available");
            yield break;
        }

        payload.ticket = cachedTicket;
        string json = JsonConvert.SerializeObject(payload);

        using var request = new UnityWebRequest($"{BASE_URL}/api/appearance", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            if (request.responseCode == 403)
                Plugin.LogWarning($"[AppearanceAPI] POST rejected: {request.downloadHandler?.text}");
            else
                Plugin.LogError($"[AppearanceAPI] POST failed: {request.error} - {request.downloadHandler?.text}");
        }
        else
        {
            Plugin.LogDebug("[AppearanceAPI] Appearance saved successfully");
        }
    }

    /// <summary>
    /// Batch-GET appearances for a list of steam IDs.
    /// Calls onComplete with a dictionary of steamId -> AppearanceData (null = use defaults).
    /// </summary>
    public static void GetAppearances(List<string> steamIds, Action<Dictionary<string, AppearanceData>> onComplete)
    {
        if (coroutineRunner == null || steamIds == null || steamIds.Count == 0)
        {
            onComplete?.Invoke(new Dictionary<string, AppearanceData>());
            return;
        }

        coroutineRunner.StartCoroutine(GetAppearancesCoroutine(steamIds, onComplete));
    }

    private static IEnumerator GetAppearancesCoroutine(List<string> steamIds, Action<Dictionary<string, AppearanceData>> onComplete)
    {
        int startEpoch = epoch;
        string ids = string.Join(",", steamIds);
        string url = $"{BASE_URL}/api/appearance?steamIds={ids}";

        using var request = UnityWebRequest.Get(url);
        yield return request.SendWebRequest();

        if (startEpoch != epoch) yield break;

        var result = new Dictionary<string, AppearanceData>();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Plugin.LogError($"[AppearanceAPI] GET failed: {request.error}");
            if (BackendReachable == null) BackendReachable = false;
            onComplete?.Invoke(result);
            yield break;
        }

        BackendReachable = true;

        try
        {
            string json = request.downloadHandler.text;
            var parsed = JObject.Parse(json);

            foreach (var kvp in parsed)
            {
                if (kvp.Value == null || kvp.Value.Type == JTokenType.Null)
                {
                    result[kvp.Key] = null;
                    continue;
                }

                var obj = (JObject)kvp.Value;
                var skinTone = (JObject)obj["skin_tone"];
                var hairColor = (JObject)obj["hair_color"];

                result[kvp.Key] = new AppearanceData
                {
                    bodyType = (int)obj["body_type"],
                    skinTone = new Color(
                        (float)skinTone["r"],
                        (float)skinTone["g"],
                        (float)skinTone["b"]
                    ),
                    hairColor = new Color(
                        (float)hairColor["r"],
                        (float)hairColor["g"],
                        (float)hairColor["b"]
                    ),
                    hatId = (int)obj["hat_id"],
                    // Absent from servers that predate the second slot
                    hat2Id = (int?)obj["hat2_id"] ?? 0,
                    hairId = (int)obj["hair_id"],
                    // Absent unless the player has an active ban and the admin kill switch is on
                    dunce = (bool?)obj["dunce"] ?? false,
                };
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Failed to parse response: {e.Message}");
        }

        onComplete?.Invoke(result);
    }

    private static void RequestTicket()
    {
        if (ticketRequested || cachedTicket != null) return;
        if (!SteamManager.IsInitialized) return;

        ticketRequested = true;
        Plugin.LogDebug("[AppearanceAPI] Requesting Steam ticket...");
        requestedHandle = SteamUser.GetAuthTicketForWebApi("puckstats");
    }

    // Waits up to 10 seconds for the ticket. CachedTicket is still null afterwards if it never came.
    internal static IEnumerator WaitForTicket()
    {
        float elapsed = 0f;
        while (cachedTicket == null && elapsed < 10f)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }
    }

    private static void OnGetTicketForWebApiResponse(GetTicketForWebApiResponse_t response)
    {
        // Every ticket response lands here, including the game's own login ticket.
        // Take only the one we asked for.
        if (cachedTicket != null) return;
        if (requestedHandle == HAuthTicket.Invalid || response.m_hAuthTicket != requestedHandle) return;
        if (response.m_eResult != EResult.k_EResultOK) return;

        string ticket = BitConverter.ToString(response.m_rgubTicket, 0, (int)response.m_cubTicket)
            .Replace("-", string.Empty);

        cachedTicket = ticket;
        Plugin.LogDebug("[AppearanceAPI] Steam ticket cached");
    }

    // ==================== LOCAL PLAYER APPEARANCE ====================

    /// <summary>
    /// Fetches the local player's saved appearance from the server on startup.
    /// Updates PlayerCustomizationSection state and the locker room preview.
    /// </summary>
    private static void FetchLocalPlayerAppearance()
    {
        if (!SteamManager.IsInitialized) return;

        string localSteamId = SteamUser.GetSteamID().ToString();
        if (string.IsNullOrEmpty(localSteamId)) return;

        Plugin.Log($"[AppearanceAPI] Fetching local player appearance ({localSteamId})...");

        GetAppearances(new List<string> { localSteamId }, results =>
        {
            if (results.TryGetValue(localSteamId, out var data) && data != null)
            {
                Plugin.Log("[AppearanceAPI] Loaded saved appearance from server");
                OnLocalAppearanceLoaded?.Invoke(data);
            }
            else
            {
                Plugin.Log("[AppearanceAPI] No saved appearance found, using defaults");
            }
        });
    }

    /// <summary>
    /// Event fired when the local player's appearance is loaded from the server.
    /// PlayerCustomizationSection subscribes to this to update its state.
    /// </summary>
    public static event Action<AppearanceData> OnLocalAppearanceLoaded;

    // ==================== CLIENT-SIDE APPEARANCE CACHE ====================

    // Cache of fetched appearances by steam ID (persists across spawns within a session)
    private static readonly Dictionary<string, AppearanceData> appearanceCache = new();
    // Steam IDs we've already requested (to avoid duplicate fetches)
    private static readonly HashSet<string> requestedIds = new();
    // Whether we've done the initial bulk fetch for the current server.
    // Tracked for planned use; currently written but not yet read.
#pragma warning disable CS0414
    private static bool initialFetchDone;
#pragma warning restore CS0414

    /// <summary>
    /// Called when joining a server. Collects all player steam IDs and fetches their appearances.
    /// </summary>
    public static void FetchAllPlayersOnServer()
    {
        if (coroutineRunner == null) return;

        var steamIds = CollectAllPlayerSteamIds();
        if (steamIds.Count == 0) return;

        Plugin.Log($"[AppearanceAPI] Fetching appearances for {steamIds.Count} players...");
        initialFetchDone = true;

        // Mark all as requested
        foreach (var id in steamIds)
            requestedIds.Add(id);

        GetAppearances(steamIds, results =>
        {
            foreach (var kvp in results)
            {
                if (kvp.Value != null)
                    appearanceCache[kvp.Key] = kvp.Value;
            }
            Plugin.Log($"[AppearanceAPI] Cached {appearanceCache.Count} player appearances");

            // Apply to any already-spawned players
            ReapplyAllAppearances();
        });
    }

    /// <summary>
    /// Called when a player disconnects. Clears their cached appearance so it
    /// will be re-fetched if they rejoin (they may have changed it while away).
    /// </summary>
    public static void OnPlayerLeft(string steamId)
    {
        if (string.IsNullOrEmpty(steamId)) return;
        appearanceCache.Remove(steamId);
        requestedIds.Remove(steamId);
    }

    /// <summary>
    /// Checks if the given player is a replay clone of the local player.
    /// Replay players have their OwnerClientId offset by 1337 from the original.
    /// </summary>
    internal static bool IsReplayOfLocalPlayer(Player player)
    {
        if (!player.IsReplay) return false;
        var local = PlayerRegistry.LocalPlayer;
        return local != null && local.OwnerClientId == player.OwnerClientId - 1337UL;
    }

    /// <summary>
    /// Resolves the SteamId to use for appearance lookups.
    /// For replay players, finds the original player via the clientId - 1337 offset.
    /// </summary>
    internal static string ResolveSteamIdForPlayer(Player player)
    {
        if (!player.IsReplay)
            return player.SteamId;

        // Find the original player whose clientId matches (replay clientId - 1337)
        ulong originalClientId = player.OwnerClientId - 1337UL;
        try
        {
            foreach (var team in new[] { PlayerTeam.Blue, PlayerTeam.Red })
            {
                var players = PlayerRegistry.GetPlayersByTeam(team);
                foreach (var p in players)
                {
                    if (!p.IsReplay && p.OwnerClientId == originalClientId)
                        return p.SteamId;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error resolving replay SteamId: {e.Message}");
        }
        return player.SteamId;
    }

    /// <summary>
    /// Called when a new player spawns. If we don't have their appearance cached, fetch it.
    /// </summary>
    /// <summary>
    /// Called when a player's stick is ready. Attaches stick-based apparel
    /// if the player has a cached appearance with a stick item.
    /// </summary>
    public static void OnStickReady(Player player)
    {
        if (player == null) return;

        // For the local player (or their replay clone), use their selected hats
        if (player.IsLocalPlayer || IsReplayOfLocalPlayer(player))
        {
            for (int slot = 0; slot < HatSwapper.SLOT_COUNT; slot++)
                AttachIfStickItem(player, PlayerCustomizationSection.SelectedHatInSlot(slot), slot);
            return;
        }

        string steamId = ResolveSteamIdForPlayer(player);
        if (appearanceCache.TryGetValue(steamId, out var data) && data != null)
        {
            if (Plugin.modSettings.ShowPersonalization && Plugin.modSettings.ShowOtherPlayersHats)
            {
                for (int slot = 0; slot < HatSwapper.SLOT_COUNT; slot++)
                    AttachIfStickItem(player, data.HatInSlot(slot), slot);
            }
        }
    }

    private static void AttachIfStickItem(Player player, int hatId, int slot)
    {
        if (hatId <= 0) return;
        var hatDef = HatSwapper.AllHats.Find(h => h.Id == hatId);
        if (hatDef.AttachToStick)
            HatSwapper.AttachToPlayer(player, hatId, slot);
    }

    public static void OnPlayerSpawned(Player player)
    {
        if (player == null || player.IsLocalPlayer) return;

        // Replay of the local player — apply local appearance directly
        if (IsReplayOfLocalPlayer(player))
        {
            ApplyLocalAppearanceToPlayer(player);
            return;
        }

        string steamId = ResolveSteamIdForPlayer(player);
        if (string.IsNullOrEmpty(steamId)) return;

        // If already cached, apply immediately
        if (appearanceCache.TryGetValue(steamId, out var cached))
        {
            ApplyAppearanceToPlayer(player, cached);
            return;
        }

        // If already requested, skip
        if (!requestedIds.Add(steamId)) return;

        // Fetch from API
        Plugin.LogDebug($"[AppearanceAPI] Fetching appearance for new player {steamId}");
        GetAppearances(new List<string> { steamId }, results =>
        {
            if (results.TryGetValue(steamId, out var data) && data != null)
            {
                appearanceCache[steamId] = data;
                // Re-find the player (they might have despawned during the fetch)
                ApplyToPlayerBySteamId(steamId);
            }
        });
    }

    /// <summary>
    /// Applies the local player's chosen appearance to a player (used for replay clones).
    /// </summary>
    private static void ApplyLocalAppearanceToPlayer(Player player)
    {
        if (player?.PlayerBody?.PlayerMesh == null) return;

        try
        {
            if (!Plugin.modSettings.ShowPersonalization) return;

            GenderSwapper.ApplyToPlayer(player, PlayerCustomizationSection.IsFemaleBodyType);
            GenderSwapper.ApplyHeadColors(player.PlayerBody.PlayerMesh.PlayerHead,
                PlayerCustomizationSection.SelectedSkinTone, PlayerCustomizationSection.SelectedHairColor);

            for (int slot = 0; slot < HatSwapper.SLOT_COUNT; slot++)
            {
                int hatId = PlayerCustomizationSection.SelectedHatInSlot(slot);
                if (hatId > 0)
                    HatSwapper.AttachToPlayer(player, hatId, slot);
            }

            Plugin.LogDebug($"[AppearanceAPI] Applied local appearance to replay player");
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error applying local appearance to replay: {e.Message}");
        }
    }

    /// <summary>
    /// Get cached appearance for a player. Returns null if not cached.
    /// </summary>
    public static AppearanceData GetCachedAppearance(string steamId)
    {
        appearanceCache.TryGetValue(steamId, out var data);
        return data;
    }

    /// <summary>
    /// Clear cache when returning to locker room.
    /// </summary>
    public static void ClearCache()
    {
        appearanceCache.Clear();
        requestedIds.Clear();
        initialFetchDone = false;
    }

    private static List<string> CollectAllPlayerSteamIds()
    {
        var ids = new List<string>();
        try
        {
            foreach (var team in new[] { PlayerTeam.Blue, PlayerTeam.Red })
            {
                var players = PlayerRegistry.GetPlayersByTeam(team);
                foreach (var player in players)
                {
                    if (player.IsLocalPlayer) continue;
                    string id = player.SteamId;
                    if (!string.IsNullOrEmpty(id))
                        ids.Add(id);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error collecting steam IDs: {e.Message}");
        }
        return ids;
    }

    /// <summary>
    /// Re-applies cached appearances to all spawned players.
    /// Call when display settings change (e.g. show/hide hats or skin tones).
    /// </summary>
    public static void ReapplyAllAppearances()
    {
        try
        {
            foreach (var team in new[] { PlayerTeam.Blue, PlayerTeam.Red })
            {
                var players = PlayerRegistry.GetPlayersByTeam(team);
                foreach (var player in players)
                {
                    if (player.IsLocalPlayer) continue;

                    if (IsReplayOfLocalPlayer(player))
                    {
                        ApplyLocalAppearanceToPlayer(player);
                        continue;
                    }

                    string steamId = ResolveSteamIdForPlayer(player);
                    if (appearanceCache.TryGetValue(steamId, out var data))
                        ApplyAppearanceToPlayer(player, data);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error applying to spawned players: {e.Message}");
        }
    }

    private static void ApplyToPlayerBySteamId(string steamId)
    {
        try
        {
            foreach (var team in new[] { PlayerTeam.Blue, PlayerTeam.Red })
            {
                var players = PlayerRegistry.GetPlayersByTeam(team);
                foreach (var player in players)
                {
                    if (player.SteamId == steamId)
                    {
                        if (appearanceCache.TryGetValue(steamId, out var data))
                            ApplyAppearanceToPlayer(player, data);
                        return;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error applying to player {steamId}: {e.Message}");
        }
    }

    private static void ApplyAppearanceToPlayer(Player player, AppearanceData data)
    {
        if (player?.PlayerBody?.PlayerMesh == null) return;

        try
        {
            if (!Plugin.modSettings.ShowPersonalization)
            {
                ResetPlayerToDefaults(player);
                return;
            }

            string username = player.Username;
            bool isTotBot = username == "TotBotRed" || username == "TotBotBlue";

            GenderSwapper.ApplyToPlayer(player, data.bodyType == 1);

            if (!isTotBot)
            {
                Color skinTone = data.skinTone;
                if (!Plugin.modSettings.ShowNonNaturalSkinTones && !IsNaturalSkinTone(skinTone))
                    skinTone = GetRandomNaturalTone(player.SteamId);
                GenderSwapper.ApplyHeadColors(player.PlayerBody.PlayerMesh.PlayerHead, skinTone, data.hairColor);
            }

            if (Plugin.modSettings.ShowOtherPlayersHats)
            {
                for (int slot = 0; slot < HatSwapper.SLOT_COUNT; slot++)
                    HatSwapper.AttachToPlayer(player, data.HatInSlot(slot), slot);
            }

            Plugin.LogDebug($"[AppearanceAPI] Applied appearance to {username}: body={data.bodyType}, hat={data.hatId}, hat2={data.hat2Id}, dunce={data.dunce}");
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Error applying appearance: {e.Message}");
        }
    }

    // The game's default head/facial hair color (vanilla untinted white)
    private static readonly Color VANILLA_SKIN_COLOR = Color.white;
    private static readonly Color VANILLA_HAIR_COLOR = Color.white;

    private static void ResetPlayerToDefaults(Player player)
    {
        if (player?.PlayerBody?.PlayerMesh == null) return;

        // Reset to male body
        GenderSwapper.ApplyToPlayer(player, false);
        // Reset skin + facial hair to vanilla colors
        GenderSwapper.ApplyHeadColors(player.PlayerBody.PlayerMesh.PlayerHead, VANILLA_SKIN_COLOR, VANILLA_HAIR_COLOR);
        // Remove hat
        HatSwapper.RemoveFromPlayer(player.OwnerClientId);
    }

    /// <summary>
    /// Returns a consistent random natural skin tone for a given steam ID,
    /// so the same player always gets the same fallback tone within a session.
    /// </summary>
    private static Color GetRandomNaturalTone(string steamId)
    {
        int hash = steamId.GetHashCode();
        int index = ((hash % GenderSwapper.SKIN_TONES.Length) + GenderSwapper.SKIN_TONES.Length) % GenderSwapper.SKIN_TONES.Length;
        return GenderSwapper.SKIN_TONES[index];
    }

    private static bool IsNaturalSkinTone(Color c)
    {
        foreach (var natural in GenderSwapper.SKIN_TONES)
        {
            if (Mathf.Abs(c.r - natural.r) < 0.05f &&
                Mathf.Abs(c.g - natural.g) < 0.05f &&
                Mathf.Abs(c.b - natural.b) < 0.05f)
                return true;
        }
        return false;
    }

    // ==================== HEARTBEAT (XP) ====================

    private const float HEARTBEAT_INTERVAL = 300f; // 5 minutes

    // Accumulated time counters (reset after each heartbeat send)
    private static float inGameSeconds;
    private static float inWarmupSeconds;
    private static float inMenuSeconds;
    private static int inputCount;

    /// <summary>Call when the player provides meaningful input (stick move, shot, etc).</summary>
    public static void TrackInput()
    {
        inputCount++;
    }

    /// <summary>
    /// Samples game state at 4 Hz to accumulate time by phase. The heartbeat
    /// payload truncates to int seconds over a 5-minute window, so 250 ms
    /// resolution is well below the noise floor — no need to tick every frame.
    /// Runs in all scenes including the menu.
    /// </summary>
    private static IEnumerator TimeTrackingLoop()
    {
        const float TickInterval = 0.25f;
        var wait = new WaitForSeconds(TickInterval);
        while (true)
        {
            yield return wait;

            bool inGame = false;
            bool inWarmup = false;

            try
            {
                string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (scene != "locker_room")
                {
                    // B1494: game state lives on GlobalStateManager (Phase is None when not in a game)
                    var phase = GlobalStateManager.GameState.Phase;
                    inWarmup = phase == GamePhase.Warmup;
                    inGame = phase == GamePhase.Play || phase == GamePhase.FaceOff ||
                             phase == GamePhase.BlueScore || phase == GamePhase.RedScore ||
                             phase == GamePhase.Replay || phase == GamePhase.Intermission;
                }
            }
            catch { /* game state not available */ }

            if (inGame) inGameSeconds += TickInterval;
            else if (inWarmup) inWarmupSeconds += TickInterval;
            else inMenuSeconds += TickInterval;
        }
    }

    private static IEnumerator HeartbeatLoop()
    {
        while (true)
        {
            yield return new WaitForSeconds(HEARTBEAT_INTERVAL);
            yield return SendHeartbeat();
        }
    }

    private static IEnumerator SendHeartbeat()
    {
        // Wait for ticket
        float elapsed = 0f;
        while (cachedTicket == null && elapsed < 10f)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }
        if (cachedTicket == null) yield break;

        var payload = new HeartbeatPayload
        {
            ticket = cachedTicket,
            in_game_seconds = (int)inGameSeconds,
            in_warmup_seconds = (int)inWarmupSeconds,
            in_menu_seconds = (int)inMenuSeconds,
            input_count = inputCount,
            mod_version = Plugin.MOD_VERSION,
        };

        // Reset accumulators
        inGameSeconds = 0f;
        inWarmupSeconds = 0f;
        inMenuSeconds = 0f;
        inputCount = 0;

        string json = JsonConvert.SerializeObject(payload);
        using var request = new UnityWebRequest($"{BASE_URL}/api/appearance/xp", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");

        int startEpoch = epoch;
        yield return request.SendWebRequest();
        if (startEpoch != epoch) yield break;

        if (request.result != UnityWebRequest.Result.Success)
        {
            Plugin.LogError($"[AppearanceAPI] Heartbeat failed: {request.error}");
            yield break;
        }

        try
        {
            var resp = JObject.Parse(request.downloadHandler.text);
            int xp = (int)resp["xp"];
            int level = (int)resp["level"];
            int xpToNext = (int)(resp["xp_to_next_level"] ?? 0);
            int? xpIntoLevel = (int?)resp["xp_into_level"];
            int? levelSpan = (int?)resp["level_span"];
            bool leveledUp = (bool)(resp["leveled_up"] ?? false);
            bool hatSlotUnlocked = (bool)(resp["hat_slot_unlocked"] ?? false);

            UpdateXpState(xp, level, xpToNext, xpIntoLevel, levelSpan);
            Plugin.LogDebug($"[AppearanceAPI] Heartbeat OK: xp={xp}, level={level}, leveled_up={leveledUp}");

            var newHats = resp["new_hats"] as JArray;
            if (newHats != null && newHats.Count > 0)
            {
                foreach (var hat in newHats)
                {
                    int hatId = (int)hat["id"];
                    string hatName = (string)hat["name"];
                    UnlockedHatIds.Add(hatId);
                    Plugin.Log($"[AppearanceAPI] New hat unlocked: {hatName} (id={hatId})");
                }

                if (Plugin.modSettings.ShowLevelUpNotifications)
                {
                    string hatList = string.Join(", ", newHats.Select(h => (string)h["name"]));
                    string body = $"TRL: Level {level} — You unlocked: {hatList}";
                    ShowToast("TRL", body);
                }
            }

            // Seasonal hats, granted for playing on Toaster's Rink during their month
            var eventHats = resp["event_hats"] as JArray;
            if (eventHats != null && eventHats.Count > 0)
            {
                foreach (var hat in eventHats)
                {
                    UnlockedHatIds.Add((int)hat["id"]);
                    Plugin.Log($"[AppearanceAPI] Seasonal hat unlocked: {(string)hat["name"]} (id={(int)hat["id"]})");
                }

                string hatList = string.Join(", ", eventHats.Select(h => (string)h["name"]));
                ShowToast("TRL", $"TRL: Thanks for playing on Toaster's Rink! You unlocked: {hatList}");
            }

            if (hatSlotUnlocked)
            {
                Plugin.Log($"[AppearanceAPI] Second hat slot unlocked at level {level}");
                if (Plugin.modSettings.ShowLevelUpNotifications)
                    ShowToast("TRL", $"TRL: Level {level} — You unlocked a second hat slot!");
            }

            OnUnlocksChanged?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Failed to parse heartbeat response: {e.Message}");
        }
    }

    private static void ShowToast(string name, string content)
        => ui.UITools.ShowToast(name, content, ToastTone.Success, 5f);

    // ==================== UNLOCKS ====================

    /// <summary>Set of hat IDs the local player has unlocked. Hat 0 ("None") is always allowed.</summary>
    public static readonly HashSet<int> UnlockedHatIds = new() { 0 };
    public static int PlayerXP { get; private set; }
    public static int PlayerLevel { get; private set; }
    public static int XpToNextLevel { get; private set; }
    /// <summary>Total XP span of the current level. Used to compute progress bar fill.</summary>
    public static int LevelXpTotal { get; private set; }
    /// <summary>XP earned within the current level (server-clamped to >= 0).</summary>
    public static int XpIntoLevel { get; private set; }
    /// <summary>Level the second hat slot unlocks at. Stays int.MaxValue against a server without the slot.</summary>
    public static int SecondHatSlotLevel { get; private set; } = int.MaxValue;
    public static bool IsSecondHatSlotUnlocked => PlayerLevel >= SecondHatSlotLevel;

    private static void UpdateXpState(int xp, int level, int xpToNext, int? xpIntoLevel = null, int? levelSpan = null)
    {
        PlayerXP = xp;
        PlayerLevel = level;
        XpToNextLevel = xpToNext;
        // Prefer authoritative values from server. Fallback used only if talking to an old server build.
        LevelXpTotal = levelSpan ?? Math.Max(1, xp + xpToNext - (xpIntoLevel ?? 0));
        XpIntoLevel = xpIntoLevel ?? Math.Max(0, LevelXpTotal - xpToNext);
    }

    /// <summary>Fired when the unlock set changes (initial fetch, heartbeat, or code redeem).</summary>
    public static event Action OnUnlocksChanged;

    /// <summary>Manually fire the unlocks-changed event (e.g. after debug commands).</summary>
    public static void NotifyUnlocksChanged() => OnUnlocksChanged?.Invoke();

    /// <summary>Returns true if the local player owns the given hat.</summary>
    public static bool IsHatUnlocked(int hatId) => hatId == 0 || (UnlockedHatIds.Contains(hatId) && !HatSwapper.IsHidden(hatId));

    /// <summary>Asks PuckStats again what the local player owns. Toaster's Rink Companion calls this by name when a hat was earned.</summary>
    public static void RefreshUnlocks() => FetchLocalPlayerUnlocks();

    private static void FetchLocalPlayerUnlocks()
    {
        if (!SteamManager.IsInitialized || coroutineRunner == null) return;
        string steamId = SteamUser.GetSteamID().ToString();
        coroutineRunner.StartCoroutine(FetchUnlocksCoroutine(steamId));
    }

    private static IEnumerator FetchUnlocksCoroutine(string steamId)
    {
        int startEpoch = epoch;
        string url = $"{BASE_URL}/api/appearance/unlocks?steamId={steamId}";
        using var request = UnityWebRequest.Get(url);
        yield return request.SendWebRequest();
        if (startEpoch != epoch) yield break;

        if (request.result != UnityWebRequest.Result.Success)
        {
            Plugin.LogError($"[AppearanceAPI] Unlocks fetch failed: {request.error}");
            if (BackendReachable == null) BackendReachable = false;
            yield break;
        }

        BackendReachable = true;

        try
        {
            var resp = JObject.Parse(request.downloadHandler.text);
            UpdateXpState(
                (int)resp["xp"],
                (int)resp["level"],
                (int)(resp["xp_to_next_level"] ?? 0),
                (int?)resp["xp_into_level"],
                (int?)resp["level_span"]);

            SecondHatSlotLevel = (int?)resp["second_hat_slot_level"] ?? int.MaxValue;

            var hats = resp["unlocked_hats"] as JArray;
            if (hats != null)
            {
                foreach (var hat in hats)
                    UnlockedHatIds.Add((int)hat["hat_id"]);
            }

            Plugin.Log($"[AppearanceAPI] Unlocks loaded: level={PlayerLevel}, xp={PlayerXP}, hats={UnlockedHatIds.Count}");
            OnUnlocksChanged?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Failed to parse unlocks: {e.Message}");
        }
    }

    // ==================== CODE REDEMPTION ====================

    /// <summary>
    /// Redeems a code via the server API. Calls onResult with (success, message).
    /// </summary>
    public static void RedeemCode(string code, Action<bool, string> onResult)
    {
        if (coroutineRunner == null)
        {
            onResult?.Invoke(false, "Not initialized");
            return;
        }
        coroutineRunner.StartCoroutine(RedeemCodeCoroutine(code, onResult));
    }

    private static IEnumerator RedeemCodeCoroutine(string code, Action<bool, string> onResult)
    {
        int startEpoch = epoch;
        // Wait for ticket
        float elapsed = 0f;
        while (cachedTicket == null && elapsed < 10f)
        {
            elapsed += Time.deltaTime;
            yield return null;
        }
        if (cachedTicket == null)
        {
            onResult?.Invoke(false, "No Steam ticket available");
            yield break;
        }

        var payload = new RedeemPayload { ticket = cachedTicket, code = code };
        string json = JsonConvert.SerializeObject(payload);

        using var request = new UnityWebRequest($"{BASE_URL}/api/appearance/redeem", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");

        yield return request.SendWebRequest();
        if (startEpoch != epoch) yield break;

        string body = request.downloadHandler?.text ?? "";

        if (request.responseCode == 400)
        {
            onResult?.Invoke(false, "Invalid code.");
            yield break;
        }
        if (request.responseCode == 409)
        {
            onResult?.Invoke(false, "Already unlocked.");
            yield break;
        }
        if (request.result != UnityWebRequest.Result.Success)
        {
            onResult?.Invoke(false, $"Error: {request.error}");
            yield break;
        }

        try
        {
            var resp = JObject.Parse(body);
            int hatId = (int)resp["hat_id"];
            string hatName = (string)resp["name"];
            UnlockedHatIds.Add(hatId);
            OnUnlocksChanged?.Invoke();
            onResult?.Invoke(true, $"Unlocked: {hatName}!");
        }
        catch (Exception e)
        {
            Plugin.LogError($"[AppearanceAPI] Failed to parse redeem response: {e.Message}");
            onResult?.Invoke(false, "Unexpected response");
        }
    }

    // ==================== SERIALIZATION ====================

    [Serializable]
    private class AppearancePayload
    {
        public string ticket;
        public int body_type;
        public ColorPayload skin_tone;
        public ColorPayload hair_color;
        public int hat_id;
        public int hat2_id;
        public int hair_id;
    }

    [Serializable]
    private class ColorPayload
    {
        public float r;
        public float g;
        public float b;
    }

    [Serializable]
    private class HeartbeatPayload
    {
        public string ticket;
        public int in_game_seconds;
        public int in_warmup_seconds;
        public int in_menu_seconds;
        public int input_count;
        public string mod_version;
    }

    [Serializable]
    private class RedeemPayload
    {
        public string ticket;
        public string code;
    }

    /// <summary>
    /// Appearance data received from the API for a player.
    /// Null from GetAppearances means the player has no saved appearance (use defaults).
    /// </summary>
    public class AppearanceData
    {
        public int bodyType;
        public Color skinTone;
        public Color hairColor;
        public int hatId;
        public int hat2Id;
        public int hairId;
        public bool dunce;

        // Only used for other players: a flagged player's own client keeps their real hats
        public int HatInSlot(int slot)
        {
            if (dunce)
                return slot == 0 ? HatSwapper.DUNCE_CAP_ID : 0;
            return slot == 0 ? hatId : hat2Id;
        }
    }
}
