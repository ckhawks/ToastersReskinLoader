using HarmonyLib;

using ToasterReskinLoader.core;

namespace ToasterReskinLoader.diagnostics;

// b1494: SetBuild is private, called once from UIDebug.Initialize with
// "PUCK B<version> <date> <time>".
[HarmonyPatch(typeof(UIDebug), "SetBuild")]
internal static class DebugBuildLabelPatch
{
    private static string Tag => $" - TRL {Plugin.MOD_VERSION}";

    static void Prefix(ref string text)
    {
        int idx = text.IndexOf(' ', text.IndexOf(' ') + 1);
        if (idx < 0) return;
        text = $"{text.Substring(0, idx)}{Tag}{text.Substring(idx)}";
    }

    // SetBuild only runs from UIDebug.Initialize, so the tag stays on the
    // live label after the patch is removed. Strip it back out, for
    // Plugin.OnDisable (either side of harmony.UnpatchSelf). Idempotent.
    internal static void Teardown()
    {
        try
        {
            var ui = GameSingleton<UIManager>.Instance;
            var debug = ui != null ? ui.GetComponent<UIDebug>() : null;
            if (debug == null) return;
            if (AccessTools.Field(typeof(UIDebug), "buildLabel")?.GetValue(debug) is not UnityEngine.UIElements.Label label) return;
            string text = label.text;
            if (!string.IsNullOrEmpty(text) && text.Contains(Tag))
                label.text = text.Replace(Tag, "");
        }
        catch (System.Exception e) { Plugin.LogWarning($"Debug build label restore failed: {e.Message}"); }
    }
}
