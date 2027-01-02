using System.Collections.Generic;
using ToasterReskinLoader.api;
using ToasterReskinLoader.audio;
using ToasterReskinLoader.swappers;
using ToasterReskinLoader.ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui.sections;

public static class PlayerCustomizationSection
{
    private static int selectedBodyTypeIndex = 0;
    private static Color selectedSkinTone = GenderSwapper.SKIN_TONES[0];
    private static Color selectedHairColor = GenderSwapper.HAIR_COLORS[0];
    private static int selectedHatId = 0;
    private static int selectedHat2Id = 0;
    private static bool subscribedToLoad;

    /// <summary>Whether the local player has selected body type 2 (female model).</summary>
    public static bool IsFemaleBodyType => selectedBodyTypeIndex == 1;

    /// <summary>The local player's selected hat ID (-1 = none).</summary>
    public static int SelectedHatId => selectedHatId;

    /// <summary>The local player's hat in the given slot (0 = first, 1 = second). 0 = none.</summary>
    public static int SelectedHatInSlot(int slot) => slot == 0 ? selectedHatId : selectedHat2Id;

    /// <summary>The local player's selected skin tone color.</summary>
    public static Color SelectedSkinTone => selectedSkinTone;

    /// <summary>The local player's selected hair color.</summary>
    public static Color SelectedHairColor => selectedHairColor;

    // B1494: SettingsManager.UpdateBeardID/UpdateMustacheID are private and have no
    // Settings*ChangeRequested event (the game only changes them via ItemSelectRequested
    // for owned items). Invoke them by reflection so the value is saved and
    // BeardIDChanged/MustacheIDChanged still fire.
    private static readonly System.Reflection.MethodInfo _updateBeardIdMethod =
        HarmonyLib.AccessTools.Method(typeof(SettingsManager), "UpdateBeardID");
    private static readonly System.Reflection.MethodInfo _updateMustacheIdMethod =
        HarmonyLib.AccessTools.Method(typeof(SettingsManager), "UpdateMustacheID");

    private static void InvokeSettingsUpdate(System.Reflection.MethodInfo method, int value)
    {
        if (method == null)
        {
            Plugin.LogWarning("[PlayerCustomization] SettingsManager facial hair setter not found; choice not saved");
            return;
        }
        method.Invoke(null, new object[] { value });
    }

    private static readonly List<string> BODY_TYPE_CHOICES = new List<string> { "Body Type 1", "Body Type 2" };

    // Hat choices are driven by HatSwapper.AllHats

    /// <summary>
    /// Subscribe to the server appearance load event (called once).
    /// Updates static state and applies to locker room when data arrives.
    /// </summary>
    public static void SubscribeToServerLoad()
    {
        if (subscribedToLoad) return;
        subscribedToLoad = true;

        lastKnownLevel = AppearanceAPI.PlayerLevel;
        AppearanceAPI.OnLocalAppearanceLoaded += OnLocalAppearanceLoaded;
        // Rebuild the Appearance panel when unlocks change (XP bar + hat dropdown)
        AppearanceAPI.OnUnlocksChanged += OnUnlocksChanged;
    }

    /// <summary>
    /// Reverts SubscribeToServerLoad so a later call (plugin re-enable) subscribes again
    /// instead of stacking a second set of handlers.
    /// </summary>
    public static void Teardown()
    {
        if (!subscribedToLoad) return;
        subscribedToLoad = false;
        AppearanceAPI.OnLocalAppearanceLoaded -= OnLocalAppearanceLoaded;
        AppearanceAPI.OnUnlocksChanged -= OnUnlocksChanged;
    }

    // Level seen by the last unlocks-changed event, so a level-up can be told apart from a
    // plain unlock-set refresh.
    private static int lastKnownLevel;

    // Updates static state and applies to locker room when the saved appearance arrives.
    private static void OnLocalAppearanceLoaded(AppearanceAPI.AppearanceData data)
    {
        selectedBodyTypeIndex = data.bodyType;
        selectedSkinTone = data.skinTone;
        selectedHairColor = data.hairColor;
        selectedHatId = data.hatId;
        selectedHat2Id = data.hat2Id;
        Plugin.Log($"[Appearance] Loaded from server: bodyType={data.bodyType}, skin=({data.skinTone.r:F2},{data.skinTone.g:F2},{data.skinTone.b:F2}), hair=({data.hairColor.r:F2},{data.hairColor.g:F2},{data.hairColor.b:F2})");

        // Apply to locker room visuals only — don't POST back what we just loaded
        ApplyToLockerRoom(syncToServer: false);
    }

