using ETAM.Application.DTOs;
using ETAM.Domain.Common;
using ETAM.Domain.Entities;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using ETAM.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Controllers;

// Le plan du projet répartit le budget issu de « marché − bénéfice » : il reste
// entre les mains de la direction et de la finance.
[Authorize(Roles = "Administrateur,Correspondant")]
public class PrevisionGlobaleController : Controller
{
    private readonly IUnitOfWork _uow;

    public PrevisionGlobaleController(IUnitOfWork uow) => _uow = uow;

    private async Task ChargerChantiersAsync(CancellationToken ct)
    {
        ViewBag.Chantiers = await _uow.Chantiers.Query().AsNoTracking()
            .OrderBy(c => c.Nom).ToListAsync(ct);

        // Liste fixe, la même que pour la prévision réelle : c'est ce qui permet de
        // suivre le reste rubrique par rubrique.
        ViewBag.Rubriques = RubriquesPrevision.Toutes.ToList();
    }


    /// <summary>
    /// Filtre par chantier des écrans de pilotage. Cet écran est réservé à la direction
    /// et à la finance : pas de verrouillage, seulement un choix — ou la vue d'ensemble.
    /// </summary>
    private async Task<long?> PreparerFiltreChantierAsync(long? chantierId, CancellationToken ct)
    {
        ViewBag.ChantierVerrouille = false;
        ViewBag.Chantiers = await _uow.Chantiers.Query().AsNoTracking()
            .OrderBy(c => c.Nom).ToListAsync(ct);
        ViewBag.ChantierFiltre = chantierId;
        ViewBag.ChantierNom = chantierId is > 0
            ? (await _uow.Chantiers.GetByIdAsync(chantierId.Value, ct))?.Nom
            : null;
        return chantierId is > 0 ? chantierId : null;
    }

    public async Task<IActionResult> Index(long? chantierId, CancellationToken ct)
    {
        var filtre = await PreparerFiltreChantierAsync(chantierId, ct);

        var q = _uow.PrevisionsGlobales.Query().AsNoTracking()
            .Include(p => p.Chantier).Include(p => p.Lignes).AsQueryable();
        if (filtre is > 0) q = q.Where(p => p.ChantierId == filtre);

        var previsions = await q.OrderByDescending(p => p.DateCreation)
            .Take(filtre is > 0 ? 300 : 500).ToListAsync(ct);
        // Résumé des dernières mises à jour des plans affichés.
        ViewBag.MisesAJour = await JournalPlan.ListerAsync(_uow, previsions.Select(p => p.Id), 6, ct);
        return View(previsions);
    }

    public async Task<IActionResult> Details(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query().AsNoTracking()
            .Include(p => p.Chantier).Include(p => p.Lignes)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();
        ViewBag.MisesAJour = await JournalPlan.ListerAsync(_uow, new[] { prev.Id }, 50, ct);
        return View(prev);
    }

