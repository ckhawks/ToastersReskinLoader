using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.api;
using ToasterReskinLoader.swappers;
using ToasterReskinLoader.ui.sections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;
using Object = UnityEngine.Object;

namespace ToasterReskinLoader.ui;

public static class ReskinManagerMenu
{
    public static VisualElement rootContainer;
    public static VisualElement mainContainer;
    public static UIMainMenu uiMainMenu;

    public static ScrollView sidebarScrollView;
    public static VisualElement contentScrollViewContent;
    
    // menu state
    private static readonly string[] builtinSections = {"Packs", "Presets", "Appearance", "Players", "Sticks", "Tapes", "Skaters", "Goalies", "Pucks", "Puck FX", "Arena",
        "Skybox",
        "Minimap", "Chat", "Scoreboard", "Player HUD", "Rendering", "Interface", "Fixes",
        "Server Browser", "Multiplayer", "Input & Camera", "Developer",
        "Extras", "Privacy", "About" };

    // The built-in sections plus any pages other mods registered via the public API, appended
    // in registry order. Selection is by index into this combined list, so the order other code
    // sees must stay consistent while the menu is open (the registry only changes at mod load).
    public static string[] sections
    {
        get
        {
            var panels = SettingsPanelRegistry.Panels;
            if (panels.Count == 0) return builtinSections;
            var list = new List<string>(builtinSections);
            foreach (var p in panels) list.Add(p.Title);
            return list.ToArray();
        }
    }
    public static int selectedSectionIndex = 0;

    // Rebuild the sidebar when a mod registers/unregisters a panel after the menu already exists
    // (the common case — registration at load — is picked up by Create reading the registry).
    static ReskinManagerMenu()
    {
        SettingsPanelRegistry.OnChanged += () =>
        {
            if (sidebarScrollView != null) PopulateSidebar();
        };
    }

    // One row of the sidebar: a bucket divider (labeled separator line), a collapsible group
    // (header + indented child sections), or a standalone top-level section button.
    private enum SidebarKind { Divider, Group, Item }

    private readonly struct SidebarEntry
    {
        public readonly SidebarKind Kind;
        public readonly string Label;   // bucket label / group header / section name
        public readonly string[] Items; // child sections (Group only)

        private SidebarEntry(SidebarKind kind, string label, string[] items)
        {
            Kind = kind; Label = label; Items = items;
        }

        public static SidebarEntry Divider(string label) => new(SidebarKind.Divider, label, null);
        public static SidebarEntry Group(string label, params string[] items) => new(SidebarKind.Group, label, items);
        public static SidebarEntry Item(string name) => new(SidebarKind.Item, name, null);
    }

    // Visual sidebar layout, top to bottom. Three buckets separated by labeled dividers:
    // Appearance (your synced account look) on its own up top; the shareable reskin sections
    // in the middle; personal/local QoL settings, then extras, below. Every section name
    // referenced here must exist in `sections` above.
    private static readonly SidebarEntry[] sidebarLayout =
    {
        SidebarEntry.Item("Appearance"),

        SidebarEntry.Divider("Reskins"),
        SidebarEntry.Group("Library", "Packs", "Presets"),
        SidebarEntry.Group("Skins", "Players", "Pucks"),
        SidebarEntry.Group("Environment", "Arena", "Skybox", "Puck FX"),

        SidebarEntry.Divider("Tweaks"),
        // Personal/local settings (stored in the settings profile), grouped by topic.
        SidebarEntry.Group("HUD", "Minimap", "Chat", "Scoreboard", "Player HUD"),
        SidebarEntry.Group("Game", "Rendering", "Interface", "Fixes", "Input & Camera"),
        SidebarEntry.Group("Online", "Server Browser", "Multiplayer"),
        SidebarEntry.Item("Developer"),

        SidebarEntry.Divider("More"),
        SidebarEntry.Item("Extras"),
        SidebarEntry.Item("Privacy"),
        SidebarEntry.Item("About"),
    };

    // Section name -> its sidebar button, so selection restyling works regardless of grouping.
    private static readonly Dictionary<string, Button> sectionButtons = new();

    // True while the menu is open. Drives ReskinManagerMenuView.ShouldBeVisible and the
    // ShouldBeVisible postfixes at the bottom of this file that hide the game screens the
    // menu covers.
    public static bool IsOpen { get; private set; }

    private static ReskinManagerMenuView view;

