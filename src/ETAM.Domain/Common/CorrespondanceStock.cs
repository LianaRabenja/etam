using ETAM.Domain.Entities;

namespace ETAM.Domain.Common;

/// <summary>
/// Retrouve l'article du stock qui correspond à une ligne de prévision (ou de demande),
/// pour l'entrée automatique en stock à l'exécution.
///
/// Une seule règle, utilisée à la fois pour faire l'entrée et pour expliquer à
/// l'Administrateur pourquoi une ligne n'est PAS entrée : auparavant, une ligne
/// écrite « m³ » contre « m3 » au stock était ignorée sans un mot.
/// </summary>
public static class CorrespondanceStock
{
    public enum Raison
    {
        /// <summary>Article trouvé, unités compatibles : la ligne entre en stock.</summary>
        Trouve,
        /// <summary>Main d'œuvre, personnel : ce n'est pas du matériau.</summary>
        PasUnMateriau,
        /// <summary>Aucun article de ce nom dans le stock du chantier.</summary>
        AbsentDuStock,
        /// <summary>Plusieurs articles ressemblent à la désignation : on ne choisit pas au hasard.</summary>
        Ambigu,
        /// <summary>Article trouvé, mais l'unité de la ligne n'est pas celle du stock.</summary>
        UniteDifferente,
        /// <summary>Le plan du projet déclare ce matériau « pas géré en stock » (case Stock décochée).</summary>
        NonStocke
    }

    public sealed record Resultat(Materiau? Materiau, Raison Raison);

    /// <summary>Rubriques qui ne contiennent jamais de matériaux à stocker.</summary>
    private static readonly string[] RubriquesSansStock =
        { RubriquesPrevision.MainOeuvreEtPrestation, RubriquesPrevision.Personnel };

    /// <param name="stocke">Faux quand la ligne du plan visée a sa case « Stock » décochée.</param>
    public static Resultat Trouver(string? rubrique, string designation, string? unite, long? materiauId,
        IReadOnlyList<Materiau> materiaux, bool stocke = true)
    {
        if (!stocke) return new Resultat(null, Raison.NonStocke);

        // Lien direct posé par une demande : il fait foi.
        var mat = materiauId is long id ? materiaux.FirstOrDefault(m => m.Id == id) : null;

        if (mat is null)
        {
            if (RubriquesSansStock.Any(r => Texte.Identiques(r, rubrique)))
                return new Resultat(null, Raison.PasUnMateriau);

            // 1. Même désignation (sans majuscules, accents ni ponctuation).
            mat = materiaux.FirstOrDefault(m => Texte.Identiques(m.Designation, designation));

            // 2. Sinon, une désignation qui contient l'autre (« Sable » / « Sable fin »),
            //    à condition qu'il n'y ait qu'UN seul candidat.
            if (mat is null)
            {
                var d = Texte.Normaliser(designation);
                var candidats = d.Length < 3
                    ? new List<Materiau>()
                    : materiaux.Where(m =>
                    {
                        var md = Texte.Normaliser(m.Designation);
                        return md.Length >= 3 && (md.Contains(d) || d.Contains(md));
                    }).ToList();

                if (candidats.Count > 1) return new Resultat(null, Raison.Ambigu);
                mat = candidats.FirstOrDefault();
            }

            if (mat is null) return new Resultat(null, Raison.AbsentDuStock);
        }

        if (!string.IsNullOrWhiteSpace(unite) && !string.IsNullOrWhiteSpace(mat.Unite) && !MemeUnite(unite, mat.Unite))
            return new Resultat(mat, Raison.UniteDifferente);

        return new Resultat(mat, Raison.Trouve);
    }

    /// <summary>« m³ », « m3 », « M3 », « mc » sont la même unité ; « sacs » et « sac » aussi.</summary>
    public static bool MemeUnite(string? a, string? b) => NormaliserUnite(a) == NormaliserUnite(b);

    public static string NormaliserUnite(string? unite)
    {
        var u = Texte.Normaliser((unite ?? "").Replace("³", "3").Replace("²", "2")).Replace(" ", "");
        if (u.Length > 3 && u.EndsWith('s')) u = u[..^1];   // sacs → sac, tonnes → tonne
        return u switch
        {
            "m3" or "mc" or "metrecube" or "metre3" => "m3",
            "m2" or "metrecarre" => "m2",
            "u" or "un" or "unite" or "pce" or "piece" or "pc" or "pcs" or "nombre" or "nbre" or "nb" => "u",
            "t" or "tonne" or "tn" => "t",
            "kg" or "kilo" or "kilogramme" => "kg",
            "l" or "lt" or "litre" => "l",
            "j" or "jr" or "jour" => "j",
            "fft" or "ff" or "forfait" => "fft",
            _ => u
        };
    }

    /// <summary>Explication lisible, pour le message affiché après l'exécution.</summary>
    public static string Expliquer(Resultat r, string designation, string? unite) => r.Raison switch
    {
        Raison.AbsentDuStock => $"« {designation} » : aucun article de ce nom dans le stock du chantier",
        Raison.Ambigu => $"« {designation} » : plusieurs articles du stock y ressemblent, précisez la désignation",
        Raison.NonStocke => $"« {designation} » : pas géré en stock",
        Raison.UniteDifferente => $"« {designation} » : unité « {unite} » différente de celle du stock « {r.Materiau?.Unite} »",
        _ => $"« {designation} »"
    };

    /// <summary>
    /// Matériau de la rubrique Approvisionnement absent du stock du chantier : il est
    /// créé dans le stock à l'exécution de la prévision (même nom, même unité). Jamais
    /// quand le nom ressemble à plusieurs articles ou que l'unité diffère : on
    /// créerait un doublon.
    /// </summary>
    public static bool ACreer(Resultat r, string? rubrique) =>
        r.Raison == Raison.AbsentDuStock && Texte.Identiques(rubrique, RubriquesPrevision.Approvisionnement);

    /// <summary>Nouvel article du stock pour une ligne de prévision hors stock.</summary>
    public static Materiau NouvelArticle(long chantierId, string designation, string? unite, decimal prixUnitaire, decimal quantite)
    {
        var u = string.IsNullOrWhiteSpace(unite) ? "u" : unite.Trim();
        return new Materiau
        {
            ChantierId = chantierId,
            Categorie = RubriquesPrevision.Approvisionnement,
            Designation = designation.Trim(),
            Unite = u.Length > 20 ? u[..20] : u,
            PrixUnitaire = prixUnitaire,
            Besoin = quantite
        };
    }
}
