using ToasterReskinLoader.core;

namespace ToasterReskinLoader.emotes;

// Chat emotes from puckstats: see EmoteFeed for where sets come from and how :name:
// resolves per sender.
public static class EmoteRuntime
{
    public static EmoteAtlas Atlas { get; private set; }

    // Read per message so settings changes apply to new messages straight away.
    public static bool Enabled => Settings.Current?.enableEmotes ?? true;

    public static EmoteFormatOptions FormatOptions => new EmoteFormatOptions
    {
        Render = Enabled,
        WhenHidden = ParseHiddenMode(Settings.Current?.emotesWhenHidden),
        // Big emote-only lines were too big; emotes always render at text size.
        Jumbo = false,
    };

    static EmoteAnimator animator;
    static EmoteFeed feed;
    static EmoteHover hover;
    static EmoteInput input;

    static HiddenEmoteMode ParseHiddenMode(string value)
    {
        switch (value)
        {
            case "remove":
                return HiddenEmoteMode.Remove;
            case "hideEmoteOnly":
                return HiddenEmoteMode.HideEmoteOnly;
            default:
                return HiddenEmoteMode.ShowName;
        }
    }

    public static void Setup()
    {
        Atlas = EmoteAtlas.Create();
        SpriteAssetRegistry.Register(Atlas.SpriteAsset);
        animator = EmoteAnimator.Create(Atlas);
        if (animator == null)
        {
            // Without CopyTexture nothing can be put in the atlas.
            Teardown();
            return;
        }
        animator.CollectVisible = ids =>
        {
            EmoteChat.CollectVisible(ids);
            EmoteInput.CollectVisible(ids);
            EmoteHover.CollectVisible(ids);
            EmoteQuickChatMenu.CollectVisible(ids);
        };
        // Before the feed starts, so the local set's first arrival reaches other mods.
        EmoteFeed.SetsChanged += EmoteAPI.OnSetsChanged;
        feed = EmoteFeed.Create(Atlas, animator);
        EmoteChat.Setup();
        EmoteQuickChatMenu.Setup();
        hover = EmoteHover.Create(Atlas);
        input = EmoteInput.Create(Atlas);
    }

    // Plugin.OnDisable entry point (also used when Setup can't finish).
    // Order matters inside: the chat / quick chat restore and the hover and
    // input teardown run while the atlas still exists, the sprite asset is
    // unregistered from the text caches before it is destroyed. Relative to
    // harmony.UnpatchSelf it can run either side (the chat patches only call
    // into the already-cleared state), but running it BEFORE the unpatch
    // matches the existing OnDisable order. Every step is isolated so one
    // failure can't strand the rest. Idempotent.
    public static void Teardown()
    {
        Step("input", () =>
        {
            input?.Destroy();
            input = null;
        });
        Step("hover", () =>
        {
            hover?.Destroy();
            hover = null;
        });
        Step("chat", EmoteChat.Teardown);
        Step("quick chat", EmoteQuickChatMenu.Teardown);
        Step("api", () =>
        {
            EmoteFeed.SetsChanged -= EmoteAPI.OnSetsChanged;
            EmoteAPI.Reset();
        });
        Step("feed", () =>
        {
            feed?.Destroy();
            feed = null;
        });
        Step("animator", () =>
        {
            animator?.Destroy();
            animator = null;
        });
        Step("atlas", () =>
        {
            if (Atlas != null)
            {
                EmoteAtlas atlas = Atlas;
                Atlas = null;
                try
                {
                    SpriteAssetRegistry.Unregister(atlas.SpriteAsset);
                }
                finally
                {
                    atlas.Destroy();
                }
            }
        });
    }

    static void Step(string name, System.Action action)
    {
        try
        {
            action();
        }
        catch (System.Exception e)
        {
            Plugin.LogError($"[Emotes] Teardown step '{name}' failed: {e.Message}");
        }
    }
}