    // b1494 views have no Show()/Hide(), and UIManager recomputes UIState (mouse, game-input
    // blocking) every frame from the registered views, so the menu is a UIView of its own:
    // it frees the mouse while visible, is offered Escape (HandleCancel), and is re-attached
    // to the new root after a UI reload. Registering only queues the attach; UIManager does it
    // once its RootVisualElement exists.
    public static void EnsureView()
    {
        if (view != null) return;
        var go = new GameObject("TRL_ReskinManagerView");
        Object.DontDestroyOnLoad(go);
        view = go.AddComponent<ReskinManagerMenuView>();
        UIManager.RegisterView(view);
    }

    // Called from ReskinManagerMenuView.ResolveView on every attach, with the current UI root.
    // Builds only the empty full-screen host; the menu itself is built on first Show.
    internal static VisualElement AttachTo(VisualElement uiRoot)
    {
        rootContainer?.RemoveFromHierarchy();
        mainContainer = null;
        sidebarScrollView = null;
        contentScrollViewContent = null;

        rootContainer = new VisualElement();
        rootContainer.name = "TRLReskinManager";
        rootContainer.style.position = Position.Absolute;
        rootContainer.style.left = 0;
        rootContainer.style.top = 0;
        rootContainer.style.right = 0;
        rootContainer.style.bottom = 0;
        rootContainer.style.flexDirection = FlexDirection.Row;
        rootContainer.style.alignItems = Align.Center;
        rootContainer.style.justifyContent = Justify.FlexStart;
        rootContainer.pickingMode = PickingMode.Ignore;
        uiRoot.Add(rootContainer);

        if (IsOpen)
        {
            Create();
            ApplyOpenStyle(true);
        }
        else
        {
            ApplyOpenStyle(false);
        }
        return rootContainer;
    }

