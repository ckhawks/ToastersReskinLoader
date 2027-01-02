using System;
using ToasterReskinLoader.survey;
using Xunit;

public class SurveyPromptRulesTests
{
    static readonly DateTime now = new(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ReadsAnOffer()
    {
        Assert.True(SurveyPromptRules.TryReadAnswer(
            """{"prompt":true,"survey":"2027","url":"https://puckstats.io/survey/i/a-B_1"}""", out var offer));
        Assert.Equal("2027", offer.Survey);
        Assert.Equal("https://puckstats.io/survey/i/a-B_1", offer.Url);
    }

    [Theory]
    [InlineData("""{"prompt":false}""")]
    [InlineData("""{"prompt":"true","survey":"2027","url":"https://puckstats.io/survey"}""")]
    [InlineData("""{"prompt":true,"url":"https://puckstats.io/survey"}""")]
    [InlineData("""{"prompt":true,"survey":"","url":"https://puckstats.io/survey"}""")]
    [InlineData("""{"prompt":true,"survey":"2027"}""")]
    [InlineData("""{"prompt":true,"survey":"2027","url":"http://puckstats.io/survey"}""")]
    [InlineData("""{"prompt":true,"survey":"2027","url":"https://puckstats.io.evil.com/survey"}""")]
    [InlineData("""{"prompt":true,"survey":"2027","url":"https://puckstats.io@evil.com/survey"}""")]
    [InlineData("""{"prompt":true,"survey":"2027","url":"file:///C:/Windows/notepad.exe"}""")]
    [InlineData("""{"prompt":true,"survey":"2027","url":"/survey"}""")]
    [InlineData("[]")]
    [InlineData("<html>502</html>")]
    [InlineData("")]
    public void ShowsNothingForAnythingElse(string json)
    {
        Assert.False(SurveyPromptRules.TryReadAnswer(json, out _));
    }

    [Fact]
    public void AsksThreeTimesThreeDaysApart()
    {
        SurveyPromptState state = null;
        var time = now;
        for (int i = 0; i < 3; i++)
        {
            Assert.True(SurveyPromptRules.IsDue(state, "2027", time));
            state = SurveyPromptRules.AfterShowing(state, "2027", time);
            Assert.False(SurveyPromptRules.IsDue(state, "2027", time.AddDays(2.9)));
            time = time.AddDays(3);
        }
        Assert.False(SurveyPromptRules.IsDue(state, "2027", time.AddDays(300)));
    }

    [Fact]
    public void NoThanksLastsUntilTheNextSurvey()
    {
        var state = SurveyPromptRules.AfterShowing(null, "2027", now);
        state.Declined = true;
        Assert.False(SurveyPromptRules.IsDue(state, "2027", now.AddDays(30)));
        Assert.True(SurveyPromptRules.IsDue(state, "2028", now.AddDays(365)));

        var next = SurveyPromptRules.AfterShowing(state, "2028", now.AddDays(365));
        Assert.False(next.Declined);
        Assert.Equal(1, next.TimesShown);
    }
}