    private static void OnUnlocksChanged()
    {
        int currentLevel = AppearanceAPI.PlayerLevel;
        if (currentLevel != lastKnownLevel && lastKnownLevel > 0)
        {
            lastKnownLevel = currentLevel;
            if (ReskinManagerMenu.rootContainer != null && ReskinManagerMenu.rootContainer.visible)
                ReskinManagerMenu.Hide();
            return;
        }
        lastKnownLevel = currentLevel;

        if (ReskinManagerMenu.contentScrollViewContent != null
            && ReskinManagerMenu.sections[ReskinManagerMenu.selectedSectionIndex] == "Appearance")
            ReskinManagerMenu.CreateContentForSection(ReskinManagerMenu.selectedSectionIndex);
    }

    // Beard: -1 = none, 1536-1540
    private static readonly List<string> BEARD_CHOICES = new List<string>
    {
        "None", "Full", "Chin Curtain", "Goatee", "Mutton Chops", "Spade"
    };
    private static readonly int[] BEARD_IDS = { -1, 1536, 1537, 1538, 1539, 1540 };

    // Mustache: -1 = none, 1024-1030 (1028 "Toothbrush" intentionally excluded)
    private static readonly List<string> MUSTACHE_CHOICES = new List<string>
    {
        "None", "Chevron", "Lampshade", "Pencil", "Sheriff", "Walrus", "HQM"
    };
    private static readonly int[] MUSTACHE_IDS = { -1, 1024, 1025, 1026, 1027, 1029, 1030 };

