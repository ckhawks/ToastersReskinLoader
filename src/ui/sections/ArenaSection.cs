using System.Collections.Generic;
using System.Reflection;
using ToasterReskinLoader.swappers;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.ui.sections;

public static class ArenaSection
{
    public static void CreateSection(VisualElement contentScrollViewContent)
    {
        VisualElement hangarRow = UITools.CreateConfigurationRow();
        hangarRow.Add(UITools.CreateConfigurationLabel("Enable Hangar"));

        Toggle hangarToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.hangarEnabled);
        hangarToggle.value = ReskinProfileManager.currentProfile.hangarEnabled;
        hangarToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                bool hangarState = evt.newValue;
                Plugin.Log($"User picked hangar: {hangarState}");
                ReskinProfileManager.currentProfile.hangarEnabled = hangarState;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateHangarState();
            })
        );
        hangarRow.Add(hangarToggle);
        contentScrollViewContent.Add(hangarRow);
        
        
        VisualElement crowdRow = UITools.CreateConfigurationRow();
        crowdRow.Add(UITools.CreateConfigurationLabel("Enable Crowd"));

        Toggle crowdToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.crowdEnabled);
        var spectatorDensitySlider = UITools.CreateConfigurationSlider(0, 1, ReskinProfileManager.currentProfile.spectatorDensity, 300);

        // A variable to hold a reference to our scheduled "final" action.
        IVisualElementScheduledItem finalChangeEvent = null;

        // 1. Register a ChangeEvent callback to update the profile in real-time.
        spectatorDensitySlider.RegisterCallback<ChangeEvent<float>>(evt =>
        {
            // This part is cheap and fine to run continuously.
            ReskinProfileManager.currentProfile.spectatorDensity = evt.newValue;

            // If a "final" action is already scheduled, cancel it.
            // This prevents the action from running while the user is still dragging.
            finalChangeEvent?.Pause();

            // Schedule the expensive action to run after a short delay (e.g., 500ms).
            // This gives the user time to finish their interaction.
            finalChangeEvent = spectatorDensitySlider.schedule.Execute(() =>
            {
                Plugin.Log("Slider value has settled. Saving profile and updating arena.");
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateSpectators(); // Assuming you have this method now
            }).StartingIn(250); // 500 milliseconds delay
        });
        
        crowdToggle.value = ReskinProfileManager.currentProfile.crowdEnabled;
        crowdToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                bool crowdState = evt.newValue;
                Plugin.Log($"User picked crowd: {crowdState}");
                ReskinProfileManager.currentProfile.crowdEnabled = crowdState;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateCrowdState();
                UpdateSliderState();
            })
        );

        UpdateSliderState();
        
        crowdRow.Add(crowdToggle);
        contentScrollViewContent.Add(crowdRow);
        
        
        var spectatorDensityRow = UITools.CreateConfigurationRow();
        spectatorDensityRow.Add(UITools.CreateConfigurationLabel("Crowd Density"));
        

        
        spectatorDensityRow.Add(spectatorDensitySlider);
        contentScrollViewContent.Add(spectatorDensityRow);
        
        
        VisualElement glassRow = UITools.CreateConfigurationRow();
        glassRow.Add(UITools.CreateConfigurationLabel("Enable Glass"));

        Toggle glassToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.glassEnabled);
        glassToggle.value = ReskinProfileManager.currentProfile.glassEnabled;
        glassToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                ReskinProfileManager.currentProfile.glassEnabled = evt.newValue;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateGlassState();
            })
        );
        glassRow.Add(glassToggle);
        contentScrollViewContent.Add(glassRow);
        
        VisualElement scoreboardRow = UITools.CreateConfigurationRow();
        scoreboardRow.Add(UITools.CreateConfigurationLabel("Enable Scoreboard"));

        Toggle scoreboardToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.scoreboardEnabled);
        scoreboardToggle.value = ReskinProfileManager.currentProfile.scoreboardEnabled;
        scoreboardToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                ReskinProfileManager.currentProfile.scoreboardEnabled = evt.newValue;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateScoreboardState();
            })
        );
        scoreboardRow.Add(scoreboardToggle);
        contentScrollViewContent.Add(scoreboardRow);

        VisualElement bannersRow = UITools.CreateConfigurationRow();
        bannersRow.Add(UITools.CreateConfigurationLabel("Enable Banners"));

        Toggle bannersToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.bannersEnabled);
        bannersToggle.value = ReskinProfileManager.currentProfile.bannersEnabled;
        bannersToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                ReskinProfileManager.currentProfile.bannersEnabled = evt.newValue;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateBannersState();
            })
        );
        bannersRow.Add(bannersToggle);
        contentScrollViewContent.Add(bannersRow);

        VisualElement speakersRow = UITools.CreateConfigurationRow();
        speakersRow.Add(UITools.CreateConfigurationLabel("Enable Speakers"));

        Toggle speakersToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.speakersEnabled);
        speakersToggle.value = ReskinProfileManager.currentProfile.speakersEnabled;
        speakersToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                ReskinProfileManager.currentProfile.speakersEnabled = evt.newValue;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateSpeakersState();
            })
        );
        speakersRow.Add(speakersToggle);
        contentScrollViewContent.Add(speakersRow);

        VisualElement holidayLightsRow = UITools.CreateConfigurationRow();
        holidayLightsRow.Add(UITools.CreateConfigurationLabel("Enable Holiday Lights"));

        Toggle holidayLightsToggle = UITools.CreateConfigurationCheckbox(ReskinProfileManager.currentProfile.holidayLightsEnabled);
        holidayLightsToggle.value = ReskinProfileManager.currentProfile.holidayLightsEnabled;
        holidayLightsToggle.RegisterCallback<ChangeEvent<bool>>(
            new EventCallback<ChangeEvent<bool>>(evt =>
            {
                ReskinProfileManager.currentProfile.holidayLightsEnabled = evt.newValue;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateHolidayLightsState();
            })
        );
        holidayLightsRow.Add(holidayLightsToggle);
        contentScrollViewContent.Add(holidayLightsRow);
        
        var iceReskins = ReskinRegistry.GetReskinChoices("rink_ice", out var unchangedIce);
        UITools.AddReskinDropdownRow(contentScrollViewContent, "Ice", iceReskins,
            ReskinProfileManager.currentProfile.ice, unchangedIce, "rink_ice", null);
        
        var iceSmoothnessRow = UITools.CreateConfigurationRow();
        iceSmoothnessRow.Add(UITools.CreateConfigurationLabel("Ice Smoothness"));
        var iceSmoothnessSlider = UITools.CreateConfigurationSlider(0, 1, ReskinProfileManager.currentProfile.iceSmoothness, 300);

        iceSmoothnessSlider.RegisterCallback<ChangeEvent<float>>(evt =>
        {
            ReskinProfileManager.currentProfile.iceSmoothness = evt.newValue;
            IceSwapper.UpdateIceSmoothness();
        });
        UITools.RegisterSliderSave(iceSmoothnessSlider, () => ReskinProfileManager.SaveProfile());

        iceSmoothnessRow.Add(iceSmoothnessSlider);
        contentScrollViewContent.Add(iceSmoothnessRow);
        
        
        var boardsBorderTopSection = UITools.CreateColorConfigurationRow(
            "<b>Boards: Border Top</b>",
            ReskinProfileManager.currentProfile.boardsBorderTopColor,
            false,
            newColor =>
            {
                ReskinProfileManager.currentProfile.boardsBorderTopColor =
                    newColor;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateBoards();
            },
            () => { ReskinProfileManager.SaveProfile(); }
        );
        contentScrollViewContent.Add(boardsBorderTopSection);
        
        
        var boardsMiddleSection = UITools.CreateColorConfigurationRow(
            "<b>Boards: Middle</b>",
            ReskinProfileManager.currentProfile.boardsMiddleColor,
            false,
            newColor =>
            {
                ReskinProfileManager.currentProfile.boardsMiddleColor =
                    newColor;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateBoards();
            },
            () => { ReskinProfileManager.SaveProfile(); }
        );
        contentScrollViewContent.Add(boardsMiddleSection);
        
        var boardsBorderBottomSection = UITools.CreateColorConfigurationRow(
            "<b>Boards: Border Bottom</b>",
            ReskinProfileManager.currentProfile.boardsBorderBottomColor,
            false,
            newColor =>
            {
                ReskinProfileManager.currentProfile.boardsBorderBottomColor =
                    newColor;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateBoards();
            },
            () => { ReskinProfileManager.SaveProfile(); }
        );
        contentScrollViewContent.Add(boardsBorderBottomSection);
        
        var pillarsColorSection = UITools.CreateColorConfigurationRow(
            "<b>Glass Pillars</b>",
            ReskinProfileManager.currentProfile.pillarsColor,
            false,
            newColor =>
            {
                ReskinProfileManager.currentProfile.pillarsColor =
                    newColor;
                ReskinProfileManager.SaveProfile();
                ArenaSwapper.UpdateGlassAndPillars();
            },
            () => { ReskinProfileManager.SaveProfile(); }
        );
        contentScrollViewContent.Add(pillarsColorSection);
        
        var glassSmoothnessRow = UITools.CreateConfigurationRow();
        glassSmoothnessRow.Add(UITools.CreateConfigurationLabel("Glass Smoothness"));
        var glassSmoothnessSlider = UITools.CreateConfigurationSlider(0, 1, ReskinProfileManager.currentProfile.glassSmoothness, 300);

        glassSmoothnessSlider.RegisterCallback<ChangeEvent<float>>(evt =>
        {
            ReskinProfileManager.currentProfile.glassSmoothness = evt.newValue;
            ArenaSwapper.UpdateGlassAndPillars();
        });
        UITools.RegisterSliderSave(glassSmoothnessSlider, () => ReskinProfileManager.SaveProfile());

        glassSmoothnessRow.Add(glassSmoothnessSlider);
        contentScrollViewContent.Add(glassSmoothnessRow);
        
        // GOAL NET
        var netReskins = ReskinRegistry.GetReskinChoices("net", out var unchangedNet);
        UITools.AddReskinDropdownRow(contentScrollViewContent, "Goal Net", netReskins,
            ReskinProfileManager.currentProfile.net, unchangedNet, "net", null);
        return;

        void UpdateSliderState()
        {
            if (ReskinProfileManager.currentProfile.crowdEnabled)
            {
                spectatorDensitySlider.SetEnabled(true);
                spectatorDensitySlider.style.opacity = 1f;
            }
            else
            {
                spectatorDensitySlider.SetEnabled(false);
                spectatorDensitySlider.style.opacity = 0.5f;
            }
        }
    }
}
