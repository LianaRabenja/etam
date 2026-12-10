using ETAM.Application.DTOs;
using ETAM.Domain.Common;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using ETAM.Domain.Suivi;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Services;

/// <summary>
/// Lit en base le plan du projet et les prévisions réelles qui le consomment,
/// puis confie la répartition à <see cref="CalculSuiviPlan"/>.
///
/// Une prévision réelle « consomme » le plan dès qu'elle est validée par
/// l'Administrateur : c'est le moment où la dépense est acquise. Les brouillons
/// et les prévisions en cours de validation ne font encore rien baisser.
/// Même règle que l'ancien calcul des postes et que le service d'alertes.
/// </summary>
public static class SuiviPlanProjet
{
    /// <summary>
    /// Suivi des plans ACTIFS (validés ou activés), d'un chantier ou de tous.
    /// </summary>
    /// <param name="exclurePrevisionId">
    /// Prévision en cours de modification : ses propres lignes ne doivent pas être
    /// comptées deux fois (une fois en base, une fois dans le formulaire).
    /// </param>
    /// <param name="exclureApproId">Demande de chantier en cours de modification, pour la même raison.</param>
    public static async Task<List<PlanSuivi>> ChargerAsync(
        IUnitOfWork uow, long? chantierId, long? exclurePrevisionId = null, CancellationToken ct = default,
        long? exclureApproId = null)
    {
        var q = uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(l => l.PrevisionGlobale.Statut == StatutPrevisionGlobale.ValideeAdministrateur
                     || l.PrevisionGlobale.Statut == StatutPrevisionGlobale.MiseEnBanque);
        if (chantierId is > 0) q = q.Where(l => l.PrevisionGlobale.ChantierId == chantierId);

        var postes = await LirePostesAsync(q, ct);
        var imputations = await LireImputationsAsync(uow, postes, exclurePrevisionId, exclureApproId, ct);
        return CalculSuiviPlan.Calculer(postes, imputations, await LireEnveloppesAsync(uow, postes, ct));
    }

    /// <summary>
    /// Suivi d'UN plan, quel que soit son statut (écran de détail du plan).
    /// Un plan qui n'est pas encore actif ne reçoit pas les lignes hors plan de
    /// son chantier : elles appartiennent au plan en vigueur, pas à un brouillon.
    /// </summary>
    public static async Task<PlanSuivi?> ChargerPlanAsync(IUnitOfWork uow, long planId, CancellationToken ct = default)
    {
        var q = uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(l => l.PrevisionGlobaleId == planId);

        var postes = await LirePostesAsync(q, ct);
        if (postes.Count == 0) return null;

        var statut = await uow.PrevisionsGlobales.Query().AsNoTracking()
            .Where(p => p.Id == planId).Select(p => p.Statut).FirstAsync(ct);
        var actif = statut is StatutPrevisionGlobale.ValideeAdministrateur or StatutPrevisionGlobale.MiseEnBanque;

        var imputations = await LireImputationsAsync(uow, postes, null, null, ct);
        if (!actif)
        {
            var ids = postes.Select(p => p.Id).ToHashSet();
            imputations = imputations.Where(i => i.PosteId is long id && ids.Contains(id)).ToList();
        }

        return CalculSuiviPlan.Calculer(postes, imputations, await LireEnveloppesAsync(uow, postes, ct)).FirstOrDefault();
    }

