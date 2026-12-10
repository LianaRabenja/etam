using ETAM.Domain.Common;

using ETAM.Application.DTOs;
using ETAM.Application.Interfaces;
using ETAM.Domain.Entities;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using ETAM.Infrastructure.Identity;
using ETAM.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Controllers;

[Authorize]
public class ApprovisionnementController : Controller
{
    private readonly IUnitOfWork _uow;
    private readonly IPrevisionService _prevision;
    private readonly IReferenceDataCache _referenceData;
    private readonly UserManager<ApplicationUser> _userManager;

    public ApprovisionnementController(
        IUnitOfWork uow,
        IPrevisionService prevision,
        IReferenceDataCache referenceData,
        UserManager<ApplicationUser> userManager)
    {
        _uow = uow;
        _prevision = prevision;
        _referenceData = referenceData;
        _userManager = userManager;
    }

    private async Task<long?> ChantierAffecteAsync()
    {
        if (User.IsInRole("Administrateur") || User.IsInRole("Correspondant"))
            return null;

        var user = await _userManager.GetUserAsync(User);
        return user?.ChantierId;
    }

    private async Task<long?> PreparerFiltreChantierAsync(
        long? chantierId, long? affecte, CancellationToken ct)
    {
        if (affecte is > 0)
        {
            ViewBag.ChantierVerrouille = true;
            ViewBag.ChantierFiltre = affecte;
            ViewBag.ChantierNom =
                (await _uow.Chantiers.GetByIdAsync(affecte.Value, ct))?.Nom;

            return affecte;
        }

        ViewBag.ChantierVerrouille = false;
        ViewBag.Chantiers = await _uow.Chantiers.Query()
            .AsNoTracking()
            .OrderBy(c => c.Nom)
            .ToListAsync(ct);

        ViewBag.ChantierFiltre = chantierId;
        ViewBag.ChantierNom = chantierId is > 0
            ? (await _uow.Chantiers.GetByIdAsync(chantierId.Value, ct))?.Nom
            : null;

        return chantierId is > 0 ? chantierId : null;
    }

    private async Task ChargerChantiersAutorisesAsync(CancellationToken ct)
    {
        var chantiers = await _referenceData.ObtenirChantiersAsync(ct);
        var affecte = await ChantierAffecteAsync();

        ViewBag.Chantiers = affecte is > 0
            ? chantiers.Where(c => c.Id == affecte).ToList()
            : chantiers;
    }

    public async Task<IActionResult> Index(long? chantierId, CancellationToken ct)
    {
        var filtre = await PreparerFiltreChantierAsync(
            chantierId, await ChantierAffecteAsync(), ct);

        var q = _uow.Approvisionnements.Query()
            .AsNoTracking()
            .Include(a => a.Chantier)
            .Include(a => a.Lignes)
            .AsQueryable();

        if (filtre is > 0)
            q = q.Where(a => a.ChantierId == filtre);

        var appros = await q.OrderByDescending(a => a.DateAppro)
            .Take(filtre is > 0 ? 300 : 500)
            .ToListAsync(ct);

        // Ce qui reste à demander sur chaque article du plan, en quantités.
        ViewBag.SuiviPlan = await SuiviPlanProjet.ChargerAsync(_uow, filtre, ct: ct);
        return View(appros);
    }

    public async Task<IActionResult> Details(long id, CancellationToken ct)
    {
        var appro = await _uow.Approvisionnements.Query()
            .AsNoTracking()
            .Include(a => a.Chantier)
            .Include(a => a.Lignes)
            .FirstOrDefaultAsync(a => a.Id == id, ct);

        if (appro is null)
            return NotFound();

        var affecte = await ChantierAffecteAsync();

        if (affecte is > 0 && appro.ChantierId != affecte)
            return Forbid();

        return View(appro);
    }

