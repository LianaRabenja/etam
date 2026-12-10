using ETAM.Domain.Common;

namespace ETAM.Domain.Suivi;

// ---------------------------------------------------------------------------
//  Suivi du plan du projet : pour chaque poste (Ciment, Maçons, Location de
//  pelle...), ce qui était prévu, ce que les prévisions réelles ont déjà pris,
//  et ce qui reste. Le calcul est pur — il ne lit pas la base — pour pouvoir
//  être testé et réutilisé par tous les écrans qui affichent un reste.
// ---------------------------------------------------------------------------

/// <summary>Un poste du plan du projet, tel que lu en base.</summary>
public sealed record PosteSource(
    long Id,
    long PlanId,
    string PlanReference,
    long ChantierId,
    string ChantierNom,
    string Rubrique,
    string Designation,
    string? Unite,
    decimal Quantite,
    decimal PrixUnitaire);

/// <summary>
/// Une ligne qui consomme le plan : prévision réelle validée (EnCours = false), ou
/// demande encore en attente — demande de chantier en brouillon, prévision pas encore
/// validée par l'Administrateur (EnCours = true). Les demandes en attente ne font pas
/// baisser ce qui est « pris », mais elles réduisent ce qui reste à demander.
/// </summary>
public sealed record Imputation(
    long LigneId,
    long PrevisionId,
    string Reference,
    DateTime Date,
    long ChantierId,
    long? PosteId,
    string Rubrique,
    string Designation,
    string? Unite,
    decimal Quantite,
    decimal Montant,
    bool EnCours = false,
    bool EstDemande = false);

public sealed class PosteSuivi
{
    public long Id { get; init; }
    public string Designation { get; init; } = "";
    public string? Unite { get; init; }
    public decimal QuantitePrevue { get; init; }
    public decimal PrixUnitaire { get; init; }
    public decimal Prevu { get; init; }
    public List<Imputation> Imputations { get; } = new();

    public decimal QuantiteConsommee => Imputations.Where(i => !i.EnCours).Sum(i => i.Quantite);
    public decimal QuantiteEnCours => Imputations.Where(i => i.EnCours).Sum(i => i.Quantite);
    public decimal Consomme => Imputations.Where(i => !i.EnCours).Sum(i => i.Montant);
    public decimal Reste => Prevu - Consomme;

    /// <summary>Ce qui reste à demander : prévu − déjà pris − demandé en attente.</summary>
    public decimal QuantiteRestante => QuantitePrevue - QuantiteConsommee - QuantiteEnCours;
    public double Pourcentage => Prevu <= 0 ? (Consomme > 0 ? 100 : 0) : (double)(Consomme / Prevu) * 100d;
}

public sealed class RubriqueSuivi
{
    public string Nom { get; init; } = "";
    public List<PosteSuivi> Postes { get; } = new();

    /// <summary>Lignes de cette rubrique qui ne correspondent à aucun poste du plan.</summary>
    public List<Imputation> HorsPlan { get; } = new();

    /// <summary>Montant réservé à la rubrique entière (enveloppe Imprévus) ; null = somme des lignes.</summary>
    public decimal? Enveloppe { get; set; }

    /// <summary>Somme des lignes chiffrées (comprise dans l'enveloppe quand il y en a une).</summary>
    public decimal PrevuDetail => Postes.Sum(p => p.Prevu);
    public decimal Prevu => Enveloppe ?? PrevuDetail;
    public decimal Consomme => Postes.Sum(p => p.Consomme) + HorsPlan.Where(i => !i.EnCours).Sum(i => i.Montant);
    public decimal Reste => Prevu - Consomme;
    public double Pourcentage => Prevu <= 0 ? (Consomme > 0 ? 100 : 0) : (double)(Consomme / Prevu) * 100d;
}

public sealed class PlanSuivi
{
    public long PlanId { get; init; }
    public string PlanReference { get; init; } = "";
    public long ChantierId { get; init; }
    public string ChantierNom { get; init; } = "";
    public List<RubriqueSuivi> Rubriques { get; } = new();

