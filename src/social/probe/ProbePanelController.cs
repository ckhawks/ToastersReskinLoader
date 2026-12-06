using ToasterReskinLoader.core;

namespace ToasterReskinLoader.social.probe;

/// Wires the panel show/hide to the Competitive (matchmaking) screen. b1494 drives
/// screens through GlobalStateManager.UINavigation, and Esc no longer raises the
/// close-click events, so we follow UINavigationChanged:
///   entering Competitive -> show + trigger one sweep
///   leaving Competitive  -> hide
public static class ProbePanelController
{
    private static bool _subscribed;

    public static void Initialize()
    {
        if (_subscribed) return;
        EventManager.Subscribe<UINavigationChanged>(OnUINavigationChanged);
        _subscribed = true;
    }

    public static void Shutdown()
    {
        if (_subscribed)
        {
            EventManager.Unsubscribe<UINavigationChanged>(OnUINavigationChanged);
            _subscribed = false;
        }
        ProbePingPanel.Destroy();
    }

    private static void OnUINavigationChanged(UINavigationChanged message)
    {
        bool wasOpen = message.OldUINavigation.Screen == UIScreen.Competitive;
        bool isOpen = message.NewUINavigation.Screen == UIScreen.Competitive;
        if (isOpen == wasOpen) return;

        if (isOpen)
        {
            Plugin.LogDebug("Competitive screen opened");
            ProbePingPanel.Show();
            ProbePingPanel.RequestSweep();
        }
        else
        {
            ProbePingPanel.Hide();
        }
    }
}