    public async Task<IActionResult> ExportListe(string format, CancellationToken ct)
    {
        var affecte = await ChantierAffecteAsync();

        var qExport = _uow.Approvisionnements.Query()
            .AsNoTracking()
            .Include(a => a.Chantier)
            .Include(a => a.Lignes)
            .AsQueryable();

        if (affecte is > 0)
            qExport = qExport.Where(a => a.ChantierId == affecte);

        var data = await qExport.OrderByDescending(a => a.DateAppro)
            .Take(500)
            .ToListAsync(ct);

        var cols = new List<ColonneExport<Approvisionnement>>
        {
            new("Référence", a => a.Reference),
            new("Chantier", a => a.Chantier?.Nom ?? ""),
            new("Date", a => a.DateAppro.ToString("dd/MM/yyyy")),
            new("Statut", a => a.Statut.ToString()),
            new("Total (Ar)", a =>
                a.Lignes.Sum(l => l.Quantite * l.PrixUnitaireEstime).ToString("N0"), true)
        };

        var total = data.Sum(a =>
            a.Lignes.Sum(l => l.Quantite * l.PrixUnitaireEstime));
        var ligneTotal = ExportService.Total(cols, "Total (Ar)", total, $"TOTAL ({data.Count} demandes)");

        if (format == "excel")
        {
            return File(
                ExportService.Excel("Approvisionnements", data, cols, ligneTotal),
                ExportService.MimeExcel,
                ExportService.NomFichier("Approvisionnements", "xlsx"));
        }

        return File(
            ExportService.Pdf(
                "Approvisionnements",
                "Demandes d'approvisionnement",
                data,
                cols,
                $"{data.Count} demande(s) · Total : {total:N0} Ar",
                total: ligneTotal),
            ExportService.MimePdf,
            ExportService.NomFichier("Approvisionnements", "pdf"));
    }

    public async Task<IActionResult> ExportDetail(
        long id, string format, CancellationToken ct)
    {
        var a = await _uow.Approvisionnements.Query()
            .AsNoTracking()
            .Include(x => x.Chantier)
            .Include(x => x.Lignes)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (a is null)
            return NotFound();

        // Un chef ne télécharge que les demandes de son chantier.
        var affecte = await ChantierAffecteAsync();
        if (affecte is > 0 && a.ChantierId != affecte)
            return Forbid();

        // Même présentation que la fiche du plan du projet : un bloc par rubrique.
        var cols = new List<ColonneExport<ApprovisionnementLigne>>
        {
            new("Désignation", l => l.Designation),
            new("Unité", l => l.Unite ?? ""),
            new("Quantité", l => l.Quantite.ToString("#,0.###"), true),
            new("Prix unitaire", l => l.PrixUnitaireEstime.ToString("N0"), true),
            new("Total", l => (l.Quantite * l.PrixUnitaireEstime).ToString("N0"), true)
        };
        var lignes = a.Lignes.OrderBy(l => l.Id).ToList();

        // Une colonne « Remise » seulement quand une ligne en a une : prix avant remise − %.
        if (lignes.Any(l => l.RemisePourcent > 0))
            cols.Insert(4, new ColonneExport<ApprovisionnementLigne>("Remise", l => l.RemisePourcent > 0
                ? $"{(l.PrixAvantRemise ?? l.PrixUnitaireEstime):#,0.##} − {Remise.Libelle(l.RemisePourcent)}" : "", true));
        var titre = $"Demande de chantier {a.Reference}";
        var sousTitre = $"{a.Chantier?.Nom} · {a.DateAppro:dd/MM/yyyy} · Statut : {a.Statut}";

        var nom = $"Appro_{a.Reference}".Replace(' ', '_');

        if (format == "excel")
        {
            return File(
                ExportService.ExcelParRubrique(a.Reference, titre, sousTitre, lignes,
                    l => l.Categorie, l => l.Quantite * l.PrixUnitaireEstime, cols, "Total de la demande",
                    ETAM.Domain.Common.RubriquesPrevision.Ordre, a.Observation),
                ExportService.MimeExcel,
                ExportService.NomFichier(nom, "xlsx"));
        }

        return File(
            ExportService.PdfParRubrique(titre, sousTitre, lignes,
                l => l.Categorie, l => l.Quantite * l.PrixUnitaireEstime, cols, "Total de la demande",
                ETAM.Domain.Common.RubriquesPrevision.Ordre, a.Observation),
            ExportService.MimePdf,
            ExportService.NomFichier(nom, "pdf"));
    }

    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        await ChargerChantiersAutorisesAsync(ct);
        await ChargerListesAsync(ct);