    public decimal Prevu => Rubriques.Sum(r => r.Prevu);
    public decimal Consomme => Rubriques.Sum(r => r.Consomme);
    public decimal Reste => Prevu - Consomme;
    public double Pourcentage => Prevu <= 0 ? (Consomme > 0 ? 100 : 0) : (double)(Consomme / Prevu) * 100d;
}

public static class CalculSuiviPlan
{
    /// <summary>
    /// Répartit les lignes de prévision réelle sur les postes du plan.
    ///
    /// Une ligne rattachée à un poste consomme ce poste. Une ligne sans poste
    /// consomme sa rubrique, dans le plan le plus récent de son chantier : elle
    /// apparaît « hors plan », mais elle fait bien baisser le reste de la rubrique.
    /// Une ligne d'un chantier qui n'a aucun plan n'est rattachée à rien.
    /// </summary>
    /// <param name="enveloppesImprevus">Par plan : montant réservé à toute la rubrique Imprévus.</param>
    public static List<PlanSuivi> Calculer(IEnumerable<PosteSource> postes, IEnumerable<Imputation> imputations,
        IReadOnlyDictionary<long, decimal>? enveloppesImprevus = null)
    {
        var plans = new List<PlanSuivi>();
        var parPoste = new Dictionary<long, PosteSuivi>();

        foreach (var g in postes.GroupBy(p => p.PlanId))
        {
            var premier = g.First();
            var plan = new PlanSuivi
            {
                PlanId = premier.PlanId,
                PlanReference = premier.PlanReference,
                ChantierId = premier.ChantierId,
                ChantierNom = premier.ChantierNom
            };

            foreach (var gr in g.GroupBy(p => Texte.Normaliser(p.Rubrique)))
            {
                var rub = new RubriqueSuivi { Nom = gr.First().Rubrique.Trim() };
                foreach (var p in gr.OrderBy(x => x.Designation))
                {
                    var ps = new PosteSuivi
                    {
                        Id = p.Id,
                        Designation = p.Designation,
                        Unite = p.Unite,
                        QuantitePrevue = p.Quantite,
                        PrixUnitaire = p.PrixUnitaire,
                        Prevu = p.Quantite * p.PrixUnitaire
                    };
                    rub.Postes.Add(ps);
                    parPoste[p.Id] = ps;
                }
                plan.Rubriques.Add(rub);
            }

            if (enveloppesImprevus is not null && enveloppesImprevus.TryGetValue(plan.PlanId, out var env) && env > 0)
            {
                var imp = plan.Rubriques.FirstOrDefault(r => Texte.Identiques(r.Nom, RubriquesPrevision.Imprevus));
                if (imp is null)
                {
                    imp = new RubriqueSuivi { Nom = RubriquesPrevision.Imprevus };
                    plan.Rubriques.Add(imp);
                }
                imp.Enveloppe = env;
            }
            plans.Add(plan);
        }

        // Le plan le plus récent de chaque chantier reçoit les lignes non rattachées.
        var planCourant = plans
            .GroupBy(p => p.ChantierId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PlanId).First());

        foreach (var i in imputations.OrderBy(x => x.Date).ThenBy(x => x.LigneId))
        {
            if (i.PosteId is long id && parPoste.TryGetValue(id, out var poste))
            {
                poste.Imputations.Add(i);
                continue;
            }

            if (!planCourant.TryGetValue(i.ChantierId, out var plan)) continue;

            var nom = string.IsNullOrWhiteSpace(i.Rubrique) ? RubriquesPrevision.Divers : i.Rubrique.Trim();
            var rub = plan.Rubriques.FirstOrDefault(r => Texte.Identiques(r.Nom, nom));
            if (rub is null)
            {
                rub = new RubriqueSuivi { Nom = nom };
                plan.Rubriques.Add(rub);
            }
            rub.HorsPlan.Add(i);
        }

        foreach (var plan in plans)
        {
            var tries = plan.Rubriques
                .OrderBy(r => RubriquesPrevision.Ordre(r.Nom)).ThenBy(r => r.Nom).ToList();
            plan.Rubriques.Clear();
            plan.Rubriques.AddRange(tries);
        }

        return plans
            .OrderBy(p => p.ChantierNom)
            .ThenByDescending(p => p.PlanId)
            .ToList();
    }
}
