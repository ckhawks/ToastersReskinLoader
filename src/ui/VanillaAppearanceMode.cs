// Hides TRL customizations while the vanilla Appearance menu is open.
//
// Both menus paint the same locker-room player, and TRL repaints on top of every vanilla
// change, so picks made in the vanilla menu looked like they did nothing. While that menu is
// open, TRL swaps in a blank profile (every swapper's "Unchanged" path restores vanilla),
// hides its body type and hats, and shows a short notice. Leaving the menu, or opening the
// TRL menu, brings the real profile back.

using System;
using ToasterReskinLoader.core;
using UnityEngine;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui;

public static class VanillaAppearanceMode
{
    private const string NoticeName = "TRLVanillaAppearanceNotice";

    public static bool IsActive => ReskinProfileManager.IsSuspended;

    private static bool subscribed;

    public static void Initialize()
    {
        if (subscribed) return;
        subscribed = true;
        EventManager.Subscribe<UINavigationChanged>(OnUINavigationChanged);
    }

    // Reverts Initialize: brings the real profile back if the vanilla menu is open, stops
    // listening for navigation changes and removes the notice label from the Appearance view.
    public static void Teardown()
    {
        try { Exit(); }
        catch (Exception e) { Plugin.LogError($"VanillaAppearanceMode exit on teardown failed: {e}"); }

        if (subscribed)
        {
            try { EventManager.Unsubscribe<UINavigationChanged>(OnUINavigationChanged); }
            catch (Exception e) { Plugin.LogError($"VanillaAppearanceMode unsubscribe failed: {e}"); }
            subscribed = false;
        }

        try
        {
            var view = GameSingleton<UIManager>.Instance?.GetComponent<UIAppearance>()?.View;
            view?.Q<Label>(NoticeName)?.RemoveFromHierarchy();
        }
        catch (Exception e) { Plugin.LogError($"VanillaAppearanceMode notice removal failed: {e}"); }
    }

    private static void OnUINavigationChanged(UINavigationChanged message)
    {
        bool wasOpen = message.OldUINavigation.Screen == UIScreen.Appearance;
        bool isOpen = message.NewUINavigation.Screen == UIScreen.Appearance;
        if (isOpen && !wasOpen) Enter();
        else if (wasOpen && !isOpen) Exit();
    }

    private static void Enter()
    {
        if (IsActive || !ChangingRoomHelper.IsInMainMenu()) return;
        try
        {
            ReskinProfileManager.Suspend();
            ChangingRoomHelper.RefreshPreview();
            SetNoticeVisible(true);
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to hide TRL customizations for the Appearance menu: {e}");
            Exit();
        }
    }

    public static void Exit()
    {
        if (!IsActive) return;
        ReskinProfileManager.Resume();
        SetNoticeVisible(false);
        try
        {
            ChangingRoomHelper.RefreshPreview();
        }
        catch (Exception e)
        {
            Plugin.LogError($"Failed to restore TRL customizations after the Appearance menu: {e}");
        }
    }

    private static void SetNoticeVisible(bool visible)
    {
        var view = GameSingleton<UIManager>.Instance?.GetComponent<UIAppearance>()?.View;
        if (view == null) return;

        var notice = view.Q<Label>(NoticeName);
        if (notice == null)
        {
            if (!visible) return;
            notice = new Label("TRL customizations are hidden here. This is what other players see.")
            {
                name = NoticeName,
                pickingMode = PickingMode.Ignore,
            };
            notice.style.position = Position.Absolute;
            notice.style.bottom = 16;
            notice.style.left = 0;
            notice.style.right = 0;
            notice.style.unityTextAlign = TextAnchor.MiddleCenter;
            notice.style.fontSize = 16;
            notice.style.color = new Color(1f, 1f, 1f, 0.8f);
            view.Add(notice);
        }
        notice.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
    }
}
