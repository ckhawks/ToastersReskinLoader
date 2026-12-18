using System;
using System.Linq;
using HarmonyLib;
using ToasterReskinLoader.api;
using ToasterReskinLoader.core;
using ToasterReskinLoader.swappers;
using ToasterReskinLoader.ui;
using ToasterReskinLoader.ui.sections;
using UnityEngine;
using UnityEngine.Rendering;

using ToasterReskinLoader.serverbrowser;

using ToasterReskinLoader.social;

using ToasterReskinLoader.diagnostics;

using ToasterReskinLoader.diagnostics.profiler;

using ToasterReskinLoader.input;

using ToasterReskinLoader.display;

namespace ToasterReskinLoader;

public class Plugin : IPuckPlugin
{
    public static string MOD_NAME = "ToasterReskinLoader";
    public static string MOD_VERSION = "2.7.0";
    public static string MOD_GUID = "pw.stellaric.toaster.reskinloader";

    static readonly Harmony harmony = new Harmony(MOD_GUID);
    
    public static ModSettings modSettings;
    
    public bool OnEnable()
    {
        Plugin.Log($"Enabling {MOD_VERSION}...");
        try
        {
            if (IsDedicatedServer())
            {
                Plugin.Log("Environment: dedicated server.");
                Plugin.Log($"This mod is designed to be used only on clients!");
            }
            else
            {
                Plugin.Log("Environment: client.");

                // ── Startup timing instrumentation ──────────────────────────
                // Temporary: measures how long each synchronous phase of OnEnable
                // takes so we can locate the launch black-screen freeze. Look for
                // "[Timing]" lines in the log. Remove once diagnosed.
                var __sw = System.Diagnostics.Stopwatch.StartNew();
                long __last = 0;
                void Step(string label)
                {
                    long now = __sw.ElapsedMilliseconds;
                    Plugin.Log($"[Timing] {label}: {now - __last} ms (cumulative {now} ms)");
                    __last = now;
                }

                Plugin.Log("Patching methods...");
                // Patch class by class instead of PatchAll: after a game update one stale
                // target should disable only that feature, not abort the whole plugin.
                int failedPatchClasses = 0;
                foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
                {
                    try
                    {
                        harmony.CreateClassProcessor(type).Patch();
                    }
                    catch (Exception patchEx)
                    {
                        failedPatchClasses++;
                        Plugin.LogError($"Harmony patch class {type.FullName} failed: {(patchEx.InnerException ?? patchEx).Message}");
                    }
                }
                if (failedPatchClasses > 0)
                    Plugin.LogError($"{failedPatchClasses} Harmony patch class(es) failed; those features are disabled.");
                Step("harmony.PatchAll");
                Plugin.Log($"All patched! Patched methods:");
                LogAllPatchedMethods();
                Step("LogAllPatchedMethods");

                modSettings = ModSettings.Load();
                modSettings.Save(); // So that it writes any missing config values immediately
                Step("ModSettings.Load+Save");

                // Run the display-settings migration FIRST (standalone — doesn't need the runtime).
                // It reads the OLD keys (shadows/gloss/minimap/chat/team-indicator) straight from
                // ReskinProfile.json, so it must run BEFORE LoadProfile / PuckFXMigrator can
                // re-save and strip those keys from the profile.
                ToasterReskinLoader.core.DisplaySettingsMigration.Run();

                // 1. Load all available reskin packs first. This populates the registry.
                ReskinRegistry.LoadPacks();
                Plugin.Log($"Packs are loaded!");
                
                // 2. Now, load the user's saved profile. This will resolve the saved
                //    references against the now-populated registry.
                ReskinProfileManager.LoadProfile();
                Plugin.Log($"Profile is loaded!");

                // 2.5 Migrate any existing PuckFX settings into the profile
                //     (only runs if PuckFX config exists and profile has default PuckFX values)
                PuckFXMigrator.TryMigrate();

                // 3. Texture warm-up + apply is deferred to StartupLoader below so it
                //    runs across frames instead of freezing the render thread here
                //    (OnEnable is invoked synchronously on the main thread). The cheap
                //    swapper/registration setup still runs synchronously now.
                SwapperManager.Setup();
                PuckFXSwapper.ApplyAll();
                ChangingRoomHelper.Scan();
                // Injects its buttons now if the UI is ready, otherwise on UIReady.
                ReskinManagerMenuAccessButtons.Setup();
                // Coroutine runner. UIManager has woken by the time any plugin is enabled
                // (local plugins enable in AfterSceneLoad), but its UI may not be ready yet.
                AppearanceAPI.Initialize(GameSingleton<UIManager>.Instance);
                PlayerCustomizationSection.SubscribeToServerLoad();
                ChatSection.ApplyChatHeight(core.Settings.Current?.chatHeight ?? 300f);
                ChatSection.ApplyQuickChatPosition();
                ToasterReskinLoader.hud.VotesPosition.Apply();
                MinimapSwapper.ApplyRefreshRate();
                ToasterReskinLoader.diagnostics.WorkshopUpdateChecker.Initialize();
                SafeInit("VanillaAppearanceMode", ToasterReskinLoader.ui.VanillaAppearanceMode.Initialize);
                SwapperManager.SetupMatchmakingListeners();
                PartyLineup.Initialize();

                // Load settings, run the runtime feature init batch (each isolated
                // so one failure doesn't abort the rest), then start the tick host.
                core.Settings.Load();
                // Both the reskin profile and QoL settings are loaded now. Fire the
                // once-per-launch usage-analytics export (low-priority telemetry: a short
                // delayed one-shot, no per-change or heartbeat re-sends).
                UsageAnalyticsAPI.QueuePost();
                SafeInit("SavedServerPasswords", ToasterReskinLoader.serverbrowser.SavedServerPasswords.Initialize);
                SafeInit("ServerSlotQueue", ToasterReskinLoader.serverbrowser.ServerSlotQueue.Initialize);
                SafeInit("MainMenuButtons", ToasterReskinLoader.serverbrowser.MainMenuButtons.Initialize);
                SafeInit("ServerBrowserSort", ToasterReskinLoader.serverbrowser.ServerBrowserSort.Initialize);
                SafeInit("OfficialServerBadges", ToasterReskinLoader.serverbrowser.OfficialServerBadges.Initialize);
                SafeInit("UiTextShadow", ToasterReskinLoader.hud.UiTextShadow.Initialize);
                SafeInit("Emotes", ToasterReskinLoader.emotes.EmoteRuntime.Setup);
                core.TickDriver.Bootstrap();

                // Apply the persisted color grade (counteracts the B1153+ gray/
                // washed-out look). No-ops cheaply when the user hasn't enabled it.
                ToasterReskinLoader.display.ColorGrade.Apply();

                if (ToasterReskinLoader.core.Settings.Current?.enableEnhancedModMenu ?? true)
                    ModMenuEnhancer.RegisterEvents();

                // Restore Unicode glyph coverage lost in b323 (sort arrows, etc.).
                // Gated on the QoL toggle; defaults on. Must run after Settings.Load
                // so config is populated.
                if (ToasterReskinLoader.core.Settings.Current?.enableUnicodeFontFallback ?? true)
                    ToasterReskinLoader.ui.UnicodeFontFallback.Apply();

                if (ToasterReskinLoader.core.Settings.Current?.enableBetterFriendsList ?? true)
                    BetterFriendsList.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableFriendsBoard ?? true)
                    ToasterReskinLoader.social.friendspanel.FriendsBoard.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableProbePing ?? true)
                    ToasterReskinLoader.social.probe.ProbePing.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableServerIpPresenceFix ?? true)
                    ToasterReskinLoader.social.RichPresenceIpFix.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableVanillaUIRetheme ?? true)
                    ToasterReskinLoader.ui.VanillaUIRetheme.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableAutoConnectMatchmaking ?? false)
                    ToasterReskinLoader.serverbrowser.AutoConnectMatchmaking.Enable();

                if (ToasterReskinLoader.core.Settings.Current?.enableFrameProfiler ?? false)
                    ToasterReskinLoader.diagnostics.profiler.FrameProfiler.Enable();

                // Corrective safety net for the vanilla goal-announcement leak; always on.
                ToasterReskinLoader.hud.AnnouncementHideGuard.Enable();

                ToasterReskinLoader.serverbrowser.ServerPreviewCache.Initialize();

                // The locker room scene is already loaded before the mod loads, so
                // OnSceneLoaded won't fire - we have to apply everything ourselves.
                // Warm all active textures across frames (with a loading overlay),
                // then run the apply pass once they're cached. Deferring this is what
                // keeps OnEnable from freezing the game on a black screen at launch.
                bool applyInMainMenu = ChangingRoomHelper.IsInMainMenu();
                core.StartupLoader.Begin(onComplete: () =>
                {
                    if (applyInMainMenu)
                    {
                        SwapperManager.SetAll();
                        ChangingRoomHelper.ApplyInitialCustomizations();
                    }
                });
            }
            
            Plugin.Log($"Enabled!");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to Enable: {e.Message}!");
            return false;
        }
    }

    public bool OnDisable()
    {
        try
        {
            Plugin.Log($"Disabling...");
            ToasterReskinLoader.ui.VanillaAppearanceMode.Exit();
            BetterFriendsList.Disable();
            ToasterReskinLoader.social.friendspanel.FriendsBoard.Disable();
            ToasterReskinLoader.social.probe.ProbePing.Disable();
            ToasterReskinLoader.social.RichPresenceIpFix.Disable();
            ToasterReskinLoader.ui.VanillaUIRetheme.Disable();
            ToasterReskinLoader.serverbrowser.AutoConnectMatchmaking.Disable();
            ToasterReskinLoader.diagnostics.profiler.FrameProfiler.Disable();
            ToasterReskinLoader.hud.AnnouncementHideGuard.Disable();
            try { ToasterReskinLoader.emotes.EmoteRuntime.Teardown(); } catch { }
            harmony.UnpatchSelf();
            AppearanceAPI.Cleanup();
            PartyLineup.Cleanup();
            SwapperManager.Destroy();
            try { ToasterReskinLoader.serverbrowser.SavedServerPasswords.Teardown(); } catch { }
            try { ToasterReskinLoader.serverbrowser.ServerSlotQueue.Teardown(); } catch { }
            try { ToasterReskinLoader.serverbrowser.MainMenuButtons.Teardown(); } catch { }
            ToasterReskinLoader.core.TickDriver.Teardown();
            Plugin.Log($"Disabled! Goodbye!");
            UITools.ShowToast("trlDisabled", "Please restart your game to fully disable Toaster's Reskin Loader.", ToastTone.Warning, 5f);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to disable: {e.Message}!");
            return false;
        }
    }

    public static bool IsDedicatedServer()
    {
        return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
    }

    // Run a feature's Initialize in isolation so one failure doesn't abort the rest.
    private static void SafeInit(string name, Action init)
    {
        try { init(); }
        catch (Exception e) { Plugin.LogError($"{name}.Initialize failed: {e}"); }
    }

    public static void LogAllPatchedMethods()
    {
        var allPatchedMethods = harmony.GetPatchedMethods();
        var pluginId  = harmony.Id;

        var mine = allPatchedMethods
            .Select(m => new { method = m, info = Harmony.GetPatchInfo(m) })
            .Where(x =>
                // could be prefix, postfix, transpiler or finalizer
                x.info.Prefixes.  Any(p => p.owner == pluginId) ||
                x.info.Postfixes. Any(p => p.owner == pluginId) ||
                x.info.Transpilers.Any(p => p.owner == pluginId) ||
                x.info.Finalizers.Any(p => p.owner == pluginId)
            )
            .Select(x => x.method);

        foreach (var m in mine)
            Plugin.Log($" - {m.DeclaringType.FullName}.{m.Name}");
    }
    
    public static void Log(string message)
    {
        Debug.Log($"[{MOD_NAME}] {message}");
    }

    public static void LogError(string message)
    {
        Debug.LogError($"[{MOD_NAME}] {message}");
    }
    
    public static void LogWarning(string message)
    {
        Debug.LogWarning($"[{MOD_NAME}] {message}");
    }

    public static void LogDebug(string message)
    {
        if (Plugin.modSettings.DebugLoggingModeEnabled)
            Debug.Log($"[{MOD_NAME}-DEBUG] {message}");
    }
}