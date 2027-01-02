using System;
using System.Collections;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using ToasterReskinLoader.api;
using ToasterReskinLoader.core;
using ToasterReskinLoader.ui;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace ToasterReskinLoader.survey;

// Asks the player to take the Puck community survey on PuckStats, with a small card beside the
// main menu, written as a message from Toaster. It never blocks the menu, and any failure shows nothing. PuckStats decides who is
// asked (survey open, not finished yet): see docs/survey.md in the puckstats repo.
public static class SurveyPrompt
{
    private static SurveyPromptView view;

    // Statics outlive a runtime disable, so turning TRL off and on doesn't ask again.
    private static bool askedThisLaunch;

    public static void Initialize()
    {
        if (askedThisLaunch) return;
        askedThisLaunch = true;

        var host = new GameObject("TRL_SurveyPromptView");
        UnityEngine.Object.DontDestroyOnLoad(host);
        view = host.AddComponent<SurveyPromptView>();
        view.StartCoroutine(Ask());
    }

    // Destroying the host also stops a question still waiting for its answer.
    public static void Teardown()
    {
        if (view == null) return;
        UIManager.UnregisterView(view);
        UnityEngine.Object.Destroy(view.gameObject);
        view = null;
    }

    private static IEnumerator Ask()
    {
        yield return AppearanceAPI.WaitForTicket();
        if (AppearanceAPI.CachedTicket == null) yield break;

        string body = JsonConvert.SerializeObject(new { ticket = AppearanceAPI.CachedTicket });
        using var request = new UnityWebRequest($"{AppearanceAPI.BaseUrl}/api/survey/prompt", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        request.timeout = 15;
        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Plugin.LogDebug($"[Survey] No answer: {request.error}");
            yield break;
        }
        if (!SurveyPromptRules.TryReadAnswer(request.downloadHandler.text, out var offer)) yield break;
        if (!SurveyPromptRules.IsDue(Plugin.modSettings.SurveyPrompt, offer.Survey, DateTime.UtcNow)) yield break;

        view.Offer(offer);
        UIManager.RegisterView(view);
    }
}

public class SurveyPromptView : UIView
{
    private SurveyOffer offer;
    private bool isOpen;
    private bool isCounted;
    private Texture2D senderPicture;

    protected override string ViewName => "TRLSurveyPromptView";

    // StartupLoader's overlay hides the card but lets clicks through to it, so wait for it to go.
    protected override bool ShouldBeVisible =>
        isOpen
        && GlobalStateManager.UINavigation.Screen == UIScreen.MainMenu
        && !ReskinManagerMenu.IsOpen
        && !StartupLoader.IsRunning;

    public override void OnDestroy()
    {
        Destroy(senderPicture);
        base.OnDestroy();
    }

    public void Offer(SurveyOffer newOffer)
    {
        senderPicture = LoadSenderPicture();
        offer = newOffer;
        isOpen = true;
    }

    // Counted when it is really on screen, and before the player answers, so quitting the game
    // with the card open counts as Later.
    protected override void HandleShown()
    {
        if (isCounted) return;
        isCounted = true;
        Plugin.modSettings.SurveyPrompt =
            SurveyPromptRules.AfterShowing(Plugin.modSettings.SurveyPrompt, offer.Survey, DateTime.UtcNow);
        // If it can't be remembered, don't show it: No Thanks would be forgotten too.
        if (!TrySave()) isOpen = false;
    }

    private static bool TrySave()
    {
        try
        {
            Plugin.modSettings.Save();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError($"[Survey] Could not save the answer: {e.Message}");
            return false;
        }
    }

    // The player's own browser rather than the Steam overlay: the survey takes 10 to 15 minutes and
    // keeps its place in the browser, and the overlay closes with the game or may be turned off.
    // PuckStats stops asking once they finish, so this needs no more saving than Later does.
    private void TakeSurvey()
    {
        isOpen = false;
        Application.OpenURL(offer.Url);
    }

    private void Later() => isOpen = false;

    private void Decline()
    {
        isOpen = false;
        Plugin.modSettings.SurveyPrompt.Declined = true;
        TrySave();
    }

    protected override VisualElement ResolveView(VisualElement root)
    {
        var host = new VisualElement { name = ViewName, pickingMode = PickingMode.Ignore };
        host.style.position = Position.Absolute;
        host.style.left = 0;
        host.style.top = 0;
        host.style.right = 0;
        host.style.bottom = 0;
        MenuTheme.Apply(host);
        host.Add(CreateCard());

        // Under the game's own pop-ups, whose view sits a few levels below the root.
        var popupLayer = UITools.GetView<UIPopups>()?.View;
        while (popupLayer != null && popupLayer.parent != root) popupLayer = popupLayer.parent;
        if (popupLayer != null) root.Insert(root.IndexOf(popupLayer), host);
        else root.Add(host);
        return host;
    }

