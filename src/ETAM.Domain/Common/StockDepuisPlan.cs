using ETAM.Domain.Entities;

namespace ETAM.Domain.Common;

/// <summary>
/// Prépare le stock d'un chantier à partir de son plan du projet.
///
/// Chaque ligne de la rubrique Approvisionnement cochée « Stock » devient un article du stock, avec
/// la même désignation et la même unité que le plan : c'est ce qui garantit que
/// l'entrée automatique à l'exécution des prévisions retrouve l'article
/// (<see cref="CorrespondanceStock"/>). La quantité prévue au plan devient le
/// besoin (objectif) de l'article.
///
/// Rien n'est jamais supprimé ni renommé : un article déjà présent est seulement
/// complété (besoin). Une ligne qui ressemble à plusieurs articles, ou dont l'unité
/// diffère de celle du stock, est laissée de côté et signalée plutôt que de créer
/// un doublon.
/// </summary>
public static class StockDepuisPlan
{
    public sealed record BesoinModifie(Materiau Materiau, decimal Ancien, decimal Nouveau);

    public sealed class Bilan
    {
        public List<Materiau> Crees { get; } = new();
        public List<BesoinModifie> Besoins { get; } = new();
        public List<string> Ignores { get; } = new();
        public bool Vide => Crees.Count == 0 && Besoins.Count == 0 && Ignores.Count == 0;
    }

    /// <summary>Seules les lignes de cette rubrique sont des matériaux à stocker.</summary>
    public static bool EstAStocker(string? rubrique) =>
        Texte.Identiques(rubrique, RubriquesPrevision.Approvisionnement);

    /// <param name="lignes">Lignes de TOUS les plans actifs du chantier.</param>
    /// <param name="materiaux">Articles actuels du stock du chantier (suivis : ils peuvent être modifiés).</param>
    public static Bilan Preparer(long chantierId, IEnumerable<PrevisionGlobaleLigne> lignes, IReadOnlyList<Materiau> materiaux)
    {
        var bilan = new Bilan();
        var existants = materiaux.ToList();
        var tous = materiaux.ToList();
        var besoinParArticle = new Dictionary<Materiau, decimal>(ReferenceEqualityComparer.Instance);

        var aStocker = lignes.Where(l => EstAStocker(l.Rubrique) && l.Stocke && l.Quantite > 0
                                         && !string.IsNullOrWhiteSpace(l.Designation)).ToList();

        // Noms que le plan donne exactement : un article qui porte l'un de ces noms
        // lui appartient, il ne sert pas de « ressemblance » à une autre ligne.
        var nomsDuPlan = aStocker.Select(l => Texte.Normaliser(l.Designation)).ToHashSet();

        foreach (var l in aStocker)
        {
            var d = Texte.Normaliser(l.Designation);

            // 1. Article du même nom (déjà en stock, ou créé par une ligne précédente).
            var mat = tous.FirstOrDefault(m => Texte.Normaliser(m.Designation) == d);

            // 2. Sinon, un article saisi à la main qui ressemble (« Sable fin » pour « Sable »),
            //    s'il est le seul et qu'aucune autre ligne du plan ne porte son nom.
            //    Pas de ressemblance entre deux lignes du plan : « Sable » et « Sable fin »
            //    au plan donnent deux articles.
            if (mat is null && d.Length >= 3)
            {
                var candidats = existants.Where(m =>
                {
                    var md = Texte.Normaliser(m.Designation);
                    return md.Length >= 3 && !nomsDuPlan.Contains(md) && (md.Contains(d) || d.Contains(md));
                }).ToList();

                if (candidats.Count > 1)
                {
                    bilan.Ignores.Add(CorrespondanceStock.Expliquer(
                        new CorrespondanceStock.Resultat(null, CorrespondanceStock.Raison.Ambigu), l.Designation, l.Unite));
                    continue;
                }
                mat = candidats.FirstOrDefault();
            }

            // 3. Sinon, on le crée.
            mat ??= Creer(chantierId, l, tous, bilan);

            if (!string.IsNullOrWhiteSpace(l.Unite) && !CorrespondanceStock.MemeUnite(l.Unite, mat.Unite))
            {
                bilan.Ignores.Add(CorrespondanceStock.Expliquer(
                    new CorrespondanceStock.Resultat(mat, CorrespondanceStock.Raison.UniteDifferente), l.Designation, l.Unite));
                continue;
            }

            besoinParArticle[mat] = besoinParArticle.GetValueOrDefault(mat) + l.Quantite;
        }

        // Le besoin de l'article suit le plan (somme des lignes qui y mènent).
        foreach (var (mat, besoin) in besoinParArticle)
        {
            if (mat.Besoin == besoin) continue;
            if (!bilan.Crees.Contains(mat))
                bilan.Besoins.Add(new BesoinModifie(mat, mat.Besoin, besoin));
            mat.Besoin = besoin;
        }

        return bilan;
    }

    private static Materiau Creer(long chantierId, PrevisionGlobaleLigne l, List<Materiau> tous, Bilan bilan)
    {
        var unite = string.IsNullOrWhiteSpace(l.Unite) ? "u" : l.Unite.Trim();
        var mat = new Materiau
        {
            ChantierId = chantierId,
            Categorie = RubriquesPrevision.Approvisionnement,
            Designation = l.Designation.Trim(),
            Unite = unite.Length > 20 ? unite[..20] : unite,
            PrixUnitaire = l.PrixUnitaire,
            Besoin = 0m
        };
        tous.Add(mat);
        bilan.Crees.Add(mat);
        return mat;
    }
}