    private static void ApplyOpenStyle(bool open)
    {
        if (rootContainer != null)
        {
            rootContainer.visible = open;
            rootContainer.enabledSelf = open;
            rootContainer.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
        }
        if (mainContainer != null)
        {
            mainContainer.visible = open;
            mainContainer.enabledSelf = open;
            mainContainer.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }

    public static void Show()
    {
        // The game screens behind the menu (main menu + footer, or pause menu + game state +
        // minimap in game) hide themselves through the ShouldBeVisible postfixes while IsOpen,
        // and the menu view frees the mouse while visible.
        // TRL edits must land on the real profile, not the blank one shown in the vanilla menu.
        VanillaAppearanceMode.Exit();
        IsOpen = true;
        EnsureView();

        if (rootContainer != null)
        {
            if (mainContainer == null)
            {
                Create();
            }
            else
            {
                CreateContentForSection(selectedSectionIndex);
            }
            ApplyOpenStyle(true);
        }

        if (ChangingRoomHelper.IsInMainMenu())
        {
            ChangingRoomHelper.ShowBaseFocus();
        }
    }

    public static void Hide()
    {
        // Screen navigation was never changed, so clearing IsOpen brings back whatever the
        // menu covered: the main menu, or the pause menu in game.
        IsOpen = false;
        PuckPreview.Hide();
        ApplyOpenStyle(false);

        if (ChangingRoomHelper.IsInMainMenu())
        {
            ChangingRoomHelper.Unfocus();
            ChangingRoomHelper.ResetPreviewContext();
        }
    }

    // Reverts EnsureView/Show: closes the menu, unregisters its UIView (which detaches the
    // host from the UI root), destroys the view GameObject and drops every cached element, so
    // a later EnsureView (plugin re-enable) builds a fresh view. Safe if never initialized.
    public static void Teardown()
    {
        if (IsOpen)
        {
            try { Hide(); }
            catch (Exception e) { Plugin.LogError($"ReskinManagerMenu hide on teardown failed: {e}"); }
        }
        IsOpen = false;

        if (view != null)
        {
            try { UIManager.UnregisterView(view); }
            catch (Exception e) { Plugin.LogError($"ReskinManagerMenu view unregister failed: {e}"); }
            try { Object.Destroy(view.gameObject); }
            catch (Exception e) { Plugin.LogError($"ReskinManagerMenu view destroy failed: {e}"); }
            view = null;
        }

        try { rootContainer?.RemoveFromHierarchy(); }
        catch (Exception e) { Plugin.LogError($"ReskinManagerMenu root removal failed: {e}"); }

        rootContainer = null;
        mainContainer = null;
        sidebarScrollView = null;
        contentScrollViewContent = null;
        uiMainMenu = null;
        sectionButtons.Clear();
        SettingsSearch.Reset();
    }

    // Builds the menu into rootContainer (created by AttachTo).
    public static void Create()
    {
        mainContainer = new VisualElement();
        mainContainer.style.backgroundColor = new StyleColor(new Color(0.196f, 0.196f,0.196f, 1));
        mainContainer.style.marginLeft = new StyleLength(new Length(40));
        mainContainer.style.maxWidth = new StyleLength(new Length(45, LengthUnit.Percent));
        mainContainer.style.minWidth = new StyleLength(new Length(45, LengthUnit.Percent));
        mainContainer.style.maxHeight = new StyleLength(new Length(75, LengthUnit.Percent));
        mainContainer.style.minHeight = new StyleLength(new Length(75, LengthUnit.Percent));
        mainContainer.pickingMode = PickingMode.Position;
        
        VisualElement titleContainer = new VisualElement();
        titleContainer.style.flexDirection = FlexDirection.Row;
        titleContainer.style.justifyContent = Justify.SpaceBetween;
        titleContainer.style.alignItems = Align.Center;
        titleContainer.style.minHeight = 74;
        titleContainer.style.maxHeight = 74;
        titleContainer.style.height = 74;
        titleContainer.style.paddingLeft = 10;
        titleContainer.style.paddingTop = 10;
        titleContainer.style.paddingRight = 10;
        titleContainer.style.paddingBottom = 10;
        titleContainer.style.backgroundColor = new StyleColor(new Color(0.14f, 0.14f, 0.14f));
        
        // Title + version grouped in their own row so the container's SpaceBetween keeps
        // them together on the left (otherwise the version floats to the center).
        VisualElement titleGroup = new VisualElement();
        titleGroup.style.flexDirection = FlexDirection.Row;
        titleGroup.style.alignItems = Align.FlexEnd;
        titleContainer.Add(titleGroup);
        Label title = new Label("Reskin Manager");
        title.style.fontSize = 30;
        title.style.color = Color.white;
        titleGroup.Add(title);
        // Version shown alongside the title (also surfaced in the About section).
        Label versionLabel = new Label($"v{Plugin.MOD_VERSION}");
        versionLabel.style.fontSize = 14;
        versionLabel.style.color = Color.white;
        versionLabel.style.opacity = 0.5f;
        versionLabel.style.marginLeft = 8;
        versionLabel.style.marginBottom = 5;
        titleGroup.Add(versionLabel);
        Button reloadButton = new Button();
        reloadButton.text = "Reload";
        reloadButton.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
        reloadButton.style.paddingLeft = 8;
        reloadButton.style.paddingTop = 8;
        reloadButton.style.paddingRight = 8;
        reloadButton.style.paddingBottom = 8;
        UITools.AddHoverEffectsForButton(reloadButton);
        reloadButton.RegisterCallback<ClickEvent>(new EventCallback<ClickEvent>(ReloadButtonClickHandler));
        void ReloadButtonClickHandler(ClickEvent evt)
        {
            try
            {
                void reload()
                {
                    Plugin.Log($"Reloading packs, profile, and textures...");
                    // A slider edit inside its debounce window hasn't been written yet, and
                    // LoadProfile below overwrites the in-memory profile. Commit first so
                    // Reload doesn't silently throw away the value the user just dragged.
                    UITools.FlushPendingSliderSaves();
                    ReskinRegistry.ReloadPacks();
                    Plugin.LogDebug($"Reloading profile...");
                    ReskinProfileManager.LoadProfile();
                    Plugin.LogDebug($"Clearing texture cache...");
                    TextureManager.ClearTextureCache();
                    Plugin.LogDebug($"Loading textures for active reskins...");
                    ReskinProfileManager.LoadTexturesForActiveReskins();
                    Plugin.LogDebug($"Setting all swappers...");
                    SwapperManager.SetAll();
                    // In the locker room SetAll doesn't touch the preview mannequin, whose
                    // materials still reference the textures ClearTextureCache just destroyed
                    // (black player / invisible stick). Re-drive the preview so it re-binds the
                    // freshly reloaded textures. No-op outside the main menu.
                    ChangingRoomHelper.RefreshPreview();
                    Plugin.LogDebug($"Recreating content for selecting section...");
                    CreateContentForSection(selectedSectionIndex);
                    Plugin.Log($"Reload complete!");
                    reloadButton.text = "Reloaded!";
                    reloadButton.SetEnabled(false);
                    reloadButton.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f, 0.5f));

                    void postreload()
                    {
                        reloadButton.text = "Reload";
                        reloadButton.SetEnabled(true);
                        reloadButton.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
                    }
                    
                    contentScrollViewContent.schedule.Execute(postreload).ExecuteLater(2000);
                }
                reloadButton.text = "Reloading...";
                contentScrollViewContent.schedule.Execute(reload).ExecuteLater(10);
            }
            catch (Exception e)
            {
                Plugin.LogError($"Failed to reload packs: {e.Message}");
                reloadButton.text = "Reload Error";
            }
        }
        // Save indicator + Reload grouped on the right, so SpaceBetween keeps the indicator
        // immediately left of the button instead of floating it to the center.
        VisualElement reloadGroup = new VisualElement();
        reloadGroup.style.flexDirection = FlexDirection.Row;
        reloadGroup.style.alignItems = Align.Center;
        reloadGroup.Add(BuildSaveIndicator());
        reloadGroup.Add(reloadButton);
        titleContainer.Add(reloadGroup);
        mainContainer.Add(titleContainer);
        
