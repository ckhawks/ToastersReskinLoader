// Per-server suppression of the vanilla "MODS REQUIRED" popup.
//
// Vanilla flow (b1494, decompiled from UIPopups and ReconnectionCoordinator):
//   * ConnectionRejected(MissingMods) moves ReconnectionState to AwaitingMods
//     and raises ReconnectionModsRequired(ModIds); UIPopups.OnReconnectionModsRequired
//     then calls the private ShowPopup("missingMods", "MODS REQUIRED", ...).
//   * Clicking OK on the popup raises MissingModsInstallRequested, which
//     ReconnectionCoordinator turns into the subscribe/enable state machine
//     (pending readiness / pending enabling mod ids). Without OK the
//     connection is stuck, which is why a naive "skip ShowPopup" breaks joins.
//
// What we add:
//   * Per-server (ip:port + fingerprint of the required mod ids) memory
//     of "yes, the user accepted these mods last time".
//   * When the popup would fire for a known (server, mods) pair, we
//     skip it AND raise MissingModsInstallRequested ourselves so the
//     reconnect flow keeps moving with no UI prompt.
//   * A "Don't show this popup again for this server" toggle injected
//     into the popup body so the user can opt in per-server.
//   * Any change to the server's required mod set invalidates the
//     stored fingerprint and the popup returns for review.

using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.ui;

internal static class MissingModsPopupSuppression
{
    private const string PopupName = "missingMods";
    private const string ToggleName = "ToasterMissingModsDontShow";
    private const string HintName = "ToasterMissingModsDontShowHint";

    // Removes the toggle and hint from a missing-mods popup that is open right now. Each
    // popup builds fresh content, so nothing else outlives the unpatched postfix.
    internal static void Teardown()
    {
        try
        {
            var root = UITools.GetView<UIPopups>()?.View;
            if (root == null) return;
            foreach (var toggle in root.Query<Toggle>(ToggleName).ToList())
                toggle.RemoveFromHierarchy();
            foreach (var hint in root.Query<Label>(HintName).ToList())
                hint.RemoveFromHierarchy();
        }
        catch (Exception e) { Plugin.LogError($"[QoL] MissingModsPopup teardown failed: {e}"); }
    }

    private static Dictionary<string, string> Store =>
        Settings.Current?.trustedServerMods;

    // ─────────────────────── management UI surface ────────────────────────

    internal static List<string> SnapshotKeys()
    {
        var s = Store;
        if (s == null) return new List<string>();
        var list = new List<string>(s.Keys);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    internal static int CountModsFor(string key)
    {
        var s = Store;
        if (s == null || string.IsNullOrEmpty(key)) return 0;
        if (!s.TryGetValue(key, out string v) || string.IsNullOrEmpty(v)) return 0;
        return v.Split(',').Length;
    }

    internal static void Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        var s = Settings.Current?.trustedServerMods;
        if (s == null) return;
        if (s.Remove(key)) Settings.Save();
    }

    internal static void RemoveAll()
    {
        var s = Settings.Current?.trustedServerMods;
        if (s == null || s.Count == 0) return;
        s.Clear();
        Settings.Save();
    }

    // ─────────────────────────── helpers ──────────────────────────────────

    private static string CurrentEndpointKey()
    {
        try
        {
            // The popup fires after the rejection, when ConnectionManager.MarkDisconnected has
            // already cleared ConnectionState.Connection into its private lastConnection field.
            var ep = GlobalStateManager.ConnectionState.Connection?.EndPoint;
            if (ep == null && LastConnectionField != null)
            {
                var manager = GameSingleton<ConnectionManager>.Instance;
                if (manager != null)
                    ep = (LastConnectionField.GetValue(manager) as Connection)?.EndPoint;
            }
            return ep == null ? null : ep.ipAddress + ":" + ep.port;
        }
        catch { return null; }
    }

    private static readonly System.Reflection.FieldInfo LastConnectionField =
        AccessTools.Field(typeof(ConnectionManager), "lastConnection");

    // Sorted + comma-joined so order-of-arrival doesn't matter and the
    // value round-trips cleanly through the JSON config.
    private static string FingerprintModIds(string[] modIds)
    {
        if (modIds == null || modIds.Length == 0) return "";
        var copy = (string[])modIds.Clone();
        Array.Sort(copy, StringComparer.Ordinal);
        return string.Join(",", copy);
    }

