using System.Globalization;
using System.Text;

namespace ETAM.Domain.Common;

/// <summary>Outils de comparaison de libellés saisis à la main.</summary>
public static class Texte
{
    /// <summary>
    /// Ramène un libellé à une forme comparable : minuscules, sans accents, sans
    /// ponctuation, espaces réduits. « Ciment  CEM-II » et « ciment cem ii » donnent
    /// la même clé. Sert à reconnaître qu'une ligne de prévision et un article du
    /// stock ou du plan parlent de la même chose.
    /// </summary>
    public static string Normaliser(string? valeur)
    {
        if (string.IsNullOrWhiteSpace(valeur)) return string.Empty;

        // « œ » et « æ » ne se décomposent pas : on les écrit en deux lettres, sinon
        // « main d'œuvre » et « main d'oeuvre » ne seraient pas reconnus identiques.
        var decompose = valeur.Trim().ToLowerInvariant()
            .Replace("œ", "oe").Replace("æ", "ae")
            .Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decompose.Length);
        var espace = false;

        foreach (var c in decompose)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                espace = false;
            }
            else if (!espace && sb.Length > 0)
            {
                sb.Append(' ');
                espace = true;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Deux libellés désignent la même chose une fois normalisés.</summary>
    public static bool Identiques(string? a, string? b)
    {
        var na = Normaliser(a);
        return na.Length > 0 && na == Normaliser(b);
    }
}
