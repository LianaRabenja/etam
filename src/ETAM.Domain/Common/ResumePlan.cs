using ETAM.Domain.Entities;

namespace ETAM.Domain.Common;

/// <summary>
/// Résumé lisible d'une modification du plan du projet : ce qui a été ajouté,
/// retiré ou changé, ligne par ligne (« Bonbonne : quantité 2 → 3 u »).
///
/// Les phrases qui donnent un montant commencent par <see cref="MarqueMontant"/> :
/// l'écran les cache à ceux qui ne voient pas les montants.
/// </summary>
public static class ResumePlan
{
    public const string MarqueMontant = "$ ";

    public sealed record LigneVue(long Id, string Rubrique, string Designation, string? Unite,
        decimal Quantite, decimal PrixUnitaire, bool Stocke);

    public static LigneVue Vue(PrevisionGlobaleLigne l) =>
        new(l.Id, l.Rubrique, l.Designation, l.Unite, l.Quantite, l.PrixUnitaire, l.Stocke);

    private static string Q(decimal q) => q.ToString("#,0.###");
    private static string M(decimal m) => m.ToString("#,0") + " Ar";

    /// <summary>
    /// Compare le plan avant et après. <paramref name="apres"/> : Id 0 pour une ligne ajoutée.
    /// </summary>
    public static List<string> Comparer(IReadOnlyList<LigneVue> avant, IReadOnlyList<LigneVue> apres)
    {
        var res = new List<string>();
        var idsApres = apres.Where(l => l.Id > 0).Select(l => l.Id).ToHashSet();

        foreach (var a in apres.Where(l => l.Id <= 0 || avant.All(x => x.Id != l.Id)))
        {
            res.Add($"Ajouté : {a.Designation} ({a.Rubrique}) — {Q(a.Quantite)} {a.Unite}".TrimEnd());
            if (a.PrixUnitaire > 0)
                res.Add($"{MarqueMontant}{a.Designation} : prix unitaire {M(a.PrixUnitaire)}");
        }

        foreach (var r in avant.Where(l => !idsApres.Contains(l.Id)))
            res.Add($"Retiré : {r.Designation} ({r.Rubrique})");

        foreach (var n in apres.Where(l => l.Id > 0))
        {
            var o = avant.FirstOrDefault(x => x.Id == n.Id);
            if (o is null) continue;

            var nom = n.Designation;
            var changes = new List<string>();
            if (!Texte.Identiques(o.Designation, n.Designation))
                changes.Add($"renommé (avant : {o.Designation})");
            if (!Texte.Identiques(o.Rubrique, n.Rubrique))
                changes.Add($"rubrique {o.Rubrique} → {n.Rubrique}");
            if (o.Quantite != n.Quantite)
                changes.Add($"quantité {Q(o.Quantite)} → {Q(n.Quantite)} {n.Unite}".TrimEnd());
            else if (!Texte.Identiques(o.Unite ?? "", n.Unite ?? ""))
                changes.Add($"unité {o.Unite ?? "—"} → {n.Unite ?? "—"}");
            if (o.Stocke != n.Stocke)
                changes.Add(n.Stocke ? "géré en stock" : "n'est plus géré en stock");

            if (changes.Count > 0)
                res.Add($"{nom} : {string.Join(" ; ", changes)}");
            if (o.PrixUnitaire != n.PrixUnitaire)
                res.Add($"{MarqueMontant}{nom} : prix unitaire {M(o.PrixUnitaire)} → {M(n.PrixUnitaire)}");
        }

        return res;
    }
}