        VisualElement pageContainer = new VisualElement();
        pageContainer.style.flexDirection = FlexDirection.Row;
        pageContainer.style.maxWidth = new StyleLength(new Length(100, LengthUnit.Percent));
        pageContainer.style.minWidth = new StyleLength(new Length(100, LengthUnit.Percent));
        pageContainer.style.width = new StyleLength(new Length(100, LengthUnit.Percent));
        pageContainer.style.flexGrow = 1; // Take all available space, pushing bottom row to the bottom
        mainContainer.Add(pageContainer);


        VisualElement sidebarContainer = new VisualElement();
        sidebarContainer.style.flexDirection = FlexDirection.Column;
        sidebarContainer.style.minWidth = new StyleLength(new Length(30, LengthUnit.Percent));
        sidebarContainer.style.maxWidth = new StyleLength(new Length(30, LengthUnit.Percent));
        sidebarContainer.style.width = new StyleLength(new Length(30, LengthUnit.Percent));
        sidebarContainer.style.maxHeight = new StyleLength(new Length(100, LengthUnit.Percent));
        sidebarContainer.style.minHeight = new StyleLength(new Length(100, LengthUnit.Percent));
        sidebarContainer.style.height = new StyleLength(new Length(100, LengthUnit.Percent));
        pageContainer.Add(sidebarContainer);
        
        sidebarScrollView = new ScrollView(ScrollViewMode.Vertical);
        // B1117's scrollbars sit beside content instead of overlapping, which shrinks
        // the content width and can spawn a phantom horizontal scrollbar (the "extra
        // space"). Force vertical-only and trim the content-container's default padding.
        sidebarScrollView.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
        sidebarScrollView.contentContainer.style.paddingRight = 0;
        sidebarScrollView.contentContainer.style.paddingLeft = 0;
        // The viewport carries a small default right-padding/margin from the game USS, which
        // leaves a gap between the full-width sidebar rows and the vertical scrollbar. Zero it
        // (and the scroller's own left margin) so the rows run flush up to the scrollbar.
        sidebarScrollView.contentViewport.style.paddingRight = 0;
        sidebarScrollView.contentViewport.style.marginRight = 0;
        sidebarScrollView.verticalScroller.style.marginLeft = 0;
        sidebarScrollView.style.backgroundColor = new StyleColor(new Color(64f / 255f, 64f / 255f, 64f / 255f, 1));
        // Search box pinned above the scrolling page list; the list takes the rest.
        sidebarScrollView.style.flexGrow = 1;
        sidebarScrollView.style.flexShrink = 1;
        sidebarContainer.Add(SettingsSearch.CreateSearchBox());
        sidebarContainer.Add(sidebarScrollView);
        PopulateSidebar();

        VisualElement contentContainer = new VisualElement();
        contentContainer.style.flexDirection = FlexDirection.Column;
        contentContainer.style.minHeight = new StyleLength(new Length(100, LengthUnit.Percent));
        contentContainer.style.maxHeight = new StyleLength(new Length(100, LengthUnit.Percent));
        contentContainer.style.height = new StyleLength(new Length(100, LengthUnit.Percent));
        contentContainer.style.maxWidth = new StyleLength(new Length(70, LengthUnit.Percent));
        contentContainer.style.minWidth = new StyleLength(new Length(70, LengthUnit.Percent));
        contentContainer.style.width = new StyleLength(new Length(70, LengthUnit.Percent));
        pageContainer.Add(contentContainer);
        ScrollView contentScrollView = new ScrollView(ScrollViewMode.Vertical);
        contentScrollView.style.flexDirection = FlexDirection.Column;
        contentScrollView.style.maxWidth = new StyleLength(new Length(100, LengthUnit.Percent));
        contentScrollView.style.overflow = Overflow.Hidden;
        contentScrollView.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
        contentScrollViewContent = new VisualElement();
        contentScrollViewContent.style.flexDirection = FlexDirection.Column;
        contentScrollViewContent.style.paddingLeft = 16;
        contentScrollViewContent.style.paddingTop = 16;
        contentScrollViewContent.style.paddingRight = 16;
        contentScrollViewContent.style.paddingBottom = 16;
        contentScrollView.Add(contentScrollViewContent);
        contentContainer.Add(contentScrollView);
        CreateContentForSection(selectedSectionIndex);
        
