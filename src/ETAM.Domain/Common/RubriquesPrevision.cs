namespace ETAM.Domain.Common;

/// <summary>
/// Les rubriques communes au plan du projet (prévision globale) et à la prévision
/// réelle (journalière). Une liste fixe, et la même des deux côtés : c'est ce qui
/// permet de suivre, rubrique par rubrique, ce qui a été prévu et ce qui reste.
///
/// L'ordre de ce tableau est l'ordre d'affichage dans les écrans.
/// </summary>
public static class RubriquesPrevision
{
    public const string Approvisionnement = "Approvisionnement";
    public const string MaterielEtEngin = "Matériel et engin";
    public const string MainOeuvreEtPrestation = "Main d'œuvre et prestation";
    public const string Imprevus = "Imprévus";
    public const string Divers = "Divers";
    public const string Personnel = "Personnel";

    public static readonly string[] Toutes =
    {
        Approvisionnement, MaterielEtEngin, MainOeuvreEtPrestation, Imprevus, Divers, Personnel
    };

    /// <summary>
    /// Rang d'affichage d'une rubrique. Les anciennes rubriques libres, saisies
    /// avant la liste fixe, passent après les six rubriques officielles.
    /// </summary>
    public static int Ordre(string? rubrique)
    {
        var cle = Texte.Normaliser(rubrique);
        for (var i = 0; i < Toutes.Length; i++)
            if (Texte.Normaliser(Toutes[i]) == cle) return i;
        return Toutes.Length;
    }
}