    /// <summary>Enveloppe Imprévus de chaque plan lu (seulement celles renseignées).</summary>
    private static async Task<Dictionary<long, decimal>> LireEnveloppesAsync(IUnitOfWork uow,
        IEnumerable<PosteSource> postes, CancellationToken ct)
    {
        var ids = postes.Select(p => p.PlanId).Distinct().ToList();
        if (ids.Count == 0) return new();
        return await uow.PrevisionsGlobales.Query().AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.EnveloppeImprevus > 0)
            .ToDictionaryAsync(p => p.Id, p => p.EnveloppeImprevus, ct);
    }

    /// <summary>Postes à plat, pour la saisie d'une prévision réelle.</summary>
    public static List<PosteGlobalDto> Postes(IEnumerable<PlanSuivi> plans) =>
        plans.SelectMany(plan => plan.Rubriques.SelectMany(r => r.Postes.Select(p => new PosteGlobalDto
        {
            Id = p.Id,
            ChantierId = plan.ChantierId,
            Rubrique = r.Nom,
            Designation = p.Designation,
            Unite = p.Unite,
            PrixUnitaire = p.PrixUnitaire,
            QuantitePrevue = p.QuantitePrevue,
            QuantitePrise = p.QuantiteConsommee,
            QuantiteEnCours = p.QuantiteEnCours,
            Enveloppe = p.Prevu,
            Consomme = p.Consomme
        })))
        .OrderBy(p => RubriquesPrevision.Ordre(p.Rubrique)).ThenBy(p => p.Designation)
        .ToList();

    /// <summary>
    /// Reste par rubrique et par chantier. Si un chantier a plusieurs plans actifs,
    /// leurs rubriques de même nom s'additionnent.
    /// </summary>
    public static List<RubriqueResteDto> Rubriques(IEnumerable<PlanSuivi> plans) =>
        plans.SelectMany(plan => plan.Rubriques.Select(r => new { plan.ChantierId, r }))
            .GroupBy(x => new { x.ChantierId, Cle = Texte.Normaliser(x.r.Nom) })
            .Select(g => new RubriqueResteDto
            {
                ChantierId = g.Key.ChantierId,
                Rubrique = g.First().r.Nom,
                Prevu = g.Sum(x => x.r.Prevu),
                Consomme = g.Sum(x => x.r.Consomme)
            })
            .OrderBy(x => RubriquesPrevision.Ordre(x.Rubrique)).ThenBy(x => x.Rubrique)
            .ToList();

    /// <summary>
    /// Rattache chaque ligne saisie à son article du plan du projet, côté serveur.
    ///
    /// L'écran le fait déjà en direct, mais on ne s'y fie pas : un poste d'un autre
    /// chantier envoyé par un formulaire trafiqué est retiré, et une ligne arrivée
    /// sans poste est reconnue par sa rubrique et sa désignation. Sans rattachement,
    /// la ligne compte quand même dans le reste de sa rubrique, mais pas dans celui
    /// de l'article.
    /// </summary>
    public static async Task RattacherAsync(
        IUnitOfWork uow, long chantierId, IEnumerable<ILigneSaisie>? lignes, CancellationToken ct = default)
    {
        if (lignes is null) return;

        var postes = await uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(l => l.PrevisionGlobale.ChantierId == chantierId
                     && (l.PrevisionGlobale.Statut == StatutPrevisionGlobale.ValideeAdministrateur
                      || l.PrevisionGlobale.Statut == StatutPrevisionGlobale.MiseEnBanque))
            .OrderByDescending(l => l.PrevisionGlobaleId)
            .Select(l => new { l.Id, l.Rubrique, l.Designation })
            .ToListAsync(ct);

        foreach (var l in lignes)
        {
            if (l.PrevisionGlobaleLigneId is long id && postes.All(p => p.Id != id))
                l.PrevisionGlobaleLigneId = null;

            if (l.PrevisionGlobaleLigneId is null)
            {
                var poste = postes.FirstOrDefault(p => Texte.Identiques(p.Rubrique, l.Categorie)
                                                    && Texte.Identiques(p.Designation, l.Designation))
                         ?? postes.FirstOrDefault(p => Texte.Identiques(p.Designation, l.Designation));
                l.PrevisionGlobaleLigneId = poste?.Id;
            }

            l.Categorie = (l.Categorie ?? "").Trim();
            l.Designation = (l.Designation ?? "").Trim();
            l.Unite = string.IsNullOrWhiteSpace(l.Unite) ? null : l.Unite.Trim();
        }
    }

    private static Task<List<PosteSource>> LirePostesAsync(
        IQueryable<ETAM.Domain.Entities.PrevisionGlobaleLigne> q, CancellationToken ct) =>
        q.Select(l => new PosteSource(
                l.Id,
                l.PrevisionGlobaleId,
                l.PrevisionGlobale.Reference,
                l.PrevisionGlobale.ChantierId,
                l.PrevisionGlobale.Chantier.Nom,
                l.Rubrique,
                l.Designation,
                l.Unite,
                l.Quantite,
                l.PrixUnitaire))
            .ToListAsync(ct);

    /// <summary>
    /// Lignes qui consomment le plan.
    ///   - prévisions validées par l'Administrateur (et au-delà) : PRIS ;
    ///   - prévisions en brouillon, soumises ou validées par le Correspondant : EN COURS ;
    ///   - demandes de chantier en brouillon (pas encore converties) : EN COURS.
    /// Une demande validée est devenue une prévision : on ne la compte qu'une fois,
    /// par sa prévision. Les prévisions refusées et les demandes annulées ne comptent pas.
    /// </summary>
    private static async Task<List<Imputation>> LireImputationsAsync(
        IUnitOfWork uow, List<PosteSource> postes, long? exclurePrevisionId, long? exclureApproId, CancellationToken ct)
    {
        if (postes.Count == 0) return new List<Imputation>();

        var chantiers = postes.Select(p => p.ChantierId).Distinct().ToList();

        var q = uow.PrevisionLignes.Query().AsNoTracking()
            .Where(l => chantiers.Contains(l.PrevisionJournaliere.ChantierId)
                     && l.PrevisionJournaliere.Statut != StatutPrevision.Refusee);
        if (exclurePrevisionId is > 0)
            q = q.Where(l => l.PrevisionJournaliereId != exclurePrevisionId);

        var resultat = await q.Select(l => new Imputation(
                l.Id,
                l.PrevisionJournaliereId,
                l.PrevisionJournaliere.Reference,
                l.PrevisionJournaliere.DatePrevision,
                l.PrevisionJournaliere.ChantierId,
                l.PrevisionGlobaleLigneId,
                l.Categorie,
                l.Designation,
                l.Unite,
                l.Quantite,
                l.Quantite * l.PrixUnitaireEstime,
                l.PrevisionJournaliere.Statut == StatutPrevision.Brouillon
                    || l.PrevisionJournaliere.Statut == StatutPrevision.Soumise
                    || l.PrevisionJournaliere.Statut == StatutPrevision.ValideeResponsableFinancier,
                false))
            .ToListAsync(ct);

        var qa = uow.ApprovisionnementLignes.Query().AsNoTracking()
            .Where(l => chantiers.Contains(l.Approvisionnement.ChantierId)
                     && l.Approvisionnement.Statut == StatutApprovisionnement.Brouillon);
        if (exclureApproId is > 0)
            qa = qa.Where(l => l.ApprovisionnementId != exclureApproId);

        resultat.AddRange(await qa.Select(l => new Imputation(
                -l.Id,
                l.ApprovisionnementId,
                l.Approvisionnement.Reference,
                l.Approvisionnement.DateAppro,
                l.Approvisionnement.ChantierId,
                l.PrevisionGlobaleLigneId,
                l.Categorie,
                l.Designation,
                l.Unite,
                l.Quantite,
                l.Quantite * l.PrixUnitaireEstime,
                true,
                true))
            .ToListAsync(ct));

        return resultat;
    }
}