    private VisualElement CreateCard()
    {
        var title = MenuTheme.CreateLabel("trl-page__title", "Community Survey");
        var message = MenuTheme.CreateLabel("trl-label",
            "Hey! I'm running a survey to learn more about the Puck community: how you play, what you love, " +
            "and what needs fixing. I'd really like to hear from you.");
        var details = MenuTheme.CreateLabel("trl-label",
            "It takes 10 to 15 minutes, there's no login, and you can skip any question. This is my own " +
            "survey for the community, not an official Puck one, but I'll share the results with the rest of the dev team.");
        title.style.marginBottom = 8;
        details.style.marginTop = 10;

        var card = MenuTheme.CreateElement("trl-window", title, message, details, CreateSender());
        // Beside the menu buttons, above the footer.
        card.style.left = 288;
        card.style.top = StyleKeyword.Auto;
        card.style.bottom = 80;
        card.style.width = 460;
        card.style.maxWidth = StyleKeyword.None;
        card.style.paddingLeft = 24;
        card.style.paddingRight = 24;
        card.style.paddingTop = 20;
        card.style.paddingBottom = 20;

        var take = CreateButton("Take the Survey", TakeSurvey);
        take.AddToClassList("trl-segment");
        take.AddToClassList("trl-segment--selected");
        AddExternalLinkIcon(take);
        // The white button's picture covers the theme's hover colour.
        take.RegisterCallback<MouseEnterEvent>(_ => take.style.unityBackgroundImageTintColor = new Color(0.85f, 0.85f, 0.85f));
        take.RegisterCallback<MouseLeaveEvent>(_ => take.style.unityBackgroundImageTintColor = StyleKeyword.Null);

        var buttons = new VisualElement();
        buttons.style.flexDirection = FlexDirection.Row;
        buttons.style.marginTop = 16;
        buttons.Add(take);
        foreach (var button in new[] { CreateButton("Later", Later), CreateButton("No Thanks", Decline) })
        {
            button.style.marginLeft = 8;
            buttons.Add(button);
        }
        card.Add(buttons);
        return card;
    }

    // Signs the message.
    private VisualElement CreateSender()
    {
        var picture = new VisualElement();
        picture.style.width = 36;
        picture.style.height = 36;
        picture.style.marginRight = 10;
        picture.style.backgroundImage = senderPicture;

        var name = MenuTheme.CreateLabel("trl-heading", "Toaster");
        name.style.marginTop = 0;
        name.style.marginBottom = 0;

        var sender = new VisualElement();
        sender.style.flexDirection = FlexDirection.Row;
        sender.style.alignItems = Align.Center;
        sender.style.marginTop = 14;
        sender.Add(picture);
        sender.Add(name);
        return sender;
    }

    // A box with an arrow leaving its top right corner: this button opens the browser. Drawn on the
    // button itself, because a button with a child element stops sizing to its text.
    private static void AddExternalLinkIcon(Button button)
    {
        button.style.paddingRight = 38;
        button.generateVisualContent += context =>
        {
            var painter = context.painter2D;
            var corner = new Vector2(button.layout.width - 29, (button.layout.height - 14) / 2);
            painter.strokeColor = new Color32(25, 25, 25, 255);
            painter.lineWidth = 1.8f;
            DrawLine(painter, corner, new(6, 2), new(1, 2), new(1, 13), new(12, 13), new(12, 8));
            DrawLine(painter, corner, new(8.5f, 1), new(13, 1), new(13, 5.5f));
            DrawLine(painter, corner, new(13, 1), new(6, 8));
        };
    }

    private static void DrawLine(Painter2D painter, Vector2 corner, params Vector2[] points)
    {
        painter.BeginPath();
        painter.MoveTo(corner + points[0]);
        for (int i = 1; i < points.Length; i++) painter.LineTo(corner + points[i]);
        painter.Stroke();
    }

    private static Texture2D LoadSenderPicture()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("toaster.png");
        var bytes = new byte[stream.Length];
        stream.Read(bytes, 0, bytes.Length);
        var texture = new Texture2D(2, 2);
        texture.LoadImage(bytes);
        return texture;
    }

    private static Button CreateButton(string text, Action onClick)
    {
        var button = new Button(onClick) { text = text };
        UITools.AddHoverEffectsForButton(button);
        button.style.marginTop = 0;
        button.style.marginBottom = 0;
        return button;
    }
}
