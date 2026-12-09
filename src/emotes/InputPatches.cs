using HarmonyLib;
using ToasterReskinLoader.hud;
using ToasterReskinLoader.ui.sections;

namespace ToasterReskinLoader.emotes;

// Re-attaches autocomplete and the picker if the game rebuilds its chat UI. In b1494 Initialize
// runs on every UI attach (startup and each UI reload), against freshly built elements, so the
// chat layout settings are re-applied here too.
[HarmonyPatch(typeof(UIChat), "Initialize")]
public static class ChatInitializePatch
{
    [HarmonyPostfix]
    public static void Postfix(UIChat __instance)
    {
        ChatViewLocator.Remember(__instance);
        EmoteInput.OnChatInitialized(__instance);
        try
        {
            ChatSection.ApplyChatHeight(ToasterReskinLoader.core.Settings.Current?.chatHeight ?? 300f);
            ChatSection.ApplyQuickChatPosition();
            ToasterReskinLoader.hud.VotesPosition.Apply();
        }
        catch (System.Exception e)
        {
            Plugin.LogError($"[Chat] Re-applying chat layout failed: {e.Message}");
        }
    }
}

// Makes sure closing chat input really takes keyboard focus away from the hidden text field.
[HarmonyPatch(typeof(UIChat), "StopInput")]
public static class ChatStopInputPatch
{
    [HarmonyPostfix]
    public static void Postfix()
    {
        try
        {
            EmoteInput.OnChatInputStopped();
        }
        catch (System.Exception e)
        {
            Plugin.LogError($"[Emotes] Chat close hook failed: {e.Message}");
        }
    }
}

// Escape is an Input System action that closes chat. When it is closing our popup instead, skip it.
// b1494 moved the handler from UIManager to UINavigator (which offers it to UIChat.HandleCancel).
[HarmonyPatch(typeof(UINavigator), "OnPauseActionPerformed")]
public static class PauseActionPatch
{
    [HarmonyPrefix]
    public static bool Prefix()
    {
        return !EmoteInput.ConsumeEscape();
    }
}
