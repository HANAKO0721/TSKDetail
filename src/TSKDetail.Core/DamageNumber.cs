using System;
using System.Globalization;

namespace TSKDetail.Core;

public static class DamageNumber
{
    public static string Format(decimal value)
    {
        decimal magnitude = Math.Abs(value);
        decimal unit = magnitude >= 100000000m ? 100000000m : magnitude >= 10000m ? 10000m : 1m;
        decimal rounded = Math.Round(value / unit, 2, MidpointRounding.AwayFromZero);
        if (unit < 100000000m && Math.Abs(rounded) >= 10000m)
        {
            unit *= 10000m;
            rounded = Math.Round(value / unit, 2, MidpointRounding.AwayFromZero);
        }
        if (rounded == 0m) return "0";
        string suffix = unit == 100000000m ? "e" : unit == 10000m ? "w" : "";
        return rounded.ToString("0.##", CultureInfo.InvariantCulture) + suffix;
    }
}
