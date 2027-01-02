// UITools.cs

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ToasterReskinLoader.core;
using UnityEngine;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui;

public static class UITools
{
    // b1494 removed UIManager.Instance and its per-view properties (MainMenu, PauseMenu, ...).
    // The views are still components on the UIManager GameObject. Null until UIManager has
    // woken; a returned view's View element is null until the first UIReady (IsInitialized).
    public static T GetView<T>() where T : UIView
    {
        var uiManager = GameSingleton<UIManager>.Instance;
        return uiManager != null ? uiManager.GetComponent<T>() : null;
    }

    // UIToasts.ShowToast(string name, string content, ToastTone tone, float hideDelay, ToastAction? action)
    // is private in b1494 and has no request event. `name` is the toast's id: showing the
    // same name again updates that toast in place. The game uppercases the content.
    private static readonly MethodInfo ShowToastMethod =
        AccessTools.Method(typeof(UIToasts), "ShowToast");

    private static bool toastWarned;

    public static void ShowToast(string name, string content, ToastTone tone = ToastTone.Info, float hideDelay = 3f)
    {
        try
        {
            var toasts = GetView<UIToasts>();
            if (toasts == null || !toasts.IsInitialized || ShowToastMethod == null)
            {
                if (!toastWarned)
                {
                    toastWarned = true;
                    Plugin.LogWarning($"[UITools] Toast unavailable (UIToasts={(toasts != null)}, method={(ShowToastMethod != null)}): {content}");
                }
                return;
            }
            ShowToastMethod.Invoke(toasts, new object[] { name, content, tone, hideDelay, null });
        }
        catch (Exception e)
        {
            Plugin.LogError($"[UITools] ShowToast failed: {e}");
        }
    }

    public static VisualElement CreateRow()
    {
        VisualElement row = new VisualElement();
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;
        return row;
    }
    
    public static VisualElement CreateConfigurationRow()
    {
        VisualElement row = new VisualElement();
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;
        row.style.justifyContent = Justify.SpaceBetween;
        row.style.marginTop = 4;
        row.style.marginBottom = 4;
        row.AddToClassList(SettingsSearch.RowClass);
        return row;
    }

    public static PopupField<ReskinRegistry.ReskinEntry> CreateConfigurationDropdownField()
    {
        PopupField<ReskinRegistry.ReskinEntry> popupField = new PopupField<ReskinRegistry.ReskinEntry>();

        popupField.index = 0; // If you don't do this, there is no selected value, and the formatSelectedValueCallback DIES
        popupField.formatSelectedValueCallback = e => (e == null) ? "None" : e.Name;
        popupField.formatListItemCallback = e => e.Name;

        popupField.style.minWidth = 400;
        popupField.style.maxWidth = 400;
        popupField.style.width = 400;
        popupField.style.height = 60;
        popupField.style.minHeight = 30;
        popupField.style.maxHeight = 30;
        popupField.style.fontSize = 16;
        popupField.style.overflow = Overflow.Hidden;
        popupField.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
        popupField.style.color = Color.white;
        popupField.style.paddingLeft = 10;
        StyleDropdownArrow(popupField);
        
        StylePopoverOnClick(popupField);
        
        return popupField;
    }

    /// <summary>
    /// Builds a labelled reskin-selection dropdown row, wires the standard change handler
    /// (persist the choice via ReskinProfileManager, then optionally refresh the locker-room
    /// preview), appends it to <paramref name="container"/>, and returns the dropdown.
    ///
    /// Replaces the ~18-line block that was copy-pasted across the reskin sections. Pass a
    /// preview team/role to refresh the preview on change (sticks, jerseys, helmets); omit them
    /// for context-less reskins (ice, net). <paramref name="onChanged"/> runs after the standard
    /// handling for rows that need extra UI updates (e.g. enabling colour sliders).
    /// </summary>
    public static PopupField<ReskinRegistry.ReskinEntry> AddReskinDropdownRow(
        VisualElement container,
        string label,
        List<ReskinRegistry.ReskinEntry> choices,
        ReskinRegistry.ReskinEntry current,
        ReskinRegistry.ReskinEntry fallback,
        string type,
        string slot,
        PlayerTeam? previewTeam = null,
        PlayerRole? previewRole = null,
        Action<ReskinRegistry.ReskinEntry> onChanged = null)
    {
        VisualElement row = CreateConfigurationRow();
        row.Add(CreateConfigurationLabel(label));

        PopupField<ReskinRegistry.ReskinEntry> dropdown = CreateConfigurationDropdownField();
        dropdown.RegisterCallback<ChangeEvent<ReskinRegistry.ReskinEntry>>(evt =>
        {
            ReskinRegistry.ReskinEntry chosen = evt.newValue;
            ReskinProfileManager.SetSelectedReskinInCurrentProfile(chosen, type, slot);
            if (previewTeam.HasValue && previewRole.HasValue)
            {
                ChangingRoomHelper.SetPreviewContext(previewTeam.Value, previewRole.Value);
                ChangingRoomHelper.RefreshPreview();
            }
            onChanged?.Invoke(chosen);
        });
        dropdown.choices = choices;
        dropdown.value = current ?? fallback;
        row.Add(dropdown);
        container.Add(row);
        return dropdown;
    }