        VisualElement bottomRow = new VisualElement();
        bottomRow.style.flexDirection = FlexDirection.Row;
        bottomRow.style.justifyContent = Justify.FlexEnd;
        bottomRow.style.minHeight = 74;
        bottomRow.style.maxHeight = 74;
        bottomRow.style.paddingLeft = 10;
        bottomRow.style.paddingRight = 10;
        bottomRow.style.paddingTop = 10;
        bottomRow.style.paddingBottom = 10;
        bottomRow.style.backgroundColor = new StyleColor(new Color(0.14f, 0.14f, 0.14f));
        
        Button closeButton = new Button();
        closeButton.text = "CLOSE";
        closeButton.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
        closeButton.style.unityTextAlign = TextAnchor.MiddleLeft;
        closeButton.style.width = 250;
        closeButton.style.minWidth = 250;
        closeButton.style.maxWidth = 250;
        closeButton.style.height = 50;
        closeButton.style.minHeight = 50;
        closeButton.style.maxHeight = 50;
        closeButton.style.paddingTop = 12;
        closeButton.style.paddingBottom = 12;
        closeButton.style.paddingLeft = 16;
        closeButton.style.paddingRight = 16;
        UITools.AddHoverEffectsForButton(closeButton);
        closeButton.RegisterCallback<ClickEvent>(CloseButtonClickHandler);
        
        bottomRow.Add(closeButton);
        mainContainer.Add(bottomRow);
        rootContainer.Add(mainContainer);
        return;

