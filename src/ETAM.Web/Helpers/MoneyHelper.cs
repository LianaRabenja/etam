using System.Globalization;
using System.Text.RegularExpressions;

namespace ETAM.Web.Helpers;

public static class MoneyHelper
{
    // Convertit "700,000" en 700000
    public static decimal Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return 0m;

        string cleaned = Regex.Replace(value, @"[\s\u00A0\u202F]", "");

        // La virgule et le point sont considérés
        // comme séparateurs de milliers.
        cleaned = cleaned.Replace(",", "").Replace(".", "");

        return decimal.Parse(
            cleaned,
            NumberStyles.Number,
            CultureInfo.InvariantCulture
        );
    }

    // Affiche 700000 sous la forme 700,000
    public static string Format(decimal value)
    {
        return value.ToString("#,##0", CultureInfo.GetCultureInfo("en-US"));
    }
}