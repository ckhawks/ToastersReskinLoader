using System;
using System.Globalization;

namespace ToasterReskinLoader.audio;

internal static class GruntPitch
{
    internal const int Range = 6;

    internal static int Clamp(int steps) => Math.Max(-Range, Math.Min(Range, steps));

    internal static float Apply(float original, int steps) =>
        steps == 0 ? original : original * (float)Math.Pow(2, Clamp(steps) / 12.0);

    // An absent key is the stock voice, including peers without this version of TRL.
    internal static string Encode(int steps) =>
        steps == 0 ? "" : Clamp(steps).ToString(CultureInfo.InvariantCulture);

    internal static int Decode(string value) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int steps)
            && steps >= -Range && steps <= Range ? steps : 0;
}
