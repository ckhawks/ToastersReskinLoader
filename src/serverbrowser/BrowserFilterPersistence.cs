// Persist server browser filter state across sessions.
//
// The base game's UIServerBrowser.Initialize hard-codes filter defaults
// (search="", maxPing=100, showFull=true, ...) on every UI load — there is
// no vanilla persistence. This patch hooks UIServerBrowser.HandleShown to
//   1. write the user's saved values back onto the controls (which fires the
//      base-game ChangeEvent handlers, so the filter actually applies), and
//   2. register save callbacks once per set of controls (Initialize builds
//      new ones after every UI reload) so subsequent edits flow back into
//      the QoL profile.
//
// Independent of the inline-filters feature: the user's preferences are
// remembered whether they're using our compact strip or the vanilla popup.

using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.serverbrowser;

internal static class BrowserFilterPersistence
{
    // Tracks the search field whose control set has already had save
    // callbacks attached, so we don't stack duplicates on each show. The
    // browser instance survives a UI reload but its controls do not, so the
    // guard keys on a control.
    private static TextField _hookedFor;

    [HarmonyPatch(typeof(UIServerBrowser), "HandleShown")]
    private static class ServerBrowser_Show_PersistFilters
    {
        private static void Postfix(UIServerBrowser __instance) => ApplyAndHook(__instance);
    }

    private static void ApplyAndHook(UIServerBrowser browser)
    {
        if (browser == null) return;
        var cfg = Settings.Current;
        if (cfg == null || !cfg.enableBrowserFilterPersistence) return;

        try
        {
            // Read controls from UIServerBrowser's private fields rather than
            // walking the visual tree — the fields point at the control instances
            // regardless of where they're parented, so this stays robust even if
            // another patch reparents the filter controls.
            var search      = AccessTools.Field(typeof(UIServerBrowser), "searchTextField")?.GetValue(browser) as TextField;
            var maxPing     = AccessTools.Field(typeof(UIServerBrowser), "maxPingSlider")?.GetValue(browser) as UI.CurvedSlider;
            var showFull    = AccessTools.Field(typeof(UIServerBrowser), "showFullToggle")?.GetValue(browser) as Toggle;
            var showEmpty   = AccessTools.Field(typeof(UIServerBrowser), "showEmptyToggle")?.GetValue(browser) as Toggle;
            var showPwd     = AccessTools.Field(typeof(UIServerBrowser), "showPasswordProtectedToggle")?.GetValue(browser) as Toggle;
            var showModded  = AccessTools.Field(typeof(UIServerBrowser), "showModdedToggle")?.GetValue(browser) as Toggle;
            var showUnreach = AccessTools.Field(typeof(UIServerBrowser), "showUnreachableToggle")?.GetValue(browser) as Toggle;

            // Apply saved values. Setting .value fires the base-game
            // ChangeEvent which re-runs the filter — exactly what we want.
            if (search      != null) search.value      = cfg.browserSearch ?? "";
            if (maxPing     != null) maxPing.MappedValue = cfg.browserMaxPing;
            if (showFull    != null) showFull.value    = cfg.browserShowFull;
            if (showEmpty   != null) showEmpty.value   = cfg.browserShowEmpty;
            if (showPwd     != null) showPwd.value     = cfg.browserShowLocked;
            if (showModded  != null) showModded.value  = cfg.browserShowModded;
            if (showUnreach != null) showUnreach.value = cfg.browserShowUnreachable;

            // Hook save callbacks once per control set. HandleShown fires on
            // every open; without this guard each open would stack another
            // callback on every control.
            if (search == null || _hookedFor == search) return;
            _hookedFor = search;

            if (search != null)
                search.RegisterCallback<ChangeEvent<string>>(ev => Save(c => c.browserSearch = ev.newValue ?? ""));
            if (maxPing != null)
                maxPing.MappedValueChanged += v => Save(c => c.browserMaxPing = v);
            if (showFull != null)
                showFull.RegisterValueChangedCallback(ev => Save(c => c.browserShowFull = ev.newValue));
            if (showEmpty != null)
                showEmpty.RegisterValueChangedCallback(ev => Save(c => c.browserShowEmpty = ev.newValue));
            if (showPwd != null)
                showPwd.RegisterValueChangedCallback(ev => Save(c => c.browserShowLocked = ev.newValue));
            if (showModded != null)
                showModded.RegisterValueChangedCallback(ev => Save(c => c.browserShowModded = ev.newValue));
            if (showUnreach != null)
                showUnreach.RegisterValueChangedCallback(ev => Save(c => c.browserShowUnreachable = ev.newValue));
        }
        catch (Exception e) { Debug.LogWarning("[QoL] BrowserFilterPersistence apply/hook failed: " + e.Message); }
    }

    private static void Save(Action<SettingsConfig> mutate)
    {
        var cfg = Settings.Current;
        // Also short-circuit when the feature is off — registered
        // callbacks linger across toggle flips, and we don't want them
        // writing back when the user has disabled persistence.
        if (cfg == null || !cfg.enableBrowserFilterPersistence) return;
        try
        {
            mutate(cfg);
            Settings.Save();
        }
        catch (Exception e) { Debug.LogWarning("[QoL] BrowserFilterPersistence save failed: " + e.Message); }
    }
}