    private static bool FeatureEnabled =>
        Settings.Current?.enableTrustedModLists ?? true;

    private static bool IsTrustedForCurrentServer(string[] requiredModIds)
    {
        if (!FeatureEnabled) return false;
        var store = Store;
        if (store == null) return false;
        string key = CurrentEndpointKey();
        if (string.IsNullOrEmpty(key)) return false;
        if (!store.TryGetValue(key, out string saved)) return false;
        return saved == FingerprintModIds(requiredModIds);
    }

    private static void RememberTrust(string[] requiredModIds)
    {
        var store = Settings.Current?.trustedServerMods;
        if (store == null) return;
        string key = CurrentEndpointKey();
        if (string.IsNullOrEmpty(key)) return;
        store[key] = FingerprintModIds(requiredModIds);
        Settings.Save();
    }

    private static void ForgetTrust()
    {
        var store = Settings.Current?.trustedServerMods;
        if (store == null) return;
        string key = CurrentEndpointKey();
        if (string.IsNullOrEmpty(key)) return;
        if (store.Remove(key)) Settings.Save();
    }

    // Does what the popup's OK button does (UIPopups.OnPopupClickOk for "missingMods"):
    // raise MissingModsInstallRequested. ReconnectionCoordinator handles it and starts the
    // mod download/enable flow; skipping the popup without this leaves the reconnect
    // state machine stuck in AwaitingMods.
    private static void EmulateOkClick()
    {
        try
        {
            if (GlobalStateManager.ReconnectionState.Phase != ReconnectionPhase.AwaitingMods) return;
            EventManager.Trigger<MissingModsInstallRequested>();
        }
        catch (Exception e) { Debug.LogWarning("[QoL] MissingMods OK-emulation failed: " + e.Message); }
    }

    // ─────────────────────────── patches ──────────────────────────────────

    // UIPopups.OnReconnectionModsRequired is the only caller of ShowPopup(PopupName, ...).
    [HarmonyPatch(typeof(UIPopups), "OnReconnectionModsRequired")]
    private static class ShowPopup_AutoConfirm_Prefix
    {
        private static bool Prefix(ReconnectionModsRequired message)
        {
            try
            {
                var required = message.ModIds;
                if (!IsTrustedForCurrentServer(required)) return true;
                EmulateOkClick();
                return false;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[QoL] MissingMods auto-confirm failed: " + e.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(PopupMissingModsPopupContent), nameof(PopupMissingModsPopupContent.Initialize))]
    private static class Popup_Initialize_Postfix
    {
        private static void Postfix(PopupMissingModsPopupContent __instance)
        {
            try
            {
                if (!FeatureEnabled) return;
                var root = __instance?.VisualElement;
                if (root == null) return;
                if (root.Q<Toggle>(ToggleName) != null) return;

                var itemsField = AccessTools.Field(typeof(PopupMissingModsPopupContent), "steamWorkshopItems");
                var items = itemsField?.GetValue(__instance) as SteamWorkshopItem[];
                string[] modIds = items?.Select(i => i.Id).ToArray() ?? Array.Empty<string>();

                bool initiallyTrusted = IsTrustedForCurrentServer(modIds);

                var toggle = new Toggle("Don't show this popup again for this server")
                {
                    name = ToggleName,
                    value = initiallyTrusted,
                };
                toggle.style.marginTop = 10;
                toggle.style.fontSize = 13;
                ToasterReskinLoader.ui.UITools.StyleConfigCheckboxBox(toggle);
                toggle.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    var lbl = toggle.Q<Label>(className: "unity-toggle__label");
                    if (lbl != null) lbl.style.fontSize = 13;
                });
                toggle.RegisterCallback<ChangeEvent<bool>>(evt =>
                {
                    if (evt.newValue) RememberTrust(modIds);
                    else              ForgetTrust();
                });

                var hint = new Label(
                    "Skipping is per-server. If this server changes its required mods, "
                    + "the popup will return so you can review the new set.");
                hint.name = HintName;
                hint.style.fontSize = 11;
                hint.style.color = new Color(0.7f, 0.7f, 0.7f);
                hint.style.marginTop = 2;
                hint.style.whiteSpace = WhiteSpace.Normal;

                root.Add(toggle);
                root.Add(hint);
            }
            catch (Exception e) { Debug.LogWarning("[QoL] MissingModsPopup inject failed: " + e.Message); }
        }
    }
}