    public static PopupField<string> CreateStringDropdownField(List<string> choices, string defaultValue)
    {
        PopupField<string> popupField = new PopupField<string>(choices, defaultValue ?? choices[0]);

        popupField.style.minWidth = 400;
        popupField.style.maxWidth = 400;
        popupField.style.width = 400;
        popupField.style.height = 60;
        popupField.style.minHeight = 30;
        popupField.style.maxHeight = 30;
        popupField.style.fontSize = 16;
        popupField.style.overflow = Overflow.Hidden;
        popupField.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
        popupField.style.color = Color.white;
        popupField.style.paddingLeft = 10;
        StyleDropdownArrowGeneric(popupField);
        StylePopoverOnClick(popupField);

        return popupField;
    }

    /// <summary>
    /// Hooks into a popup field's click to style the popover dropdown that appears.
    /// Works for any VisualElement-based popup field.
    /// </summary>
    public static void StylePopoverOnClick(VisualElement popupField)
    {
        popupField.RegisterCallback<MouseDownEvent>(evt =>
        {
            popupField.schedule.Execute(() => StylePopover(popupField)).ExecuteLater(2);
        });
    }

    private static void StylePopover(VisualElement popupField)
    {
        var root = popupField.panel?.visualTree;
        if (root == null) return;

        var dropdown = root.Q(className: "unity-base-dropdown");
        if (dropdown == null) return;

        var containerInner = dropdown.Q(className: "unity-base-dropdown__container-inner");
        if (containerInner != null)
        {
            containerInner.style.backgroundColor = new Color(47/255f, 47/255f, 47/255f, 0.9f);
            containerInner.style.borderTopWidth = 2;
            containerInner.style.borderBottomWidth = 2;
            containerInner.style.borderLeftWidth = 2;
            containerInner.style.borderRightWidth = 2;
            containerInner.style.borderTopColor = Color.white;
            containerInner.style.borderBottomColor = Color.white;
            containerInner.style.borderLeftColor = Color.white;
            containerInner.style.borderRightColor = Color.white;
        }

        dropdown.Query(className: "unity-base-dropdown__item").ForEach(item =>
        {
            item.style.backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.8f);
            item.style.borderBottomWidth = 1;
            item.style.borderBottomColor = new Color(0.3f, 0.3f, 0.3f, 0.5f);
            item.style.paddingTop = 4;
            item.style.paddingBottom = 4;
            item.style.paddingLeft = 12;
            item.style.paddingRight = 12;
            item.style.justifyContent = Justify.Center;
            item.style.minHeight = 24;

            item.RegisterCallback<MouseEnterEvent>(evt2 =>
            {
                item.style.backgroundColor = Color.white;
                var label2 = item.Q<Label>(className: "unity-base-dropdown__label");
                if (label2 != null) label2.style.color = Color.black;
            });
            item.RegisterCallback<MouseLeaveEvent>(evt2 =>
            {
                item.style.backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.8f);
                var label2 = item.Q<Label>(className: "unity-base-dropdown__label");
                if (label2 != null) label2.style.color = new Color(0.9f, 0.9f, 0.9f, 1f);
            });

            var label = item.Q<Label>(className: "unity-base-dropdown__label");
            if (label != null)
            {
                label.style.color = new Color(0.9f, 0.9f, 0.9f, 1f);
                label.style.fontSize = 14;
            }
        });
    }

    public static Label CreateConfigurationLabel(string text)
    {
        Label label = new Label();
        label.text = text;
        label.style.fontSize = 16;
        label.style.color = Color.white;
        label.style.whiteSpace = WhiteSpace.Normal;
        return label;
    }

    /// A text input styled to match the config palette (dark fill, white text) so it reads
    /// as an editable box rather than transparent text.
    public static TextField CreateConfigurationTextField(string value)
    {
        var field = new TextField { value = value ?? "" };
        field.style.minHeight = 30;
        field.style.fontSize = 16;
        field.RegisterCallback<AttachToPanelEvent>(evt =>
        {
            var input = field.Q(className: "unity-base-text-field__input");
            if (input == null) return;
            input.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
            input.style.color = Color.white;
            input.style.paddingLeft = 8;
            input.style.paddingRight = 8;
            input.style.borderTopColor = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderBottomColor = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderLeftColor = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderRightColor = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderTopWidth = 1;
            input.style.borderBottomWidth = 1;
            input.style.borderLeftWidth = 1;
            input.style.borderRightWidth = 1;
        });
        return field;
    }

    public static Toggle CreateConfigurationCheckbox(bool defaultValue)
    {
        Toggle toggle = new Toggle();
        toggle.value = defaultValue;
        StyleConfigCheckboxBox(toggle);
        return toggle;
    }

    // Restyles the outer checkmark frame to match the QoL settings palette:
    // dark fill, medium-gray border. The default Unity USS renders a light
    // box that stands out against the dark popup/menu backgrounds. Use this
    // on any Toggle injected into a popup so it visually belongs with the
    // toggles on the QoL settings page.
    public static void StyleConfigCheckboxBox(Toggle toggle)
    {
        if (toggle == null) return;
        toggle.RegisterCallback<AttachToPanelEvent>(evt =>
        {
            var input = toggle.Q(className: "unity-toggle__input");
            if (input == null) return;
            input.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
            input.style.borderTopColor    = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderBottomColor = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderLeftColor   = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
            input.style.borderRightColor  = new StyleColor(new Color(0.4f, 0.4f, 0.4f));
        });
    }

    public static Slider CreateConfigurationSlider(float lowValue, float highValue, float value, float width)
    {
        Slider slider = new Slider();
        slider.lowValue = lowValue;
        slider.highValue = highValue;
        slider.value = value;
        slider.direction = SliderDirection.Horizontal;
        slider.showInputField = true;
        StyleConfigurationSlider(slider, width);
        return slider;
    }

    // Keep Slider and SliderInt controls aligned, including their numeric inputs.
    internal static void StyleConfigurationSlider(VisualElement slider, float width)
    {
        slider.style.width = width;
        slider.style.minWidth = width;
        slider.style.maxWidth = width;
        slider.style.fontSize = 14;
        slider.style.flexShrink = 1;
        slider.style.overflow = Overflow.Hidden;

        // Style the slider track with a background
        slider.RegisterCallback<AttachToPanelEvent>(evt =>
        {
            var dragger = slider.Q(className: "unity-base-slider__dragger-border");
            if (dragger != null)
            {
                dragger.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
            }
            var tracker = slider.Q(className: "unity-base-slider__tracker");
            if (tracker != null)
            {
                tracker.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
            }
            var inputField = slider.Q(className: "unity-base-text-field__input");
            if (inputField != null)
            {
                inputField.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
                inputField.style.color = Color.white;
            }
        });
    }

    // How long after the last value change a slider waits before writing the profile.
    private const long SliderSaveDebounceMs = 350;

    /// <summary>
    /// Wires up persistence for a configuration slider.
    ///
    /// Do NOT save from a PointerUpEvent on the Slider — it never fires. Unity's drag
    /// manipulator lives on the slider's internal dragContainer (a child element) and stops
    /// propagation on pointer up, so a bubble-phase handler registered on the Slider itself
    /// never runs, no matter where the pointer is released. Sliders wired that way silently
    /// discarded every drag until something else happened to save the profile.
    ///
    /// ChangeEvent does fire, so persistence hangs off that instead. The write is debounced
    /// so a drag doesn't rewrite the whole profile every frame, and flushed on detach so
    /// closing the menu or rebuilding the section mid-debounce still saves. This also covers
    /// the slider's text input field, which produces no pointer events on the slider at all.
    /// </summary>
    // Flush delegates for every slider currently attached to a panel, so a caller that is
    // about to overwrite the in-memory state (the Reload button) can commit pending writes
    // first instead of silently dropping them.
    private static readonly HashSet<Action> AttachedSliderFlushes = new HashSet<Action>();

    /// <summary>
    /// Commits any slider edit still inside its debounce window. Call this before anything
    /// that reloads or replaces the in-memory profile — otherwise a value the user just
    /// dragged is discarded before it ever reaches disk.
    /// </summary>
    public static void FlushPendingSliderSaves()
    {
        // Copy first: flushing can detach elements, which mutates the set.
        foreach (var flush in new List<Action>(AttachedSliderFlushes))
        {
            flush();
        }
    }

    public static void RegisterSliderSave(Slider slider, Action save)
    {
        bool dirty = false;
        IVisualElementScheduledItem pending = null;

        void Flush()
        {
            pending?.Pause();
            if (!dirty)
            {
                return;
            }
            dirty = false;
            save();
        }

        // Created paused; each change re-arms the delay. Flush is a no-op while not dirty,
        // so an early tick before the first change can't cause a stray write.
        pending = slider.schedule.Execute(Flush);
        pending.Pause();

        slider.RegisterCallback<ChangeEvent<float>>(evt =>
        {
            dirty = true;
            core.SaveStatus.ReportPending();
            pending.ExecuteLater(SliderSaveDebounceMs);
        });

        // Delegate equality is by target + method, so the local function compares equal
        // across these two conversions and the set stays deduplicated.
        slider.RegisterCallback<AttachToPanelEvent>(evt => AttachedSliderFlushes.Add(Flush));
        slider.RegisterCallback<DetachFromPanelEvent>(evt =>
        {
            AttachedSliderFlushes.Remove(Flush);
            Flush();
        });
    }

    public static void StyleDropdownField(DropdownField dropdown)
    {
        dropdown.style.backgroundColor = new StyleColor(new Color(0.15f, 0.15f, 0.15f));
        dropdown.style.color = Color.white;
        dropdown.style.paddingLeft = 10;
        StyleDropdownArrowGeneric(dropdown);
    }

    public static void StyleDropdownArrow(BasePopupField<ReskinRegistry.ReskinEntry, ReskinRegistry.ReskinEntry> dropdown)
    {
        StyleDropdownArrowGeneric(dropdown);
    }

    public static void StyleDropdownArrowGeneric(VisualElement dropdown)
    {
        dropdown.RegisterCallback<AttachToPanelEvent>(evt =>
        {
            var input = dropdown.Q(className: "unity-base-popup-field__input");
            if (input == null) return;

            input.style.flexDirection = FlexDirection.Row;
            input.style.justifyContent = Justify.SpaceBetween;
            input.style.alignItems = Align.Center;

            Label arrow = new Label("▼");
            arrow.style.color = Color.white;
            arrow.style.fontSize = 18;
            arrow.style.marginLeft = 4;
            arrow.style.marginRight = 8;
            arrow.style.unityTextAlign = TextAnchor.MiddleCenter;
            arrow.style.paddingBottom = 0;
            arrow.style.paddingTop = 0;
            arrow.pickingMode = PickingMode.Ignore;
            input.Add(arrow);
        });
    }

    public static void AddHoverEffectsForButton(Button button)
    {
        button.RegisterCallback<MouseEnterEvent>(new EventCallback<MouseEnterEvent>((evt) =>
        {
            button.style.backgroundColor = Color.white;
            button.style.color = Color.black;
        }));
        button.RegisterCallback<MouseLeaveEvent>(new EventCallback<MouseLeaveEvent>((evt) =>
        {
            button.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
            button.style.color = Color.white;
        }));
    }

    // Match the look of the section "Reset to default" buttons: dark-gray
    // pill with white text, hover inverts to white-on-black. Use for any
    // action button rendered inside the config panel (Forget, Open dev
    // console, etc.) so they don't render as transparent native buttons.
    public static void StyleConfigButton(Button button)
    {
        button.style.backgroundColor = new StyleColor(new Color(0.25f, 0.25f, 0.25f));
        button.style.color = Color.white;
        button.style.unityTextAlign = TextAnchor.MiddleCenter;
        button.style.fontSize = 16;
        button.style.paddingTop = 6;
        button.style.paddingBottom = 6;
        button.style.paddingLeft = 14;
        button.style.paddingRight = 14;
        button.style.borderTopWidth = 0;
        button.style.borderBottomWidth = 0;
        button.style.borderLeftWidth = 0;
        button.style.borderRightWidth = 0;
        AddHoverEffectsForButton(button);
    }
    
    /// <summary>
    /// Creates a full configuration section for editing a Color value.
    /// Includes a label, a color preview box, and sliders for R, G, B, and optionally A.
    /// </summary>
    /// <param name="label">The text for the main label of the section.</param>
    /// <param name="initialColor">The starting color to display.</param>
    /// <param name="includeAlpha">If true, an 'A' (alpha) slider will be included.</param>
    /// <param name="onValueChanged">Callback that fires continuously as the color changes. Good for live previews.</param>
    /// <param name="onSave">Callback that fires when the user releases the mouse on any slider. Good for saving the final value.</param>
    /// <returns>A VisualElement containing the entire color configuration UI.</returns>
    public static VisualElement CreateColorConfigurationRow(
        string label,
        Color initialColor,
        bool includeAlpha,
        Action<Color> onValueChanged,
        Action onSave
    )
    {
        // This will hold the current color state as the user interacts with the sliders
        var currentColor = initialColor;

        // 1. Main container for the whole component
        var mainContainer = new VisualElement();
        mainContainer.style.flexDirection = FlexDirection.Column;
        mainContainer.style.marginBottom = 10;

        // 2. Top row for the main label and the color preview
        var topRow = CreateConfigurationRow();
        topRow.Add(CreateConfigurationLabel(label));

        var colorPreview = new VisualElement
        {
            style =
            {
                width = 300,
                height = 30,
                backgroundColor = initialColor,
            },
        };
        topRow.Add(colorPreview);
        mainContainer.Add(topRow);

        // 3. Container for the individual R, G, B, A sliders
        var slidersContainer = new VisualElement();
        slidersContainer.style.marginLeft = 20; // Indent sliders slightly
        mainContainer.Add(slidersContainer);

        // 4. Local helper function to avoid repeating slider creation code
        // Sliders display 0-255 for user friendliness but store/callback as 0-1
        void CreateAndRegisterSliderRow(
            string componentLabel,
            float initialComponentValue,
            Func<float, float> updateComponentAction
        )
        {
            var row = CreateConfigurationRow();
            row.Add(CreateConfigurationLabel(componentLabel));
            var slider = CreateConfigurationSlider(
                0,
                255,
                Mathf.Round(initialComponentValue * 255f),
                300
            );


            // Register callback for continuous changes (live preview)
            slider.RegisterCallback<ChangeEvent<float>>(evt =>
            {
                // Convert 0-255 display value to 0-1 internal value
                float normalized = evt.newValue / 255f;
                updateComponentAction(normalized);
                // Update the preview box color
                colorPreview.style.backgroundColor = currentColor;
                // Fire the external callback for live updates
                onValueChanged?.Invoke(currentColor);
            });

            RegisterSliderSave(slider, () => onSave?.Invoke());

            row.Add(slider);
            slidersContainer.Add(row);
        }

        // 5. Create the sliders using the local helper
        CreateAndRegisterSliderRow(
            "Red",
            initialColor.r,
            (val) => currentColor.r = val
        );
        CreateAndRegisterSliderRow(
            "Green",
            initialColor.g,
            (val) => currentColor.g = val
        );
        CreateAndRegisterSliderRow(
            "Blue",
            initialColor.b,
            (val) => currentColor.b = val
        );

        if (includeAlpha)
        {
            CreateAndRegisterSliderRow(
                "Alpha",
                initialColor.a,
                (val) => currentColor.a = val
            );
        }

        return mainContainer;
    }

    /// <summary>
    /// Creates a number-outline configuration section: a color picker plus a width slider
    /// (0..1, 0 = off). The width slider fires onWidthChanged continuously and onSave on
    /// pointer-up. The color picker uses the same callback pattern as CreateColorConfigurationRow.
    /// </summary>
    public static VisualElement CreateNumberOutlineConfigurationRow(
        string label,
        Color initialColor,
        float initialWidth,
        Action<Color> onColorChanged,
        Action<float> onWidthChanged,
        Action onSave
    )
    {
        var container = new VisualElement();
        container.style.flexDirection = FlexDirection.Column;
        container.style.marginBottom = 10;

        var colorSection = CreateColorConfigurationRow(
            label,
            initialColor,
            false,
            onColorChanged,
            onSave
        );
        container.Add(colorSection);

        var widthRow = CreateConfigurationRow();
        var widthLabel = CreateConfigurationLabel("Outline Width");
        widthLabel.style.marginLeft = 20;
        widthRow.Add(widthLabel);
        var widthSlider = CreateConfigurationSlider(0f, 1f, Mathf.Clamp01(initialWidth), 300);
        widthSlider.RegisterCallback<ChangeEvent<float>>(evt =>
        {
            onWidthChanged?.Invoke(evt.newValue);
        });
        RegisterSliderSave(widthSlider, () => onSave?.Invoke());
        widthRow.Add(widthSlider);
        container.Add(widthRow);

        return container;
    }

    /// <summary>
    /// Enables or disables a list of controls with a visual opacity change.
    /// Used by sections with a master toggle that grays out dependent controls.
    /// </summary>
    public static void UpdateDependentControlsState(List<VisualElement> controls, bool enabled)
    {
        foreach (var control in controls)
        {
            control.SetEnabled(enabled);
            control.style.opacity = enabled ? 1f : 0.5f;
        }
    }
}