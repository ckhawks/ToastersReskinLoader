using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui;

public static class ReskinManagerMenuAccessButtons
{
    private const string ButtonName = "TRLReskinManagerButton";

    public static UIMainMenu mainMenu;
    public static Button mainMenuSettingsButton;
    public static Button pauseMenuSettingsButton;

    private static bool uiReadySubscribed;

    static readonly FieldInfo _mainMenuSettingsButtonField = typeof(UIMainMenu)
        .GetField("settingsButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo _mainMenuExitGameButtonField = typeof(UIMainMenu)
        .GetField("exitGameButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo _pauseMenuSettingsButtonField = typeof(UIPauseMenu)
        .GetField("settingsButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

    static readonly FieldInfo _pauseMenuServerBrowserButtonField = typeof(UIPauseMenu)
        .GetField("serverBrowserButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

    private static void AddReskinManagerMenuButtonToPauseMenu(UIPauseMenu pauseMenu)
    {
        VisualElement containerVisualElement = pauseMenuSettingsButton.parent;

        if (containerVisualElement == null)
        {
            Plugin.LogError("Container VisualElement not found (parent of settingsButton missing)!");
            return;
        }

        if (containerVisualElement.Q<Button>(ButtonName) != null) return;

        Button reskinMenuButton = CreateReskinManagerMenuButton(pauseMenuSettingsButton);

        // Place the button directly below the native SERVER BROWSER button.
        var serverBrowserButton = (Button)_pauseMenuServerBrowserButtonField?.GetValue(pauseMenu);
        if (serverBrowserButton != null)
        {
            int idx = containerVisualElement.IndexOf(serverBrowserButton);
            if (idx >= 0)
            {
                containerVisualElement.Insert(idx + 1, reskinMenuButton);
                return;
            }
        }

        // Fallback: near the top of the menu.
        containerVisualElement.Insert(1, reskinMenuButton);
    }

    private static void AddReskinManagerMenuButtonToMainMenu(UIMainMenu mainMenu)
    {
        // Follow QuickChatPlus pattern: find button container from a known button
        Button exitGameButton = (Button)_mainMenuExitGameButtonField?.GetValue(mainMenu);
        VisualElement containerVisualElement = mainMenuSettingsButton.parent;

        if (containerVisualElement == null)
        {
            Plugin.LogError("Container VisualElement not found (parent of settingsButton missing)!");
            return;
        }

        if (containerVisualElement.Q<Button>(ButtonName) != null) return;

        Button reskinMenuButton = CreateReskinManagerMenuButton(mainMenuSettingsButton);

        // Insert before exit game button if possible
        if (exitGameButton != null)
        {
            int exitIndex = containerVisualElement.IndexOf(exitGameButton);
            if (exitIndex >= 0)
            {
                containerVisualElement.Insert(exitIndex, reskinMenuButton);
                return;
            }
        }

        // Fallback: insert after settings
        int settingsIndex = containerVisualElement.IndexOf(mainMenuSettingsButton);
        if (settingsIndex >= 0)
        {
            containerVisualElement.Insert(settingsIndex + 1, reskinMenuButton);
        }
        else
        {
            containerVisualElement.Add(reskinMenuButton);
        }
    }

    private static Button CreateReskinManagerMenuButton(Button referenceButton)
    {
        Button button = new Button();
        button.name = ButtonName;
        button.text = "RESKIN MANAGER";

        // Copy USS classes from existing button to match the stylesheet
        foreach (string cls in referenceButton.GetClasses())
        {
            button.AddToClassList(cls);
        }

        button.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));

        UITools.AddHoverEffectsForButton(button);
        button.RegisterCallback<ClickEvent>(MainMenuOpenReskinManagerClickHandler);

        return button;

        void MainMenuOpenReskinManagerClickHandler(ClickEvent evt)
        {
            ReskinManagerMenu.Show();
        }
    }

    // b1494: the views only have their elements after UIManager's UIReady, which can come
    // after plugin enable (local Plugins load in AfterSceneLoad, before UIManager.Start), and
    // fires again on every UI reload with a fresh tree. Inject now if ready, and on each UIReady.
    public static void Setup()
    {
        Plugin.Log($"ReskinManagerMenuAccessButtons::Setup()");
        if (!uiReadySubscribed)
        {
            uiReadySubscribed = true;
            EventManager.Subscribe<UIReady>(OnUIReady);
        }
        TryInject();
    }

    private static void OnUIReady(UIReady message)
    {
        TryInject();
    }

    // Reverts Setup: stops listening for UIReady and removes the injected button from the
    // main and pause menus, so the next Setup (plugin re-enable) starts from scratch.
    public static void Teardown()
    {
        if (uiReadySubscribed)
        {
            try { EventManager.Unsubscribe<UIReady>(OnUIReady); }
            catch (System.Exception e) { Plugin.LogError($"ReskinManagerMenuAccessButtons unsubscribe failed: {e}"); }
            uiReadySubscribed = false;
        }

        RemoveInjectedButton(mainMenuSettingsButton?.parent);
        RemoveInjectedButton(pauseMenuSettingsButton?.parent);
        // The reference buttons may be stale after a UI reload; also search the live views.
        RemoveInjectedButton(UITools.GetView<UIMainMenu>()?.View);
        RemoveInjectedButton(UITools.GetView<UIPauseMenu>()?.View);

        mainMenu = null;
        mainMenuSettingsButton = null;
        pauseMenuSettingsButton = null;
    }

    private static void RemoveInjectedButton(VisualElement root)
    {
        if (root == null) return;
        try
        {
            // Collect first: removing while the query walks the tree would skip siblings.
            foreach (var button in root.Query<Button>(ButtonName).ToList())
                button.RemoveFromHierarchy();
        }
        catch (System.Exception e)
        {
            Plugin.LogError($"Removing the Reskin Manager button failed: {e}");
        }
    }

    private static void TryInject()
    {
        try
        {
            mainMenu = UITools.GetView<UIMainMenu>();
            var pauseMenu = UITools.GetView<UIPauseMenu>();
            ReskinManagerMenu.uiMainMenu = mainMenu;
            if (mainMenu == null || pauseMenu == null || !mainMenu.IsInitialized || !pauseMenu.IsInitialized)
                return;

            // Register the menu's own view now so its (empty) host is attached before the
            // first click, instead of one frame after it.
            ReskinManagerMenu.EnsureView();

            LocateReferenceButtons(pauseMenu);
            if (pauseMenuSettingsButton != null)
                AddReskinManagerMenuButtonToPauseMenu(pauseMenu);
            if (mainMenuSettingsButton != null)
                AddReskinManagerMenuButtonToMainMenu(mainMenu);
        }
        catch (System.Exception e)
        {
            Plugin.LogError($"ReskinManagerMenuAccessButtons injection failed: {e}");
        }
    }

    private static void LocateReferenceButtons(UIPauseMenu pauseMenu)
    {
        mainMenuSettingsButton = (Button)_mainMenuSettingsButtonField?.GetValue(mainMenu);
        Plugin.Log($"Located main menu settings button: {mainMenuSettingsButton}");
        pauseMenuSettingsButton = (Button)_pauseMenuSettingsButtonField?.GetValue(pauseMenu);
        Plugin.Log($"Located pause menu settings button: {pauseMenuSettingsButton}");
    }
}