    /// <summary>Export PDF / Excel d'une prévision globale (lignes groupées par rubrique).</summary>
    public async Task<IActionResult> Export(long id, string format, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query().AsNoTracking()
            .Include(p => p.Chantier).Include(p => p.Lignes)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();

        // Même présentation que la fiche : un bloc par rubrique avec son sous-total.
        var lignes = prev.Lignes.OrderBy(l => l.Id).ToList();
        // Enveloppe Imprévus sans aucune ligne d'imprévu : une ligne pour la montrer.
        if (prev.EnveloppeImprevus > 0 && !lignes.Any(l => Texte.Identiques(l.Rubrique, RubriquesPrevision.Imprevus)))
            lignes.Add(new PrevisionGlobaleLigne
            {
                Rubrique = RubriquesPrevision.Imprevus, Designation = "Enveloppe imprévus", Unite = "fft",
                Quantite = 1, PrixUnitaire = prev.EnveloppeImprevus
            });
        var cols = new List<ColonneExport<PrevisionGlobaleLigne>>
        {
            new("Désignation",   l => l.Designation),
            new("Unité",         l => l.Unite ?? ""),
            new("Quantité",      l => l.Quantite.ToString("#,0.###"), true),
            new("Prix unitaire", l => l.PrixUnitaire.ToString("N0"), true),
            new("Total",         l => (l.Quantite * l.PrixUnitaire).ToString("N0"), true)
        };

        // Une colonne « Remise » seulement quand une ligne en a une : prix avant remise − %.
        if (lignes.Any(l => l.RemisePourcent > 0))
            cols.Insert(4, new ColonneExport<PrevisionGlobaleLigne>("Remise", l => l.RemisePourcent > 0
                ? $"{(l.PrixAvantRemise ?? l.PrixUnitaire):#,0.##} − {Remise.Libelle(l.RemisePourcent)}" : "", true));

        var budget = prev.Chantier?.BudgetProjet ?? 0m;
        var titre = $"Prévision globale {prev.Reference}";
        var sousTitre = $"{prev.Chantier?.Nom} · {prev.DateCreation:dd/MM/yyyy} · Statut : {prev.Statut}";
        // Le budget du projet n'apparaît que dans l'export de l'Administrateur.
        var pied = budget > 0 && User.IsInRole("Administrateur")
            ? $"Budget projet (marché − bénéfice) : {budget:N0} Ar · Écart : {budget - prev.Total:N0} Ar"
            : null;

        // Enveloppe Imprévus : sous-total de la rubrique, le détail y est compris.
        Func<string, decimal?>? enveloppe = prev.EnveloppeImprevus > 0
            ? rub => Texte.Identiques(rub, RubriquesPrevision.Imprevus) ? prev.EnveloppeImprevus : null
            : null;

        var nom = $"PrevisionGlobale_{prev.Reference}".Replace(' ', '_');
        if (format == "excel")
            return File(ExportService.ExcelParRubrique("Plan du projet", titre, sousTitre, lignes,
                    l => l.Rubrique, l => l.Quantite * l.PrixUnitaire, cols, "Total général du projet",
                    piedDePage: pied, sousTotalImpose: enveloppe),
                ExportService.MimeExcel, ExportService.NomFichier(nom, "xlsx"));

        return File(ExportService.PdfParRubrique(titre, sousTitre, lignes,
                l => l.Rubrique, l => l.Quantite * l.PrixUnitaire, cols, "Total général du projet",
                piedDePage: pied, sousTotalImpose: enveloppe),
            ExportService.MimePdf, ExportService.NomFichier(nom, "pdf"));
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpGet]
    public async Task<IActionResult> Create(long? chantierId, CancellationToken ct)
    {
        await ChargerChantiersAsync(ct);
        return View(new PrevisionGlobaleCreateDto { ChantierId = chantierId ?? 0 });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(PrevisionGlobaleCreateDto dto, CancellationToken ct)
    {
        if (dto.Lignes is null || dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne.");

        if (!ModelState.IsValid)
        {
            await ChargerChantiersAsync(ct);
            return View(dto);
        }

        var chantier = await _uow.Chantiers.GetByIdAsync(dto.ChantierId, ct);
        if (chantier is null) { TempData["Error"] = "Chantier introuvable."; return RedirectToAction(nameof(Index)); }

        var prev = new PrevisionGlobale
        {
            ChantierId = dto.ChantierId,
            DateCreation = dto.DateCreation,
            Reference = $"PGLOB-{chantier.Code}-{dto.DateCreation:yyyyMMdd}-{DateTime.UtcNow.Ticks % 10000:D4}",
            Statut = StatutPrevisionGlobale.Brouillon,
            Observation = dto.Observation,
            EnveloppeImprevus = Math.Max(0, dto.EnveloppeImprevus),
            Lignes = dto.Lignes.Select(l => new PrevisionGlobaleLigne
            {
                Rubrique = l.Rubrique,
                Designation = l.Designation,
                Unite = l.Unite,
                Quantite = l.Quantite,
                PrixUnitaire = Remise.Net(l.PrixUnitaire, l.RemisePourcent),
                RemisePourcent = Remise.Borner(l.RemisePourcent),
                PrixAvantRemise = Remise.Avant(l.PrixUnitaire, l.RemisePourcent),
                Observation = l.Observation,
                Stocke = l.Stocke
            }).ToList()
        };
        await _uow.PrevisionsGlobales.AddAsync(prev, ct);
        await _uow.SaveChangesAsync(ct);
        await JournalPlan.NoterAsync(_uow, User, prev, $"Plan créé : {prev.Lignes.Count} ligne(s)",
            prev.Lignes.GroupBy(l => l.Rubrique).Select(g => $"{g.Key} : {g.Count()} ligne(s)"), ct);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Prévision globale enregistrée (brouillon).";
        return RedirectToAction(nameof(Details), new { id = prev.Id });
    }

    /// <summary>
    /// Qui peut modifier ce plan. Brouillon ou refusé : la direction et la finance.
    /// Validé ou activé : l'Administrateur seul, car les prévisions réelles s'y imputent
    /// déjà. Chaque changement est tracé ligne par ligne dans le journal d'audit.
    /// </summary>
    private bool PeutModifier(PrevisionGlobale prev) =>
        prev.EstModifiable
        || (User.IsInRole("Administrateur")
            && (prev.Statut == StatutPrevisionGlobale.ValideeAdministrateur
                || prev.Statut == StatutPrevisionGlobale.MiseEnBanque));

    private static bool EstValide(PrevisionGlobale prev) =>
        prev.Statut == StatutPrevisionGlobale.ValideeAdministrateur
        || prev.Statut == StatutPrevisionGlobale.MiseEnBanque;

    /// <summary>Ce que les prévisions ont déjà pris sur chaque ligne du plan.</summary>
    private async Task ChargerPrisAsync(long id, CancellationToken ct)
    {
        var suivi = await SuiviPlanProjet.ChargerPlanAsync(_uow, id, ct);
        ViewBag.PrisParLigne = suivi?.Rubriques.SelectMany(r => r.Postes).ToDictionary(p => p.Id)
                               ?? new Dictionary<long, ETAM.Domain.Suivi.PosteSuivi>();
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpGet]
    public async Task<IActionResult> Edit(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query().AsNoTracking()
            .Include(p => p.Lignes).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();
        if (!PeutModifier(prev))
        {
            TempData["Error"] = EstValide(prev)
                ? "Ce plan est validé : seul l'Administrateur peut le modifier."
                : "Ce plan est en cours de validation : refusez-le pour le modifier.";
            return RedirectToAction(nameof(Details), new { id });
        }

        await ChargerChantiersAsync(ct);
        await ChargerPrisAsync(id, ct);
        ViewBag.PrevId = id;
        ViewBag.PlanValide = EstValide(prev);
        var dto = new PrevisionGlobaleCreateDto
        {
            ChantierId = prev.ChantierId,
            DateCreation = prev.DateCreation,
            Observation = prev.Observation,
            EnveloppeImprevus = prev.EnveloppeImprevus,
            Lignes = prev.Lignes
                .OrderBy(l => RubriquesPrevision.Ordre(l.Rubrique)).ThenBy(l => l.Id)
                .Select(l => new PrevisionGlobaleLigneCreateDto
                {
                    Id = l.Id,
                    Rubrique = l.Rubrique, Designation = l.Designation, Unite = l.Unite,
                    Quantite = l.Quantite, PrixUnitaire = l.PrixAvantRemise ?? l.PrixUnitaire,
                    RemisePourcent = l.RemisePourcent, Observation = l.Observation,
                    Stocke = l.Stocke
                }).ToList()
        };
        return View("Create", dto);
    }

    /// <summary>
    /// Enregistre les modifications ligne par ligne : une ligne gardée est mise à jour
    /// (même identifiant), une nouvelle est ajoutée, une retirée est supprimée — sauf
    /// si des prévisions l'ont déjà utilisée.
    ///
    /// L'ancienne méthode supprimait toutes les lignes pour les recréer : sur un plan
    /// validé, les prévisions réelles auraient perdu leur article et le suivi du reste
    /// serait reparti de zéro.
    /// </summary>
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, PrevisionGlobaleCreateDto dto, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query()
            .Include(p => p.Lignes).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();
        if (!PeutModifier(prev))
        {
            TempData["Error"] = "Ce plan n'est plus modifiable.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var valide = EstValide(prev);
        // Le chantier d'un plan validé ne change pas : les prévisions y sont rattachées.
        if (valide) dto.ChantierId = prev.ChantierId;

        dto.Lignes ??= new();
        if (dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne.");

        // Lignes retirées du formulaire : interdites si elles ont déjà servi.
        var gardees = dto.Lignes.Where(l => l.Id is > 0).Select(l => l.Id!.Value).ToHashSet();
        var retirees = prev.Lignes.Where(l => !gardees.Contains(l.Id)).ToList();
        if (retirees.Count > 0)
        {
            var ids = retirees.Select(l => l.Id).ToList();
            var utilisees = await _uow.PrevisionLignes.Query().AsNoTracking()
                .Where(pl => pl.PrevisionGlobaleLigneId != null && ids.Contains(pl.PrevisionGlobaleLigneId.Value))
                .Select(pl => pl.PrevisionGlobaleLigneId!.Value)
                .Concat(_uow.ApprovisionnementLignes.Query().AsNoTracking()
                    .Where(al => al.PrevisionGlobaleLigneId != null && ids.Contains(al.PrevisionGlobaleLigneId.Value))
                    .Select(al => al.PrevisionGlobaleLigneId!.Value))
                .Distinct().ToListAsync(ct);

            foreach (var l in retirees.Where(l => utilisees.Contains(l.Id)))
                ModelState.AddModelError(string.Empty,
                    $"« {l.Designation} » a déjà servi à des prévisions ou des demandes : elle ne peut pas être supprimée. "
                    + "Modifiez sa quantité ou son prix à la place.");
        }

        if (!ModelState.IsValid)
        {
            await ChargerChantiersAsync(ct);
            await ChargerPrisAsync(id, ct);
            ViewBag.PrevId = id;
            ViewBag.PlanValide = valide;
            return View("Create", dto);
        }

        // Pour le résumé de la mise à jour : le plan avant et après.
        var avant = prev.Lignes.Select(ResumePlan.Vue).ToList();
        var apres = dto.Lignes.Select(d => new ResumePlan.LigneVue(d.Id ?? 0, d.Rubrique, d.Designation, d.Unite,
            d.Quantite, Remise.Net(d.PrixUnitaire, d.RemisePourcent), d.Stocke)).ToList();
        var resume = ResumePlan.Comparer(avant, apres);
        if (!string.Equals(prev.Observation ?? "", dto.Observation ?? "", StringComparison.Ordinal))
            resume.Add("Observation modifiée");
        dto.EnveloppeImprevus = Math.Max(0, dto.EnveloppeImprevus);
        if (prev.EnveloppeImprevus != dto.EnveloppeImprevus)
            resume.Add($"{ResumePlan.MarqueMontant}Enveloppe Imprévus : {prev.EnveloppeImprevus:#,0} Ar → {dto.EnveloppeImprevus:#,0} Ar");

        prev.ChantierId = dto.ChantierId;
        prev.EnveloppeImprevus = dto.EnveloppeImprevus;
        prev.DateCreation = dto.DateCreation;
        prev.Observation = dto.Observation;

        foreach (var l in retirees)
            _uow.PrevisionsGlobalesLignes.Remove(l);

        foreach (var d in dto.Lignes)
        {
            var existante = d.Id is > 0 ? prev.Lignes.FirstOrDefault(l => l.Id == d.Id) : null;
            if (existante is null)
            {
                prev.Lignes.Add(new PrevisionGlobaleLigne
                {
                    Rubrique = d.Rubrique, Designation = d.Designation, Unite = d.Unite,
                    Quantite = d.Quantite, PrixUnitaire = Remise.Net(d.PrixUnitaire, d.RemisePourcent),
                    RemisePourcent = Remise.Borner(d.RemisePourcent),
                    PrixAvantRemise = Remise.Avant(d.PrixUnitaire, d.RemisePourcent),
                    Observation = d.Observation,
                    Stocke = d.Stocke
                });
                continue;
            }

            existante.Rubrique = d.Rubrique;
            existante.Designation = d.Designation;
            existante.Unite = d.Unite;
            existante.Quantite = d.Quantite;
            existante.PrixUnitaire = Remise.Net(d.PrixUnitaire, d.RemisePourcent);
            existante.RemisePourcent = Remise.Borner(d.RemisePourcent);
            existante.PrixAvantRemise = Remise.Avant(d.PrixUnitaire, d.RemisePourcent);
            existante.Observation = d.Observation;
            existante.Stocke = d.Stocke;
        }

        await _uow.SaveChangesAsync(ct);

        // Plan en vigueur modifié : les nouveaux matériaux rejoignent le stock.
        StockDepuisPlan.Bilan? stock = null;
        if (valide)
        {
            stock = await StockPlan.SynchroniserAsync(_uow, prev.ChantierId, ct);
            await _uow.SaveChangesAsync(ct);
            if (StockPlan.Resume(stock) is { } rsStock) resume.Add(rsStock);
        }

        if (resume.Count > 0)
        {
            await JournalPlan.NoterAsync(_uow, User, prev,
                $"Plan modifié : {resume.Count} changement(s)", resume, ct);
            await _uow.SaveChangesAsync(ct);
        }

        // Prévenir si une ligne est maintenant sous ce qui a déjà été pris.
        var suivi = await SuiviPlanProjet.ChargerPlanAsync(_uow, id, ct);
        var negatifs = suivi?.Rubriques.SelectMany(r => r.Postes)
            .Where(p => p.QuantitePrevue > 0 && p.QuantiteConsommee > p.QuantitePrevue).ToList() ?? new();
        TempData["Success"] = valide
            ? "Plan du projet modifié. Le changement est enregistré dans le journal d'audit."
            : "Prévision globale modifiée.";
        if (stock is not null && StockPlan.Resume(stock) is { } rs) TempData["Success"] += " " + rs;
        if (negatifs.Count > 0)
            TempData["Error"] = "Attention : " + string.Join(", ", negatifs.Select(p =>
                $"« {p.Designation} » est maintenant sous ce qui a déjà été pris "
                + $"({p.QuantiteConsommee:#,0.###} {p.Unite} pris pour {p.QuantitePrevue:#,0.###} {p.Unite} prévus)"));
        if (stock is not null && StockPlan.ResumeIgnores(stock) is { } ig)
            TempData["Error"] = TempData["Error"] is string e && e.Length > 0 ? e + " " + ig : ig;
        return RedirectToAction(nameof(Details), new { id });
    }

    // --- Workflow : Chef soumet -> RF valide -> Admin valide -> Admin met en banque ---

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Soumettre(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevisionGlobale.Brouillon && prev.Statut != StatutPrevisionGlobale.Refusee)
        {
            TempData["Error"] = "Seule une prévision en brouillon ou refusée peut être soumise.";
            return RedirectToAction(nameof(Details), new { id });
        }
        prev.Statut = StatutPrevisionGlobale.Soumise;
        prev.SoumisePar = User.Identity?.Name;
        prev.DateSoumission = DateTime.UtcNow;
        prev.MotifRefus = null;
        _uow.PrevisionsGlobales.Update(prev);
        await JournalPlan.NoterAsync(_uow, User, prev, "Soumis pour validation", null, ct);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Prévision globale soumise pour validation.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ValiderRf(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevisionGlobale.Soumise)
        {
            TempData["Error"] = "Cette prévision n'est pas en attente de validation RF.";
            return RedirectToAction(nameof(Details), new { id });
        }
        prev.Statut = StatutPrevisionGlobale.ValideeResponsableFinancier;
        prev.ValideeParRfId = User.Identity?.Name;
        prev.DateValidationRf = DateTime.UtcNow;
        _uow.PrevisionsGlobales.Update(prev);
        await JournalPlan.NoterAsync(_uow, User, prev, "Validé par le Responsable financier — en attente de l'Administrateur", null, ct);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Prévision validée par le Responsable Financier. En attente de l'Administrateur.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ValiderAdmin(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevisionGlobale.ValideeResponsableFinancier)
        {
            TempData["Error"] = "Cette prévision doit d'abord être validée par le Responsable Financier.";
            return RedirectToAction(nameof(Details), new { id });
        }
        prev.Statut = StatutPrevisionGlobale.ValideeAdministrateur;
        prev.ValideeParAdminId = User.Identity?.Name;
        prev.DateValidationAdmin = DateTime.UtcNow;
        _uow.PrevisionsGlobales.Update(prev);
        await _uow.SaveChangesAsync(ct);

        // Le plan est en vigueur : ses matériaux (rubrique Approvisionnement) entrent
        // dans le stock du chantier, sous le même nom, pour que les prévisions les retrouvent.
        var stock = await StockPlan.SynchroniserAsync(_uow, prev.ChantierId, ct);
        await JournalPlan.NoterAsync(_uow, User, prev, "Validé par l'Administrateur — plan en vigueur",
            new[] { StockPlan.Resume(stock) ?? "", StockPlan.ResumeIgnores(stock) ?? "" }, ct);
        await _uow.SaveChangesAsync(ct);

        TempData["Success"] = "Prévision validée par l'Administrateur. Elle peut être mise en banque."
                              + (StockPlan.Resume(stock) is { } r ? " " + r : "");
        if (StockPlan.ResumeIgnores(stock) is { } ign) TempData["Error"] = ign;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>
    /// Supprime un plan du projet. Le Correspondant supprime ses brouillons et les plans
    /// refusés ; l'Administrateur, tout plan. Refusé dès qu'un article du plan a servi
    /// à une prévision réelle ou à une demande de chantier en cours : on supprimerait
    /// la référence de dépenses déjà engagées. La suppression est logique (rien n'est
    /// effacé de la base) et inscrite au journal d'audit.
    /// </summary>
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Supprimer(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query()
            .Include(p => p.Lignes).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();

        if (!PeutSupprimer(prev))
        {
            TempData["Error"] = "Seul l'Administrateur peut supprimer un plan soumis ou validé.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var ids = prev.Lignes.Select(l => l.Id).ToList();
        var nbPrevisions = await _uow.PrevisionLignes.Query().AsNoTracking()
            .Where(pl => pl.PrevisionGlobaleLigneId != null && ids.Contains(pl.PrevisionGlobaleLigneId.Value)
                         && pl.PrevisionJournaliere.Statut != StatutPrevision.Refusee)
            .Select(pl => pl.PrevisionJournaliereId).Distinct().CountAsync(ct);
        var nbDemandes = await _uow.ApprovisionnementLignes.Query().AsNoTracking()
            .Where(al => al.PrevisionGlobaleLigneId != null && ids.Contains(al.PrevisionGlobaleLigneId.Value)
                         && al.Approvisionnement.Statut == StatutApprovisionnement.Brouillon)
            .Select(al => al.ApprovisionnementId).Distinct().CountAsync(ct);
        var nbPeriodes = await _uow.PrevisionsMensuelles.Query().AsNoTracking()
            .CountAsync(m => m.PrevisionGlobaleId == id, ct);

        if (nbPrevisions > 0 || nbDemandes > 0 || nbPeriodes > 0)
        {
            var motifs = new List<string>();
            if (nbPrevisions > 0) motifs.Add($"{nbPrevisions} prévision(s) réelle(s)");
            if (nbDemandes > 0) motifs.Add($"{nbDemandes} demande(s) de chantier en attente");
            if (nbPeriodes > 0) motifs.Add($"{nbPeriodes} période(s)");
            TempData["Error"] = "Ce plan ne peut pas être supprimé : il sert déjà à " + string.Join(", ", motifs)
                                + ". Supprimez-les ou refusez-les d'abord, ou modifiez le plan à la place.";
            return RedirectToAction(nameof(Details), new { id });
        }

        foreach (var l in prev.Lignes.ToList())
            _uow.PrevisionsGlobalesLignes.Remove(l);
        _uow.PrevisionsGlobales.Remove(prev);
        await _uow.SaveChangesAsync(ct);

        TempData["Success"] = $"Plan du projet {prev.Reference} supprimé. La suppression est enregistrée dans le journal d'audit."
                              + (EstValide(prev) ? " Les articles déjà créés dans le stock sont conservés." : "");
        return RedirectToAction(nameof(Index));
    }

    private bool PeutSupprimer(PrevisionGlobale prev) =>
        User.IsInRole("Administrateur") || (User.IsInRole("Correspondant") && prev.EstModifiable);

    /// <summary>
    /// Crée dans le stock du chantier les matériaux du plan qui n'y sont pas encore
    /// (plans validés avant cette fonction, ou articles supprimés du stock depuis).
    /// </summary>
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SynchroniserStock(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (!EstValide(prev))
        {
            TempData["Error"] = "Le stock se prépare à partir d'un plan validé par l'Administrateur.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var stock = await StockPlan.SynchroniserAsync(_uow, prev.ChantierId, ct);
        if (StockPlan.Resume(stock) is { } rs)
            await JournalPlan.NoterAsync(_uow, User, prev, "Stock mis à jour depuis le plan", new[] { rs }, ct);
        await _uow.SaveChangesAsync(ct);

        TempData["Success"] = StockPlan.Resume(stock) ?? "Le stock est déjà à jour avec le plan du projet.";
        if (StockPlan.ResumeIgnores(stock) is { } ign) TempData["Error"] = ign;
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Refuser(long id, string motif, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();

        // Même règle qu'à l'écran : le Correspondant ne refuse plus un plan qu'il a validé,
        // et personne ne refuse un plan déjà validé par l'Administrateur.
        var autorise = prev.Statut == StatutPrevisionGlobale.Soumise
                       || (prev.Statut == StatutPrevisionGlobale.ValideeResponsableFinancier && User.IsInRole("Administrateur"));
        if (!autorise)
        {
            TempData["Error"] = prev.Statut == StatutPrevisionGlobale.ValideeResponsableFinancier
                ? "Ce plan attend la décision de l'Administrateur : vous ne pouvez plus le refuser."
                : "Ce plan ne peut plus être refusé à ce stade.";
            return RedirectToAction(nameof(Details), new { id });
        }

        prev.Statut = StatutPrevisionGlobale.Refusee;
        prev.MotifRefus = motif;
        _uow.PrevisionsGlobales.Update(prev);
        await JournalPlan.NoterAsync(_uow, User, prev, "Refusé",
            string.IsNullOrWhiteSpace(motif) ? null : new[] { "Motif : " + motif }, ct);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Prévision globale refusée.";
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>Met le montant total en banque : dépôt sur le compte du chantier.</summary>
    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MettreEnBanque(long id, CancellationToken ct)
    {
        var prev = await _uow.PrevisionsGlobales.Query()
            .Include(p => p.Lignes).Include(p => p.Chantier)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevisionGlobale.ValideeAdministrateur)
        {
            TempData["Error"] = "La prévision doit être validée par l'Administrateur avant la mise en banque.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var compte = (await _uow.ComptesBancaires.ListAsync(
            c => c.ChantierId == prev.ChantierId && c.Type == TypeCompteBancaire.Chantier, ct)).FirstOrDefault();
        if (compte is null)
        {
            TempData["Error"] = "Aucun compte bancaire rattaché à ce chantier. Créez-le d'abord.";
            return RedirectToAction(nameof(Details), new { id });
        }

        // L'argent du marché est déjà en banque (déposé à la création du chantier) :
        // on ne redépose pas, on vérifie simplement que le solde couvre la prévision,
        // puis on active la prévision globale (elle devient le budget de référence).
        var total = prev.Total;
        if (compte.Solde < total)
        {
            TempData["Error"] = $"Solde bancaire insuffisant : {compte.Solde:N0} Ar disponibles pour une prévision de {total:N0} Ar.";
            return RedirectToAction(nameof(Details), new { id });
        }

        prev.Statut = StatutPrevisionGlobale.MiseEnBanque;
        prev.DateMiseEnBanque = DateTime.UtcNow;
        _uow.PrevisionsGlobales.Update(prev);
        await JournalPlan.NoterAsync(_uow, User, prev, "Mis en banque — budget de référence activé", null, ct);

        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = $"Prévision globale activée. Budget de référence : {total:N0} Ar, couvert par le compte {compte.Nom} ({compte.Solde:N0} Ar).";
        return RedirectToAction(nameof(Details), new { id });
    }
}
