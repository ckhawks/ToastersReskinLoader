using System;
using Newtonsoft.Json.Linq;

namespace ToasterReskinLoader.survey;

// What this player has been asked so far. Saved in ModSettings. It belongs to one survey: a new
// survey id starts over, so turning one down doesn't turn down the next.
public class SurveyPromptState
{
    public string Survey { get; set; }
    public int TimesShown { get; set; }
    public DateTime LastShownUtc { get; set; }
    public bool Declined { get; set; }
}

public readonly struct SurveyOffer
{
    public readonly string Survey;
    public readonly string Url;

    public SurveyOffer(string survey, string url)
    {
        Survey = survey;
        Url = url;
    }
}

// The parts of the survey pop-up that need no Unity: reading PuckStats' answer and deciding
// whether it is time to ask.
public static class SurveyPromptRules
{
    // The survey is open for two weeks.
    public const int MaxTimesShown = 3;
    public static readonly TimeSpan WaitBetween = TimeSpan.FromDays(3);

    private const string SurveyHost = "puckstats.io";

    // False for { "prompt": false } and for anything unexpected, including a link to another site.
    public static bool TryReadAnswer(string json, out SurveyOffer offer)
    {
        offer = default;
        JObject answer;
        try { answer = JObject.Parse(json); }
        catch (Newtonsoft.Json.JsonException) { return false; }

        if (answer["prompt"] is not JValue { Value: true }) return false;
        if (answer["survey"] is not JValue { Value: string { Length: > 0 } survey }) return false;
        if (answer["url"] is not JValue { Value: string link }) return false;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var url)) return false;
        if (url.Scheme != Uri.UriSchemeHttps || url.Host != SurveyHost) return false;

        offer = new SurveyOffer(survey, url.AbsoluteUri);
        return true;
    }

    public static bool IsDue(SurveyPromptState state, string survey, DateTime nowUtc)
    {
        if (state == null || state.Survey != survey) return true;
        return !state.Declined
            && state.TimesShown < MaxTimesShown
            && nowUtc - state.LastShownUtc >= WaitBetween;
    }

    public static SurveyPromptState AfterShowing(SurveyPromptState state, string survey, DateTime nowUtc) => new()
    {
        Survey = survey,
        TimesShown = state != null && state.Survey == survey ? state.TimesShown + 1 : 1,
        LastShownUtc = nowUtc,
    };
}