    public static void CreateSection(VisualElement contentScrollViewContent)
    {
        bool inMenu = ChangingRoomHelper.IsInMainMenu();
        if (inMenu)
            ChangingRoomHelper.ShowBody();

        Label description = new Label();
        description.text = inMenu
            ? "Customize your player's appearance. These settings are synced to other players."
            : "You can change voice pitch here. Edit your player's look from the main menu.";
        description.style.fontSize = 14;
        description.style.color = new Color(0.7f, 0.7f, 0.7f);
        description.style.whiteSpace = WhiteSpace.Normal;
        description.style.marginTop = 8;
        description.style.marginBottom = 12;
        contentScrollViewContent.Add(description);

        // -- Backend warning --
        if (AppearanceAPI.BackendReachable == false)
        {
            Label backendWarning = new Label("Unable to reach appearance server — customizations may not save or load.");
            backendWarning.style.fontSize = 13;
            backendWarning.style.color = new Color(1f, 0.35f, 0.35f);
            backendWarning.style.whiteSpace = WhiteSpace.Normal;
            backendWarning.style.marginBottom = 8;
            contentScrollViewContent.Add(backendWarning);
        }

        // -- XP / Level Bar --
        AddXpBar(contentScrollViewContent);

        AddVoicePitch(contentScrollViewContent);

        // Controls container — disabled when in-game
        VisualElement controlsContainer = new VisualElement();
        if (!inMenu)
        {
            controlsContainer.SetEnabled(false);
            controlsContainer.style.opacity = 0.5f;
        }
        contentScrollViewContent.Add(controlsContainer);

        // -- Hat --
        AddSectionLabel(controlsContainer, "Hat");

        var hatNames = new List<string>();
        foreach (var h in HatSwapper.AllHats)
        {
            if (AppearanceAPI.IsHatUnlocked(h.Id))
                hatNames.Add(h.Name);
        }

        // If current hat isn't unlocked, fall back to "None"
        string currentHat = AppearanceAPI.IsHatUnlocked(selectedHatId)
            ? HatSwapper.GetHatName(selectedHatId)
            : "None";

        VisualElement hatRow = UITools.CreateConfigurationRow();
        hatRow.Add(UITools.CreateConfigurationLabel("Hat"));
        var hatDropdown = UITools.CreateStringDropdownField(hatNames, currentHat);
        hatDropdown.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            foreach (var h in HatSwapper.AllHats)
            {
                if (h.Name == evt.newValue)
                {
                    selectedHatId = h.Id;
                    // Same item can't be in both slots: moving it into slot 1 empties slot 2
                    if (selectedHat2Id == selectedHatId)
                        selectedHat2Id = 0;
                    ApplyToLockerRoom();
                    // Slot 2's choices depend on slot 1
                    if (AppearanceAPI.IsSecondHatSlotUnlocked)
                        ReskinManagerMenu.CreateContentForSection(ReskinManagerMenu.selectedSectionIndex);
                    break;
                }
            }
        });
        hatRow.Add(hatDropdown);
        controlsContainer.Add(hatRow);

        AddSecondHatRow(controlsContainer);

        // -- Body Type --
        AddSectionLabel(controlsContainer, "Body Type");

        VisualElement bodyRow = UITools.CreateConfigurationRow();
        bodyRow.Add(UITools.CreateConfigurationLabel("Body Model"));
        var bodyDropdown = UITools.CreateStringDropdownField(BODY_TYPE_CHOICES, BODY_TYPE_CHOICES[selectedBodyTypeIndex]);
        bodyDropdown.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            selectedBodyTypeIndex = evt.newValue == "Body Type 2" ? 1 : 0;
            ApplyToLockerRoom();
        });
        bodyRow.Add(bodyDropdown);
        controlsContainer.Add(bodyRow);

        // -- Skin Tone --
        AddSectionLabel(controlsContainer, "Skin Tone");
        AddColorPicker(controlsContainer, "Custom Skin Tone", GenderSwapper.SKIN_TONES, selectedSkinTone,
            color => { selectedSkinTone = color; ApplyToLockerRoom(); });

        // -- Facial Hair Style --
        AddSectionLabel(controlsContainer, "Facial Hair Style");

        // Get current game settings for defaults
        int currentBeardId = SettingsManager.BeardID;
        int currentMustacheId = SettingsManager.MustacheID;
        string currentBeard = GetNameFromId(currentBeardId, BEARD_IDS, BEARD_CHOICES);
        string currentMustache = GetNameFromId(currentMustacheId, MUSTACHE_IDS, MUSTACHE_CHOICES);

        VisualElement beardRow = UITools.CreateConfigurationRow();
        beardRow.Add(UITools.CreateConfigurationLabel("Beard"));
        var beardDropdown = UITools.CreateStringDropdownField(BEARD_CHOICES, currentBeard);
        beardDropdown.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            int idx = BEARD_CHOICES.IndexOf(evt.newValue);
            if (idx >= 0)
            {
                InvokeSettingsUpdate(_updateBeardIdMethod, BEARD_IDS[idx]);
                ChangingRoomHelper.SetBeardID(BEARD_IDS[idx]);
                ApplyToLockerRoom();
            }
        });
        beardRow.Add(beardDropdown);
        controlsContainer.Add(beardRow);

        VisualElement mustacheRow = UITools.CreateConfigurationRow();
        mustacheRow.Add(UITools.CreateConfigurationLabel("Mustache"));
        var mustacheDropdown = UITools.CreateStringDropdownField(MUSTACHE_CHOICES, currentMustache);
        mustacheDropdown.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            int idx = MUSTACHE_CHOICES.IndexOf(evt.newValue);
            if (idx >= 0)
            {
                InvokeSettingsUpdate(_updateMustacheIdMethod, MUSTACHE_IDS[idx]);
                ChangingRoomHelper.SetMustacheID(MUSTACHE_IDS[idx]);
                ApplyToLockerRoom();
            }
        });
        mustacheRow.Add(mustacheDropdown);
        controlsContainer.Add(mustacheRow);

        // -- Facial Hair Color --
        AddSectionLabel(controlsContainer, "Facial Hair Color");
        AddColorPicker(controlsContainer, "Custom Hair Color", GenderSwapper.HAIR_COLORS, selectedHairColor,
            color => { selectedHairColor = color; ApplyToLockerRoom(); });

        // -- Hair Style (TODO) --
        AddSectionLabel(controlsContainer, "Hair Style");
        Label hairTodo = new Label("Coming soon - hair style customization is not yet available.");
        hairTodo.style.fontSize = 14;
        hairTodo.style.color = new Color(0.5f, 0.5f, 0.5f);
        hairTodo.style.whiteSpace = WhiteSpace.Normal;
        hairTodo.style.marginTop = 4;
        controlsContainer.Add(hairTodo);

        // Initial apply to locker room preview
        if (inMenu)
            ApplyToLockerRoom();

        // -- Display Settings (always enabled, even in-game) --
        AddSectionLabel(contentScrollViewContent, "Display Settings");

        var dependentControls = new System.Collections.Generic.List<VisualElement>();

        VisualElement showPersonalizationRow = UITools.CreateConfigurationRow();
        showPersonalizationRow.Add(UITools.CreateConfigurationLabel("Show Personalization"));
        Toggle showPersonalizationToggle = UITools.CreateConfigurationCheckbox(Plugin.modSettings.ShowPersonalization);
        showPersonalizationToggle.RegisterCallback<ChangeEvent<bool>>(evt =>
        {
            Plugin.modSettings.ShowPersonalization = evt.newValue;
            Plugin.modSettings.Save();
            UITools.UpdateDependentControlsState(dependentControls, evt.newValue);
            if (!evt.newValue)
                HatSwapper.ClearHats();
            AppearanceAPI.ReapplyAllAppearances();
            // Re-apply hat to locker room preview when toggling back on
            if (evt.newValue && inMenu)
                ApplyToLockerRoom(syncToServer: false);
        });
        showPersonalizationRow.Add(showPersonalizationToggle);
        contentScrollViewContent.Add(showPersonalizationRow);

        VisualElement showHatsRow = UITools.CreateConfigurationRow();
        showHatsRow.Add(UITools.CreateConfigurationLabel("Show Other Players' Hats"));
        Toggle showHatsToggle = UITools.CreateConfigurationCheckbox(Plugin.modSettings.ShowOtherPlayersHats);
        showHatsToggle.RegisterCallback<ChangeEvent<bool>>(evt =>
        {
            Plugin.modSettings.ShowOtherPlayersHats = evt.newValue;
            Plugin.modSettings.Save();
            if (!evt.newValue)
                HatSwapper.ClearHats();
            AppearanceAPI.ReapplyAllAppearances();
        });
        showHatsRow.Add(showHatsToggle);
        contentScrollViewContent.Add(showHatsRow);
        dependentControls.Add(showHatsRow);

        VisualElement showSkinRow = UITools.CreateConfigurationRow();
        showSkinRow.Add(UITools.CreateConfigurationLabel("Show Non-Natural Skin Tones"));
        Toggle showSkinToggle = UITools.CreateConfigurationCheckbox(Plugin.modSettings.ShowNonNaturalSkinTones);
        showSkinToggle.RegisterCallback<ChangeEvent<bool>>(evt =>
        {
            Plugin.modSettings.ShowNonNaturalSkinTones = evt.newValue;
            Plugin.modSettings.Save();
            AppearanceAPI.ReapplyAllAppearances();
        });
        showSkinRow.Add(showSkinToggle);
        contentScrollViewContent.Add(showSkinRow);
        dependentControls.Add(showSkinRow);

        VisualElement levelUpRow = UITools.CreateConfigurationRow();
        levelUpRow.Add(UITools.CreateConfigurationLabel("Show Level Up Notifications"));
        Toggle levelUpToggle = UITools.CreateConfigurationCheckbox(Plugin.modSettings.ShowLevelUpNotifications);
        levelUpToggle.RegisterCallback<ChangeEvent<bool>>(evt =>
        {
            Plugin.modSettings.ShowLevelUpNotifications = evt.newValue;
            Plugin.modSettings.Save();
        });
        levelUpRow.Add(levelUpToggle);
        contentScrollViewContent.Add(levelUpRow);

        // Usage-analytics opt-outs live in their own "Privacy" section (bottom of the
        // sidebar), not here — see PrivacySection.

        UITools.UpdateDependentControlsState(dependentControls, Plugin.modSettings.ShowPersonalization);
    }

    private static string GetNameFromId(int id, int[] ids, List<string> names)
    {
        for (int i = 0; i < ids.Length; i++)
            if (ids[i] == id) return names[i];
        return "None";
    }

    private static void AddVoicePitch(VisualElement parent)
    {
        AddSectionLabel(parent, "Impact grunts");
        var row = UITools.CreateConfigurationRow();
        row.Add(UITools.CreateConfigurationLabel("Voice pitch"));
        var slider = new SliderInt(-GruntPitch.Range, GruntPitch.Range)
        {
            name = "trl-grunt-pitch",
            value = PlayerGrunts.Selection,
            tooltip = "Lower or raise your player's impact grunts in semitones. Voice chat is unchanged."
        };
        slider.style.flexGrow = 1;
        slider.style.minWidth = 100;
        slider.style.minHeight = 28;
        slider.style.marginLeft = 12;
        slider.style.marginRight = 8;
        row.Add(slider);
        var value = UITools.CreateConfigurationLabel("");
        value.style.minWidth = 62;
        value.style.unityTextAlign = TextAnchor.MiddleCenter;
        row.Add(value);

        const string hint = "Release to preview locally. Players with updated TRL hear your pitch on impact.";
        var note = new Label(hint);
        note.style.whiteSpace = WhiteSpace.Normal;
        note.style.fontSize = 13;
        note.style.color = new Color(.75f, .75f, .75f);

        void UpdateLabel() => value.text = slider.value == 0 ? "Default" : slider.value.ToString("+0;-0") + " st";
        void Play() => note.text = PlayerGrunts.Preview(slider.value) ? hint : "Grunt preview unavailable.";
        void Commit()
        {
            PlayerGrunts.Select(slider.value);
            Play();
        }

        // The dragger consumes pointer-up before it bubbles back to the slider.
        // Capture-out covers a release off the track. Both can fire for one drag.
        bool dragging = false;
        void Released()
        {
            if (!dragging) return;
            dragging = false;
            Commit();
        }
        slider.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button == 0) dragging = true;
        }, TrickleDown.TrickleDown);
        slider.RegisterCallback<PointerUpEvent>(evt =>
        {
            if (evt.button == 0) Released();
        }, TrickleDown.TrickleDown);
        slider.RegisterCallback<PointerCaptureOutEvent>(_ => Released(), TrickleDown.TrickleDown);
        slider.RegisterCallback<DetachFromPanelEvent>(_ => dragging = false);
        slider.RegisterValueChangedCallback(_ =>
        {
            UpdateLabel();
            if (!dragging) Commit(); // Keyboard navigation.
        });
        UpdateLabel();

        var play = new Button(Play) { text = "Play" };
        var reset = new Button(() => slider.value = 0) { text = "Reset" };
        UITools.StyleConfigButton(play);
        UITools.StyleConfigButton(reset);
        row.Add(play);
        row.Add(reset);
        parent.Add(row);
        parent.Add(note);
    }

    private static void AddSectionLabel(VisualElement parent, string text)
    {
        Label label = new Label($"<b>{text}</b>");
        label.style.fontSize = 16;
        label.style.color = Color.white;
        label.style.marginTop = 16;
        label.style.marginBottom = 4;
        parent.Add(label);
    }

    private static void AddXpBar(VisualElement parent)
    {
        int level = AppearanceAPI.PlayerLevel;
        int levelTotal = AppearanceAPI.LevelXpTotal;
        int xpEarned = Mathf.Clamp(AppearanceAPI.XpIntoLevel, 0, Mathf.Max(levelTotal, 0));
        float progress = levelTotal > 0 ? Mathf.Clamp01((float)xpEarned / levelTotal) : 0f;

        // Level label
        Label levelLabel = new Label($"<b>Level {level}</b>");
        levelLabel.style.fontSize = 18;
        levelLabel.style.color = Color.white;
        levelLabel.style.marginBottom = 4;
        parent.Add(levelLabel);

        // XP bar container (background)
        VisualElement barBg = new VisualElement();
        barBg.style.height = 20;
        barBg.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
        barBg.style.borderTopLeftRadius = 4;
        barBg.style.borderTopRightRadius = 4;
        barBg.style.borderBottomLeftRadius = 4;
        barBg.style.borderBottomRightRadius = 4;
        barBg.style.marginBottom = 2;

        // XP bar fill
        VisualElement barFill = new VisualElement();
        barFill.style.height = new StyleLength(new Length(100, LengthUnit.Percent));
        barFill.style.width = new StyleLength(new Length(Mathf.Clamp01(progress) * 100f, LengthUnit.Percent));
        barFill.style.backgroundColor = new StyleColor(new Color(0.3f, 0.6f, 1f));
        barFill.style.borderTopLeftRadius = 4;
        barFill.style.borderTopRightRadius = 4;
        barFill.style.borderBottomLeftRadius = 4;
        barFill.style.borderBottomRightRadius = 4;
        barBg.Add(barFill);
        parent.Add(barBg);

        // XP text
        string xpText = levelTotal > 0
            ? $"{xpEarned} / {levelTotal} XP to level {level + 1}"
            : $"{AppearanceAPI.PlayerXP} XP";
        Label xpLabel = new Label(xpText);
        xpLabel.style.fontSize = 12;
        xpLabel.style.color = new Color(0.6f, 0.6f, 0.6f);
        xpLabel.style.marginBottom = 4;
        parent.Add(xpLabel);

        // Toasters Rink bonus notice
        Label bonusLabel = new Label("Playing on Toaster's Rink servers earns 20% bonus XP!");
        bonusLabel.style.fontSize = 12;
        bonusLabel.style.color = new Color(1f, 0.65f, 0f); // orange
        bonusLabel.style.marginBottom = 8;
        parent.Add(bonusLabel);
    }

    /// <summary>
    /// Creates a combined color picker: preset swatches with selection indicator + RGB sliders.
    /// Clicking a swatch updates the sliders; dragging sliders updates the preview.
    /// </summary>
    private static void AddColorPicker(VisualElement parent, string label, Color[] presets, Color initialColor, System.Action<Color> onColorChanged)
    {
        var swatches = new List<Button>();
        var selectedColor = initialColor;

        // Swatch row
        VisualElement row = new VisualElement();
        row.style.flexDirection = FlexDirection.Row;
        row.style.flexWrap = Wrap.Wrap;
        row.style.marginBottom = 8;

        // We'll create the color row first (but add it after swatches) so swatches can reference the sliders
        VisualElement colorRowContainer = new VisualElement();

        void UpdateSwatchHighlights()
        {
            var activeBorder = Color.white;
            var defaultBorder = new Color(0.4f, 0.4f, 0.4f);
            for (int j = 0; j < swatches.Count; j++)
            {
                bool isSelected = ColorsApproxEqual(presets[j], selectedColor);
                var border = isSelected ? activeBorder : defaultBorder;
                swatches[j].style.borderTopColor = border;
                swatches[j].style.borderBottomColor = border;
                swatches[j].style.borderLeftColor = border;
                swatches[j].style.borderRightColor = border;
            }
        }

        void RebuildSliders()
        {
            colorRowContainer.Clear();
            colorRowContainer.Add(UITools.CreateColorConfigurationRow(
                label, selectedColor, false,
                color =>
                {
                    selectedColor = color;
                    onColorChanged(color);
                    UpdateSwatchHighlights();
                },
                null));
        }

        for (int i = 0; i < presets.Length; i++)
        {
            Color c = presets[i];
            Button swatch = new Button();
            swatch.style.width = 40;
            swatch.style.height = 40;
            swatch.style.marginRight = 4;
            swatch.style.marginBottom = 4;
            swatch.style.backgroundColor = c;
            swatch.style.borderTopWidth = 2;
            swatch.style.borderBottomWidth = 2;
            swatch.style.borderLeftWidth = 2;
            swatch.style.borderRightWidth = 2;

            swatch.RegisterCallback<ClickEvent>(evt =>
            {
                selectedColor = c;
                onColorChanged(c);
                UpdateSwatchHighlights();
                RebuildSliders();
            });
            swatch.RegisterCallback<MouseEnterEvent>(evt =>
            {
                swatch.style.borderTopColor = Color.white;
                swatch.style.borderBottomColor = Color.white;
                swatch.style.borderLeftColor = Color.white;
                swatch.style.borderRightColor = Color.white;
            });
            swatch.RegisterCallback<MouseLeaveEvent>(evt =>
            {
                // Only revert if not the selected one
                if (!ColorsApproxEqual(c, selectedColor))
                {
                    var defaultBorder = new Color(0.4f, 0.4f, 0.4f);
                    swatch.style.borderTopColor = defaultBorder;
                    swatch.style.borderBottomColor = defaultBorder;
                    swatch.style.borderLeftColor = defaultBorder;
                    swatch.style.borderRightColor = defaultBorder;
                }
            });

            swatches.Add(swatch);
            row.Add(swatch);
        }

        parent.Add(row);

        // Build initial sliders
        RebuildSliders();
        parent.Add(colorRowContainer);

        // Set initial highlight
        UpdateSwatchHighlights();
    }

    private static bool ColorsApproxEqual(Color a, Color b)
    {
        return Mathf.Abs(a.r - b.r) < 0.01f &&
               Mathf.Abs(a.g - b.g) < 0.01f &&
               Mathf.Abs(a.b - b.b) < 0.01f;
    }

    /// <summary>
    /// Re-applies the stored local appearance (skin tone, hair color, body type, hat)
    /// to the locker room preview. Called on locker_room scene load so the user's
    /// saved appearance shows up without needing to open the Appearance tab.
    /// </summary>
    public static void ReapplyLocalAppearanceToLockerRoom()
    {
        ApplyToLockerRoom(syncToServer: false);
    }

    private static void AddSecondHatRow(VisualElement container)
    {
        VisualElement row = UITools.CreateConfigurationRow();
        row.Add(UITools.CreateConfigurationLabel("Hat 2"));

        if (!AppearanceAPI.IsSecondHatSlotUnlocked)
        {
            string lockedText = AppearanceAPI.SecondHatSlotLevel == int.MaxValue
                ? "Unavailable"
                : $"Unlocks at level {AppearanceAPI.SecondHatSlotLevel}";
            Label locked = new Label(lockedText);
            locked.style.fontSize = 14;
            locked.style.color = new Color(0.6f, 0.6f, 0.6f);
            row.Add(locked);
            container.Add(row);
            return;
        }

        var names = new List<string>();
        foreach (var h in HatSwapper.AllHats)
        {
            if (h.Id != 0 && h.Id == selectedHatId) continue;
            if (AppearanceAPI.IsHatUnlocked(h.Id))
                names.Add(h.Name);
        }

        string current = AppearanceAPI.IsHatUnlocked(selectedHat2Id) && selectedHat2Id != selectedHatId
            ? HatSwapper.GetHatName(selectedHat2Id)
            : "None";

        var dropdown = UITools.CreateStringDropdownField(names, current);
        dropdown.RegisterCallback<ChangeEvent<string>>(evt =>
        {
            foreach (var h in HatSwapper.AllHats)
            {
                if (h.Name == evt.newValue)
                {
                    selectedHat2Id = h.Id;
                    ApplyToLockerRoom();
                    break;
                }
            }
        });
        row.Add(dropdown);
        container.Add(row);
    }

    private static void ApplyToLockerRoom(bool syncToServer = true)
    {
        if (!ChangingRoomHelper.IsInMainMenu()) return;

        ChangingRoomHelper.Scan();
        var playerMesh = ChangingRoomHelper.GetPlayerMesh();
        if (playerMesh?.PlayerHead == null) return;

        GenderSwapper.ApplyHeadColors(playerMesh.PlayerHead, selectedSkinTone, selectedHairColor);
        GenderSwapper.ApplyToPlayerMesh(playerMesh, selectedBodyTypeIndex == 1);

        HatSwapper.AttachToPlayerMesh(playerMesh, selectedHatId, 0);
        HatSwapper.AttachToPlayerMesh(playerMesh, selectedHat2Id, 1);

        if (syncToServer)
        {
            AppearanceAPI.QueuePostAppearance(
                selectedBodyTypeIndex,
                selectedSkinTone,
                selectedHairColor,
                hatId: selectedHatId,
                hat2Id: selectedHat2Id,
                hairId: -1
            );
        }
    }
}
