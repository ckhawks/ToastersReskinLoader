using System;
using System.Globalization;
using ToasterReskinLoader.audio;
using Xunit;

public class GruntPitchTests
{
    [Fact]
    public void StockPitchDoesNotChangeTheImpactCurve()
    {
        Assert.Equal(0.83f, GruntPitch.Apply(0.83f, 0));
        Assert.Equal(1.15f, GruntPitch.Apply(1.15f, 0));
        Assert.Equal("", GruntPitch.Encode(0));
    }

    [Fact]
    public void PreviewAndRemoteImpactsUseTheSameRelativeShift()
    {
        for (int steps = -GruntPitch.Range; steps <= GruntPitch.Range; steps++)
        {
            int remote = GruntPitch.Decode(GruntPitch.Encode(steps));
            Assert.Equal(steps, remote);
            float preview = GruntPitch.Apply(1f, steps);
            Assert.Equal(Math.Pow(2, steps / 12.0), preview, 5);
            Assert.Equal(0.85f * preview, GruntPitch.Apply(0.85f, remote), 5);
            Assert.Equal(1.15f * preview, GruntPitch.Apply(1.15f, remote), 5);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" 3 ")]
    [InlineData("NaN")]
    [InlineData("2.5")]
    [InlineData("-7")]
    [InlineData("7")]
    [InlineData("9999999999999999")]
    public void MissingOrInvalidPresenceUsesStockPitch(string value)
    {
        Assert.Equal(0, GruntPitch.Decode(value));
    }

    [Fact]
    public void BadLocalSettingsStayInRangeEvenAcrossLocales()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            Assert.Equal("-6", GruntPitch.Encode(int.MinValue));
            Assert.Equal("6", GruntPitch.Encode(int.MaxValue));
            Assert.Equal(-6, GruntPitch.Decode("-6"));
            Assert.Equal(GruntPitch.Apply(1, 6), GruntPitch.Apply(1, int.MaxValue));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