        // Un chef rattaché n'a qu'un chantier : il est choisi d'office, et le reste
        // du plan s'affiche dès la première ligne.
        return View(new ApprovisionnementCreateDto { ChantierId = await ChantierAffecteAsync() ?? 0 });
    }

    private async Task AppliquerPrixCatalogueAsync(
        ApprovisionnementCreateDto dto, CancellationToken ct)
    {
        if (dto.Lignes is null || dto.Lignes.Count == 0)
            return;

        var catalogue = await _uow.Catalogue.Query()
            .AsNoTracking()
            .ToDictionaryAsync(
                a => a.Designation.Trim().ToLower(),
                a => a.PrixUnitaire,
                ct);

        foreach (var l in dto.Lignes)
        {
            if (string.IsNullOrWhiteSpace(l.Designation))
                continue;

            if (catalogue.TryGetValue(l.Designation.Trim().ToLower(), out var prixRef))
                l.PrixUnitaireEstime = prixRef;
        }
    }

    /// <param name="exclureApproId">Demande en cours de modification : ses propres lignes
    /// ne doivent pas être comptées deux fois dans le reste.</param>
    private async Task ChargerListesAsync(CancellationToken ct, long? exclureApproId = null)
    {
        ViewBag.Catalogue = (await _uow.Catalogue.ListAllAsync(ct))
            .OrderBy(a => a.Designation)
            .ToList();

        var predefinies = new[]
        {
            "Nourriture", "Carburant", "Eau", "Transport", "Gros œuvre",
            "Ferraillage", "Forage", "Bois", "Consommable", "Location",
            "Déplacement", "Réparation"
        };

        var catCatalogue = await _uow.Catalogue.Query()
            .Select(a => a.Categorie)
            .ToListAsync(ct);

        ViewBag.Categories = catCatalogue.Concat(predefinies)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        // Plan du projet : le chef voit, pendant sa demande, ce qui reste à demander
        // sur chaque article. Un chef rattaché ne reçoit que le plan de SON chantier.
        var affecte = await ChantierAffecteAsync();
        var plans = await SuiviPlanProjet.ChargerAsync(_uow, affecte, ct: ct, exclureApproId: exclureApproId);
        ViewBag.PostesGlobaux = SuiviPlanProjet.Postes(plans);
        ViewBag.RubriquesReste = SuiviPlanProjet.Rubriques(plans);
        ViewBag.ArticlesStock = await StockPlan.ArticlesAsync(_uow, affecte, ct);
        ViewBag.PostesHorsStock = await StockPlan.PostesHorsStockAsync(_uow, affecte, ct);
    }

    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        ApprovisionnementCreateDto dto, CancellationToken ct)
    {
        Console.WriteLine("========== DEBUT CREATE APPRO ==========");

        if (dto.Lignes != null)
        {
            foreach (var ligne in dto.Lignes)
            {
                Console.WriteLine(
                    $"AVANT CATALOGUE : {ligne.Designation} | Prix reçu : {ligne.PrixUnitaireEstime}");
            }
        }

        if (dto.Lignes is null || dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne.");

        var affecteCreate = await ChantierAffecteAsync();

        if (affecteCreate is > 0 && dto.ChantierId != affecteCreate)
            ModelState.AddModelError(string.Empty,
                "Vous ne pouvez créer un bon que pour votre chantier.");

        if (!ModelState.IsValid)
        {
            await ChargerChantiersAutorisesAsync(ct);
            await ChargerListesAsync(ct);
            return View(dto);
        }

        var chantier = await _uow.Chantiers.GetByIdAsync(dto.ChantierId, ct);

        if (chantier is null)
        {
            TempData["Error"] = "Chantier introuvable.";
            return RedirectToAction(nameof(Index));
        }

        await AppliquerPrixCatalogueAsync(dto, ct);
        await SuiviPlanProjet.RattacherAsync(_uow, dto.ChantierId, dto.Lignes, ct);

        if (dto.Lignes != null)
        {
            foreach (var ligne in dto.Lignes)
            {
                Console.WriteLine(
                    $"APRES CATALOGUE : {ligne.Designation} | Prix : {ligne.PrixUnitaireEstime}");
            }
        }

        var appro = new Approvisionnement
        {
            ChantierId = dto.ChantierId,
            DateAppro = dto.DateAppro,
            Reference =
                $"APPRO-{chantier.Code}-{dto.DateAppro:yyyyMMdd}-{DateTime.UtcNow.Ticks % 10000:D4}",
            Statut = StatutApprovisionnement.Brouillon,
            Observation = dto.Observation,

            Lignes = dto.Lignes.Select(l => new ApprovisionnementLigne
            {
                Designation = l.Designation,
                Categorie = l.Categorie,
                Unite = l.Unite,
                PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
                TypeBudget = l.TypeBudget,
                MateriauId = l.MateriauId,
                DetteFournisseurId = l.DetteFournisseurId,
                Quantite = l.Quantite,
                PrixUnitaireEstime = Remise.Net(l.PrixUnitaireEstime, l.RemisePourcent),
                RemisePourcent = Remise.Borner(l.RemisePourcent),
                Stocke = l.Stocke,
                PrixAvantRemise = Remise.Avant(l.PrixUnitaireEstime, l.RemisePourcent),
                Observation = l.Observation
            }).ToList()
        };

        await _uow.Approvisionnements.AddAsync(appro, ct);
        await _uow.SaveChangesAsync(ct);

        foreach (var ligne in appro.Lignes)
        {
            Console.WriteLine(
                $"APRES ENREGISTREMENT : {ligne.Designation} | Prix : {ligne.PrixUnitaireEstime}");
        }

        Console.WriteLine("========== FIN CREATE APPRO ==========");

        TempData["Success"] = "Approvisionnement enregistré (brouillon).";

        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpGet]
    public async Task<IActionResult> Edit(long id, CancellationToken ct)
    {
        var appro = await _uow.Approvisionnements.Query()
            .AsNoTracking()
            .Include(a => a.Lignes)
            .FirstOrDefaultAsync(a => a.Id == id, ct);

        if (appro is null)
            return NotFound();

        if (appro.Statut != StatutApprovisionnement.Brouillon)
        {
            TempData["Error"] =
                "Cet approvisionnement est validé : il n'est plus modifiable.";

            return RedirectToAction(nameof(Details), new { id });
        }

        var affecteEdit = await ChantierAffecteAsync();

        if (affecteEdit is > 0 && appro.ChantierId != affecteEdit)
            return Forbid();

        await ChargerChantiersAutorisesAsync(ct);
        await ChargerListesAsync(ct, id);

        var dto = new ApprovisionnementCreateDto
        {
            ChantierId = appro.ChantierId,
            DateAppro = appro.DateAppro,
            Observation = appro.Observation,

            Lignes = appro.Lignes.Select(l => new ApprovisionnementLigneCreateDto
            {
                Designation = l.Designation,
                Categorie = l.Categorie,
                Unite = l.Unite,
                PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
                TypeBudget = l.TypeBudget,
                MateriauId = l.MateriauId,
                DetteFournisseurId = l.DetteFournisseurId,
                Quantite = l.Quantite,
                PrixUnitaireEstime = l.PrixAvantRemise ?? l.PrixUnitaireEstime,
                RemisePourcent = l.RemisePourcent,
                Stocke = l.Stocke,
                Observation = l.Observation
            }).ToList()
        };

        ViewBag.ApproId = id;

        return View(dto);
    }

    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        long id, ApprovisionnementCreateDto dto, CancellationToken ct)
    {
        Console.WriteLine("========== DEBUT EDIT APPRO ==========");

        if (dto.Lignes != null)
        {
            foreach (var ligne in dto.Lignes)
            {
                Console.WriteLine(
                    $"AVANT CATALOGUE : {ligne.Designation} | Prix reçu : {ligne.PrixUnitaireEstime}");
            }
        }

        var appro = await _uow.Approvisionnements.Query()
            .Include(a => a.Lignes)
            .FirstOrDefaultAsync(a => a.Id == id, ct);

        if (appro is null)
            return NotFound();

        if (appro.Statut != StatutApprovisionnement.Brouillon)
        {
            TempData["Error"] =
                "Cet approvisionnement est validé : il n'est plus modifiable.";

            return RedirectToAction(nameof(Details), new { id });
        }

        var affecteEditPost = await ChantierAffecteAsync();

        if (affecteEditPost is > 0 &&
            (appro.ChantierId != affecteEditPost || dto.ChantierId != affecteEditPost))
            return Forbid();

        if (dto.Lignes is null || dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne.");

        if (!ModelState.IsValid)
        {
            await ChargerChantiersAutorisesAsync(ct);
            await ChargerListesAsync(ct, id);
            ViewBag.ApproId = id;

            return View(dto);
        }

        await AppliquerPrixCatalogueAsync(dto, ct);
        await SuiviPlanProjet.RattacherAsync(_uow, dto.ChantierId, dto.Lignes, ct);

        if (dto.Lignes != null)
        {
            foreach (var ligne in dto.Lignes)
            {
                Console.WriteLine(
                    $"APRES CATALOGUE : {ligne.Designation} | Prix : {ligne.PrixUnitaireEstime}");
            }
        }

        appro.ChantierId = dto.ChantierId;
        appro.DateAppro = dto.DateAppro;
        appro.Observation = dto.Observation;

        foreach (var ancienne in appro.Lignes.ToList())
            _uow.ApprovisionnementLignes.Remove(ancienne);

        appro.Lignes = dto.Lignes.Select(l => new ApprovisionnementLigne
        {
            Designation = l.Designation,
            Categorie = l.Categorie,
            Unite = l.Unite,
            PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
            TypeBudget = l.TypeBudget,
            MateriauId = l.MateriauId,
            DetteFournisseurId = l.DetteFournisseurId,
            Quantite = l.Quantite,
            PrixUnitaireEstime = Remise.Net(l.PrixUnitaireEstime, l.RemisePourcent),
            RemisePourcent = Remise.Borner(l.RemisePourcent),
            Stocke = l.Stocke,
            PrixAvantRemise = Remise.Avant(l.PrixUnitaireEstime, l.RemisePourcent),
            Observation = l.Observation
        }).ToList();

        _uow.Approvisionnements.Update(appro);
        await _uow.SaveChangesAsync(ct);

        foreach (var ligne in appro.Lignes)
        {
            Console.WriteLine(
                $"APRES ENREGISTREMENT : {ligne.Designation} | Prix : {ligne.PrixUnitaireEstime}");
        }

        Console.WriteLine("========== FIN EDIT APPRO ==========");

        TempData["Success"] = "Approvisionnement modifié.";

        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Convertir(long id, CancellationToken ct)
    {
        var appro = await _uow.Approvisionnements.Query()
            .Include(a => a.Lignes)
            .FirstOrDefaultAsync(a => a.Id == id, ct);

        if (appro is null)
            return NotFound();

        if (appro.Statut != StatutApprovisionnement.Brouillon)
        {
            TempData["Error"] =
                "Cet approvisionnement a déjà été validé ou annulé.";

            return RedirectToAction(nameof(Index));
        }

        var bloquante = await _uow.Previsions.Query()
            .AsNoTracking()
            .Where(p => p.ChantierId == appro.ChantierId &&
                (p.Statut == StatutPrevision.Executee ||
                 p.Statut == StatutPrevision.RapportSoumis))
            .OrderByDescending(p => p.DatePrevision)
            .FirstOrDefaultAsync(ct);

        if (bloquante is not null)
        {
            TempData["Error"] = bloquante.Statut == StatutPrevision.Executee
                ? $"Chantier bloqué : la prévision {bloquante.Reference} attend le compte rendu des travaux."
                : $"Chantier bloqué : le compte rendu de {bloquante.Reference} attend la réception de l'Administrateur.";

            return RedirectToAction("Details", "Prevision",
                new { id = bloquante.Id });
        }

        var dto = new PrevisionCreateDto
        {
            ChantierId = appro.ChantierId,
            DatePrevision = appro.DateAppro,
            Observation =
                $"Généré depuis l'approvisionnement {appro.Reference}." +
                (string.IsNullOrEmpty(appro.Observation)
                    ? ""
                    : $" {appro.Observation}"),

            Lignes = appro.Lignes.Select(l => new PrevisionLigneCreateDto
            {
                Designation = l.Designation,
                Categorie = l.Categorie,
                Unite = l.Unite,
                PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
                TypeBudget = l.TypeBudget,
                MateriauId = l.MateriauId,
                DetteFournisseurId = l.DetteFournisseurId,
                Quantite = l.Quantite,
                PrixUnitaireEstime = l.PrixAvantRemise ?? l.PrixUnitaireEstime,
                RemisePourcent = l.RemisePourcent,
                Stocke = l.Stocke,
                Observation = l.Observation
            }).ToList()
        };

        var creation = await _prevision.CreerAsync(dto, ct);

        if (!creation.Succeeded)
        {
            TempData["Error"] = creation.Error;
            return RedirectToAction(nameof(Index));
        }

        var previsionId = creation.Data;

        await _prevision.SoumettreAsync(previsionId, ct);

        appro.Statut = StatutApprovisionnement.Valide;
        appro.PrevisionJournaliereId = previsionId;

        _uow.Approvisionnements.Update(appro);
        await _uow.SaveChangesAsync(ct);

        TempData["Success"] =
            "Approvisionnement validé et converti en prévision (soumise pour validation).";

        return RedirectToAction("Index", "Prevision");
    }
}