        static void CloseButtonClickHandler(ClickEvent evt)
        {
            Hide();
        }
    }

    public static void CreateContentForSection(int sectionIndex)
    {
        // Tear down the locker-room puck preview when leaving the Pucks section.
        // PucksSection re-shows it below when that section is the one being built.
        PuckPreview.Hide();

        contentScrollViewContent.Clear(); // discard existing content
        Label contentSectionTitle = new Label(sections[sectionIndex]);
        contentSectionTitle.style.fontSize = 30;
        contentSectionTitle.style.color = Color.white;
        contentScrollViewContent.Add(contentSectionTitle);

        ChangingRoomHelper.ShowBaseFocus();

        switch (sections[sectionIndex])
        {
            case "Packs":
                PacksSection.CreateSection(contentScrollViewContent);
                break;
            case "Presets":
                PresetsSection.CreateSection(contentScrollViewContent);
                break;
            case "Players":
                PlayersSection.CreateSection(contentScrollViewContent);
                break;
            case "Skaters":
                SkatersSection.CreateSection(contentScrollViewContent);
                break;
            case "Sticks":
                SticksSection.CreateSection(contentScrollViewContent);
                break;
            case "Pucks":
                PucksSection.CreateSection(contentScrollViewContent);
                break;
            case "Arena":
                ArenaSection.CreateSection(contentScrollViewContent);
                break;
            case "About":
                AboutSection.CreateSection(contentScrollViewContent);
                break;
            case "Skybox":
                SkyboxSection.CreateSection(contentScrollViewContent);
                break;
            case "Goalies":
                GoaliesSection.CreateSection(contentScrollViewContent);
                break;
            case "Tapes":
                TapesSection.CreateSection(contentScrollViewContent);
                break;
            case "Puck FX":
                PuckFXSection.CreateSection(contentScrollViewContent);
                break;
            case "Appearance":
                PlayerCustomizationSection.CreateSection(contentScrollViewContent);
                break;
            case "Minimap":
                MinimapSection.CreateSection(contentScrollViewContent);
                break;
            case "Chat":
                ChatSection.CreateSection(contentScrollViewContent);
                break;
            case "Scoreboard":
                ScoreboardSection.CreateSection(contentScrollViewContent);
                break;
            case "Player HUD":
                PlayerHudSection.CreateSection(contentScrollViewContent);
                break;
            case "Rendering":
                RenderingSection.CreateSection(contentScrollViewContent);
                break;
            case "Interface":
                InterfaceSection.CreateSection(contentScrollViewContent);
                break;
            case "Fixes":
                FixesSection.CreateSection(contentScrollViewContent);
                break;
            case "Server Browser":
                ServerBrowserSection.CreateSection(contentScrollViewContent);
                break;
            case "Multiplayer":
                MultiplayerSection.CreateSection(contentScrollViewContent);
                break;
            case "Input & Camera":
                InputCameraSection.CreateSection(contentScrollViewContent);
                break;
            case "Developer":
                DeveloperSection.CreateSection(contentScrollViewContent);
                break;
            case "Extras":
                ExtrasSection.CreateSection(contentScrollViewContent);
                break;
            case "Privacy":
                PrivacySection.CreateSection(contentScrollViewContent);
                break;
            default:
                // Externally registered panel? Hand it the content container to fill. Wrapped so a
                // misbehaving third-party panel renders an error note instead of breaking the menu.
                var external = FindExternalPanel(sections[sectionIndex]);
                if (external != null)
                {
                    try
                    {
                        external.Build(contentScrollViewContent);
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError($"External settings panel '{external.Id}' threw while building: {e}");
                        var err = new Label("This plugin's settings page failed to load.");
                        err.style.color = new Color(1f, 0.5f, 0.4f);
                        err.style.whiteSpace = WhiteSpace.Normal;
                        err.style.marginTop = 20;
                        contentScrollViewContent.Add(err);
                    }
                    break;
                }

                Label contentSectionDummyText = new Label("This section does not yet exist.");
                contentSectionDummyText.style.fontSize = 14;
                contentSectionDummyText.style.color = Color.white;
                contentSectionDummyText.style.marginTop = 20;
                contentScrollViewContent.Add(contentSectionDummyText);
                break;
        }
    }
    public static void UpdateToSection(int sectionIndex)
    {
        ChangingRoomHelper.Scan();
        SettingsSearch.ClearSilently();
        int oldSectionIndex = selectedSectionIndex;
        selectedSectionIndex = sectionIndex;

        // The minimap shows itself on the Minimap tab so the user can preview changes
        // (in game only): see UIMinimapShouldBeVisiblePatch, which reads selectedSectionIndex.

        CreateContentForSection(sectionIndex);

        if (sectionButtons.TryGetValue(sections[oldSectionIndex], out var oldSectionButton))
            ApplySidebarButtonStyle(oldSectionButton, false);
        if (sectionButtons.TryGetValue(sections[sectionIndex], out var newSectionButton))
            ApplySidebarButtonStyle(newSectionButton, true);
    }

    public static void UpdateToSectionByName(string name)
    {
        int idx = Array.IndexOf(sections, name);
        if (idx >= 0) UpdateToSection(idx);
    }

    // How long the "Saved!" confirmation stays up before clearing itself.
    private const long SavedFlashMs = 1000;

    /// <summary>
    /// The save-state text that sits left of the Reload button. Silence means everything is
    /// on disk: it only speaks up while a slider edit is still inside its debounce window,
    /// for a brief confirmation on write, and on failure — which is otherwise invisible,
    /// since both save paths swallow their exceptions into the log.
    /// </summary>
    private static VisualElement BuildSaveIndicator()
    {
        Label indicator = new Label();
        indicator.style.fontSize = 16;
        indicator.style.marginRight = 10;
        indicator.style.unityTextAlign = TextAnchor.MiddleRight;

        IVisualElementScheduledItem clearSaved = null;

        void Render()
        {
            switch (core.SaveStatus.State)
            {
                case core.SaveState.Pending:
                    indicator.text = "Unsaved";
                    indicator.style.color = new StyleColor(new Color(0.6f, 0.6f, 0.6f));
                    break;
                case core.SaveState.Saved:
                    indicator.text = "Saved!";
                    indicator.style.color = new StyleColor(new Color(0.45f, 0.85f, 0.45f));
                    // Re-armed on every save so a rapid second write extends the flash
                    // rather than being cut short by the first timer.
                    clearSaved?.Pause();
                    clearSaved = indicator.schedule.Execute(core.SaveStatus.ClearSaved);
                    clearSaved.ExecuteLater(SavedFlashMs);
                    break;
                case core.SaveState.Failed:
                    indicator.text = "Save failed";
                    indicator.style.color = new StyleColor(new Color(0.9f, 0.35f, 0.35f));
                    break;
                default:
                    indicator.text = string.Empty;
                    break;
            }
        }

        // Only subscribed while the menu is on screen. Delegate equality is by target +
        // method, so the local function unsubscribes cleanly across the two conversions.
        indicator.RegisterCallback<AttachToPanelEvent>(evt =>
        {
            core.SaveStatus.Changed += Render;
            Render();
        });
        indicator.RegisterCallback<DetachFromPanelEvent>(evt =>
        {
            core.SaveStatus.Changed -= Render;
        });

        return indicator;
    }

    private static void ApplySidebarButtonStyle(Button button, bool selected)
    {
        button.style.backgroundColor = new StyleColor(selected
            ? new Color(0.7f, 0.7f, 0.7f)
            : new Color(0.25f, 0.25f, 0.25f));
        button.style.color = selected ? Color.black : Color.white;
        // The right-aligned tag doesn't reliably inherit the button color, so set it
        // explicitly here too (covers the selected/idle states; hover is handled inline).
        ApplyTagColor(button, selected);
    }

    // Tints the optional right-aligned tag label: solid black when the row is
    // hovered/selected, dimmed white otherwise so it reads as a quiet secondary tag.
    private static void ApplyTagColor(Button button, bool active)
    {
        var tag = button.Q<Label>();
        if (tag == null) return;
        tag.style.color = active ? Color.black : Color.white;
        tag.style.opacity = active ? 1f : 0.4f;
    }

    // (Re)builds the sidebar buttons from the static layout plus any externally registered
    // panels. Safe to call again after a panel registers/unregisters while the menu is open.
    private static void PopulateSidebar()
    {
        if (sidebarScrollView == null) return;

        sidebarScrollView.Clear();
        sectionButtons.Clear();
        foreach (var entry in sidebarLayout)
        {
            switch (entry.Kind)
            {
                case SidebarKind.Divider:
                    sidebarScrollView.Add(MakeBucketDivider(entry.Label));
                    break;

                case SidebarKind.Item:
                    sidebarScrollView.Add(MakeSectionButton(entry.Label, 15));
                    break;

                case SidebarKind.Group:
                    // Grouping now reads as a right-aligned tag on each row, so the buttons sit
                    // flush (paddingLeft 15) like standalone items rather than indented under a heading.
                    foreach (var name in entry.Items)
                        sidebarScrollView.Add(MakeSectionButton(name, 15, entry.Label));
                    break;
            }
        }

        // Pages contributed by other mods, in their own bucket at the bottom. Each panel's
        // optional Group renders as the per-row right-aligned tag, matching the built-in rows.
        var panels = SettingsPanelRegistry.Panels;
        if (panels.Count > 0)
        {
            sidebarScrollView.Add(MakeBucketDivider("Plugins"));
            foreach (var p in panels)
                sidebarScrollView.Add(MakeSectionButton(p.Title, 15, p.Group));
        }
    }

    // Registered external panel whose Title matches the given section name, or null.
    private static SettingsPanelRegistration FindExternalPanel(string title)
    {
        foreach (var p in SettingsPanelRegistry.Panels)
            if (p.Title == title) return p;
        return null;
    }

    // `tag`, when set, renders a quiet right-aligned label inside the button (e.g. "LIBRARY"
    // on the Packs/Presets rows) so the sub-category reads per-row instead of as a heading.
    private static Button MakeSectionButton(string name, int paddingLeft, string tag = null)
    {
        var button = new Button { name = $"{name}SidebarButton", text = name };
        button.style.width = new StyleLength(new Length(100, LengthUnit.Percent));
        button.style.minWidth = new StyleLength(new Length(100, LengthUnit.Percent));
        button.style.maxWidth = new StyleLength(new Length(100, LengthUnit.Percent));
        button.style.minHeight = 50;
        button.style.maxHeight = 50;
        button.style.height = 50;
        button.style.unityTextAlign = TextAnchor.MiddleLeft;
        button.style.paddingLeft = paddingLeft;

        if (tag != null)
        {
            // Absolutely positioned so it doesn't disturb the button's own left-aligned text.
            // Color/opacity are driven by ApplyTagColor so the tag goes solid black on
            // hover/selection and stays a dimmed secondary tag otherwise.
            var tagLabel = new Label(tag.ToUpperInvariant());
            tagLabel.style.position = Position.Absolute;
            tagLabel.style.right = 20;
            tagLabel.style.top = 0;
            tagLabel.style.bottom = 0;
            tagLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            tagLabel.style.fontSize = 10;
            tagLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            tagLabel.pickingMode = PickingMode.Ignore;
            button.Add(tagLabel);
        }

        ApplySidebarButtonStyle(button, name == sections[selectedSectionIndex]);

        button.RegisterCallback<MouseEnterEvent>(_ =>
        {
            button.style.backgroundColor = Color.white;
            button.style.color = Color.black;
            ApplyTagColor(button, true);
        });
        button.RegisterCallback<MouseLeaveEvent>(_ =>
            ApplySidebarButtonStyle(button, name == sections[selectedSectionIndex]));
        button.RegisterCallback<ClickEvent>(_ => UpdateToSectionByName(name));

        sectionButtons[name] = button;
        return button;
    }

    // Bucket separator: a darker full-width band with a left-aligned uppercase label and a
    // trailing line. Non-interactive — it visually splits the sidebar into its major groups
    // (Reskins / Display & Game / More). Label sits flush with the button text edge.
    private static VisualElement MakeBucketDivider(string label)
    {
        var row = new VisualElement();
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;
        row.style.marginTop = 22;
        row.style.paddingLeft = 15;
        row.style.paddingRight = 12;
        row.style.height = 35;
        row.style.minHeight = 35;
        row.style.maxHeight = 35;
        row.style.backgroundColor = new StyleColor(new Color(0.14f, 0.14f, 0.14f));
        row.pickingMode = PickingMode.Ignore;

        var text = new Label(label.ToUpperInvariant());
        text.style.fontSize = 13;
        text.style.unityFontStyleAndWeight = FontStyle.Bold;
        text.style.color = new Color(0.6f, 0.6f, 0.6f);
        text.pickingMode = PickingMode.Ignore;
        row.Add(text);

        // Line dropped for now — the darker band carries the separation. (1px line rendered
        // inconsistently, snapping to 2px on some dividers due to UIElements pixel rounding.)

        return row;
    }

    // Escape: UINavigator offers the cancel to every view's HandleCancel before navigating
    // (b1494 moved OnPauseActionPerformed off UIManager), so ReskinManagerMenuView consumes it
    // while the menu is open. Hide() then lets the pause menu reappear in game, as before.
    //
    // The old UIAnnouncements.Show postfix that re-forced the mouse during game-phase changes
    // is gone: UIState.IsMouseRequired is recomputed every frame from the views, and the menu
    // view requires the mouse for as long as it is visible.

    // While the menu is open, hide the game screens it covers (it used to Hide() them on open
    // and Show() them on close). Each type below declares its own ShouldBeVisible override.

    private static bool IsMinimapPreviewSection =>
        selectedSectionIndex >= 0
        && selectedSectionIndex < sections.Length
        && sections[selectedSectionIndex] == "Minimap";

    [HarmonyPatch(typeof(UIMainMenu), "ShouldBeVisible", MethodType.Getter)]
    private static class UIMainMenuShouldBeVisiblePatch
    {
        [HarmonyPostfix]
        static void Postfix(ref bool __result)
        {
            if (IsOpen) __result = false;
        }
    }

    [HarmonyPatch(typeof(UIFooter), "ShouldBeVisible", MethodType.Getter)]
    private static class UIFooterShouldBeVisiblePatch
    {
        [HarmonyPostfix]
        static void Postfix(ref bool __result)
        {
            if (IsOpen) __result = false;
        }
    }

    [HarmonyPatch(typeof(UIPauseMenu), "ShouldBeVisible", MethodType.Getter)]
    private static class UIPauseMenuShouldBeVisiblePatch
    {
        [HarmonyPostfix]
        static void Postfix(ref bool __result)
        {
            if (IsOpen) __result = false;
        }
    }

    [HarmonyPatch(typeof(UIGameState), "ShouldBeVisible", MethodType.Getter)]
    private static class UIGameStateShouldBeVisiblePatch
    {
        [HarmonyPostfix]
        static void Postfix(ref bool __result)
        {
            if (IsOpen) __result = false;
        }
    }

    // Hidden behind the menu, except on the Minimap tab in game, where it is forced on so
    // the user can preview minimap settings (the old code called minimap.Show() there).
    [HarmonyPatch(typeof(UIMinimap), "ShouldBeVisible", MethodType.Getter)]
    private static class UIMinimapShouldBeVisiblePatch
    {
        [HarmonyPostfix]
        static void Postfix(ref bool __result)
        {
            if (!IsOpen) return;
            __result = IsMinimapPreviewSection && GlobalStateManager.UIPhase == UIPhase.Playing;
        }
    }
}

// The Reskin Manager as a b1494 UIView (see ReskinManagerMenu.EnsureView).
public class ReskinManagerMenuView : UIView
{
    protected override string ViewName => "TRLReskinManagerView";

    protected override bool ShouldBeVisible => ReskinManagerMenu.IsOpen;

    // Keep chat / scoreboard / game input from reacting while the menu is up.
    public override bool BlocksGameInput => IsVisible;

    public override void Awake()
    {
        base.Awake();
        // Frees the mouse (UIState.IsMouseRequired) while the menu is visible.
        InputCapture = UIInputCapture.WhileVisible;
    }

    protected override VisualElement ResolveView(VisualElement root)
    {
        return ReskinManagerMenu.AttachTo(root);
    }

    // Escape closes the menu instead of navigating the game's screens.
    protected override bool HandleCancel()
    {
        if (!ReskinManagerMenu.IsOpen) return false;
        ReskinManagerMenu.Hide();
        return true;
    }
}
