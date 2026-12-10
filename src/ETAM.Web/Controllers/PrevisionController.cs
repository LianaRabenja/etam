using ETAM.Application.DTOs;
using ETAM.Application.Interfaces;
using ETAM.Domain.Common;
using ETAM.Domain.Entities;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using ETAM.Infrastructure.Identity;
using ETAM.Web.Models;
using ETAM.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Controllers;

[Authorize]
public class PrevisionController : Controller
{
    private readonly IPrevisionService _service;
    private readonly IUnitOfWork _uow;
    private readonly IReferenceDataCache _referenceData;
    private readonly ICurrentUserService _currentUser;
    private readonly UserManager<ApplicationUser> _userManager;

    public PrevisionController(
        IPrevisionService service,
        IUnitOfWork uow,
        IReferenceDataCache referenceData,
        ICurrentUserService currentUser,
        UserManager<ApplicationUser> userManager)
    {
        _service = service;
        _uow = uow;
        _referenceData = referenceData;
        _currentUser = currentUser;
        _userManager = userManager;
    }

    /// <summary>
    /// Chantier d'affectation. Un chef de chantier rattaché n'ouvre que les journées
    /// de SON chantier, même en tapant l'URL d'une autre prévision.
    /// </summary>
    private async Task<long?> ChantierAffecteAsync()
    {
        if (User.IsInRole("Administrateur") || User.IsInRole("Correspondant")) return null;
        var user = await _userManager.GetUserAsync(User);
        return user?.ChantierId;
    }

    /// <summary>
    /// Prépare le filtre par chantier des écrans de pilotage.
    /// Un utilisateur rattaché (chef, magasinier) est figé sur son chantier ;
    /// la direction choisit, ou garde la vue d'ensemble.
    /// </summary>
    private async Task<long?> PreparerFiltreChantierAsync(long? chantierId, long? affecte, CancellationToken ct)
    {
        if (affecte is > 0)
        {
            ViewBag.ChantierVerrouille = true;
            ViewBag.ChantierFiltre = affecte;
            ViewBag.ChantierNom = (await _uow.Chantiers.GetByIdAsync(affecte.Value, ct))?.Nom;
            return affecte;
        }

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
        var filtre = await PreparerFiltreChantierAsync(chantierId, await ChantierAffecteAsync(), ct);

        var q = _uow.Previsions.Query().AsNoTracking()
            .Include(p => p.Chantier)
            .Include(p => p.Lignes)
            .AsQueryable();
        if (filtre is > 0) q = q.Where(p => p.ChantierId == filtre);

        var previsions = await q
            .OrderByDescending(p => p.DatePrevision)
            .Take(filtre is > 0 ? 300 : 500)
            .ToListAsync(ct);

        await PreparerCumulsAsync(filtre, ct);

        // Prévu / pris / reste de chaque article du plan, rubrique par rubrique.
        ViewBag.SuiviPlan = await SuiviPlanProjet.ChargerAsync(_uow, filtre, ct: ct);
        return View(previsions);
    }

    /// <summary>
    /// Alimente les cumuls affichés au-dessus de la liste.
    ///
    /// Un chantier sélectionné (ou un chef verrouillé sur le sien) : la carte détaillée
    /// de sa période. Aucun chantier sélectionné : le tableau de tous les chantiers,
    /// pour voir d'un coup d'œil où en est chacun avant de clôturer la semaine.
    /// </summary>
    private async Task PreparerCumulsAsync(long? chantierId, CancellationToken ct)
    {
        ViewBag.Cumul = null;
        ViewBag.Cumuls = null;

        if (chantierId is > 0)
        {
            ViewBag.Cumul = await CalculerCumulAsync(chantierId.Value, null, ct);
            return;
        }

        // Vue d'ensemble : réservée à la direction. Un chef n'arrive jamais ici,
        // il est toujours filtré sur son chantier.
        if (!User.IsInRole("Administrateur") && !User.IsInRole("Correspondant")) return;

        var chantiers = await _uow.Chantiers.Query().AsNoTracking()
            .OrderBy(c => c.Nom)
            .Select(c => new { c.Id, c.Nom })
            .ToListAsync(ct);

        var cumuls = new List<CumulPeriode>();
        foreach (var c in chantiers)
            cumuls.Add(await CalculerCumulAsync(c.Id, c.Nom, ct));

        // Les chantiers sans journée ouverte ET sans clôture passée n'ont jamais rien
        // reçu : les afficher n'apporterait que du bruit.
        ViewBag.Cumuls = cumuls
            .Where(x => x.NbJournees > 0 || x.DerniereCloture.HasValue)
            .ToList();
    }

    /// <summary>
    /// Cumul de la SEMAINE EN COURS d'un chantier.
    ///
    /// L'argent quitte la banque à l'exécution d'une prévision et il est dépensé à ce
    /// moment-là : exécuté = dépensé. Il n'y a donc plus de reste à reporter d'une
    /// journée sur l'autre, et plus de « sorti moins dépensé » à calculer — les deux
    /// colonnes sont le même argent.
    ///
    /// Le cumul se fait contre la PRÉVISION DE LA SEMAINE, qui tient le rôle de l'argent
    /// réel de la semaine : reste = prévu − dépensé. Ce reste n'est jamais sorti du
    /// compte, il n'y a donc rien à y remettre à la clôture.
    ///
    /// La semaine retenue est celle de la plus ancienne journée non clôturée : la même
    /// règle que CloturerPeriodeAsync, pour que les deux écrans donnent le même chiffre.
    /// </summary>
    private async Task<CumulPeriode> CalculerCumulAsync(long id, string? nom, CancellationToken ct)
    {
        nom ??= (await _uow.Chantiers.GetByIdAsync(id, ct))?.Nom ?? "";

        var ouvertes = _uow.Previsions.Query().AsNoTracking()
            .Where(p => p.ChantierId == id
                        && (p.Statut == StatutPrevision.Executee
                            || p.Statut == StatutPrevision.RapportSoumis
                            || p.Statut == StatutPrevision.Cloturee));

        // Dernière clôture du chantier, pour l'affichage de l'historique.
        var derniereCloture = await ouvertes
            .Where(p => p.DateRestitution != null)
            .OrderByDescending(p => p.DateRestitution)
            .Select(p => p.DateRestitution)
            .FirstOrDefaultAsync(ct);

        var premiere = await ouvertes
            .Where(p => p.DateRestitution == null)
            .OrderBy(p => p.DatePrevision).ThenBy(p => p.Id)
            .Select(p => (DateTime?)p.DatePrevision)
            .FirstOrDefaultAsync(ct);

        // Rien d'ouvert : la dernière semaine a été clôturée et la suivante n'a pas
        // démarré. On renvoie un cumul vide plutôt que des zéros trompeurs.
        if (premiere is null)
        {
            return new CumulPeriode
            {
                ChantierId = id,
                ChantierNom = nom,
                NbJournees = 0,
                DerniereCloture = derniereCloture
            };
        }

        var jour = premiere.Value.Date;
        var decalage = ((int)jour.DayOfWeek + 6) % 7;
        var lundi = DateTime.SpecifyKind(jour.AddDays(-decalage), DateTimeKind.Utc);
        var dimanche = lundi.AddDays(6);

        var semaine = ouvertes.Where(p => p.DateRestitution == null
                                          && p.DatePrevision >= lundi
                                          && p.DatePrevision <= dimanche);

        var nbJournees = await semaine.CountAsync(ct);

        // Une seule lecture des lignes : la vue d'ensemble rappelle ce calcul pour
        // chaque chantier, il ne doit pas coûter cher.
        var sorti = await _uow.PrevisionLignes.Query().AsNoTracking()
            .Where(l => semaine.Any(p => p.Id == l.PrevisionJournaliereId))
            .SumAsync(l => (decimal?)(l.Quantite * l.PrixUnitaireEstime), ct) ?? 0m;

        var plan = await _uow.PlansJournaliers.Query().AsNoTracking()
            .Where(x => x.ChantierId == id && x.Date >= lundi && x.Date <= dimanche)
            .SumAsync(x => (decimal?)x.MontantPrevu, ct) ?? 0m;

        return new CumulPeriode
        {
            ChantierId = id,
            ChantierNom = nom,
            NbJournees = nbJournees,
            Debut = lundi,
            PlanSemaine = plan,
            Sorti = sorti,
            // L'exécution EST la dépense : même argent, deux noms.
            Depense = sorti,
            Reste = plan - sorti,
            DerniereCloture = derniereCloture
        };
    }

    /// <summary>
    /// Clôture la semaine du chantier : on arrête les comptes et on constate l'écart
    /// avec la prévision de la semaine. AUCUN mouvement bancaire : l'argent non dépensé
    /// n'est jamais sorti du compte. Réservé à l'Administrateur.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Administrateur")]
    public async Task<IActionResult> CloturerPeriode(long chantierId, bool ensemble, CancellationToken ct)
    {
        var resultat = await _service.CloturerPeriodeAsync(chantierId, ct);

        if (!resultat.Succeeded)
            TempData["Error"] = resultat.Error;
        else if (resultat.Data > 0)
            TempData["Success"] = $"Semaine clôturée : {resultat.Data:N0} Ar de la prévision de la semaine "
                                  + "n'ont pas été dépensés et sont restés en banque.";
        else if (resultat.Data < 0)
            TempData["Success"] = $"Semaine clôturée : prévision de la semaine dépassée de {Math.Abs(resultat.Data):N0} Ar.";
        else
            TempData["Success"] = "Semaine clôturée. La prévision de la semaine a été dépensée exactement.";

        // Quand la clôture part de la vue d'ensemble, on y revient : on enchaîne
        // souvent plusieurs chantiers le même soir.
        return ensemble
            ? RedirectToAction(nameof(Index), null, null, "onglet-periodes")
            : RedirectToAction(nameof(Index), null, new { chantierId }, "onglet-periodes");
    }

    public async Task<IActionResult> Details(long id, CancellationToken ct)
    {
        var prevision = await _uow.Previsions.Query().AsNoTracking()
            .Include(p => p.Chantier)
            .Include(p => p.Lignes).ThenInclude(l => l.PrevisionGlobaleLigne)
            .Include(p => p.PrevisionMensuelle)
            .Include(p => p.Decaissements)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (prevision is null) return NotFound();

        // Les pièces jointes sont chargées sans leur contenu binaire : inclure la colonne
        // bytea ici ferait transiter plusieurs mégaoctets à chaque affichage de la page.
        prevision.PiecesJointes = await _uow.PiecesJointes.Query().AsNoTracking()
            .Where(pj => pj.PrevisionJournaliereId == id)
            .OrderBy(pj => pj.DateAjout)
            .Select(pj => new PieceJointe
            {
                Id = pj.Id,
                PrevisionJournaliereId = pj.PrevisionJournaliereId,
                NomFichier = pj.NomFichier,
                TypeMime = pj.TypeMime,
                Taille = pj.Taille,
                Description = pj.Description,
                NumeroPiece = pj.NumeroPiece,
                Emetteur = pj.Emetteur,
                MontantFacture = pj.MontantFacture,
                DateAjout = pj.DateAjout,
                Contenu = Array.Empty<byte>()
            })
            .ToListAsync(ct);

        var affecteDetails = await ChantierAffecteAsync();
        if (affecteDetails is > 0 && prevision.ChantierId != affecteDetails) return Forbid();

        // Contexte budgétaire pour aider le valideur à décider.
        // On affiche l'argent RÉELLEMENT disponible — celui qui a été fléché depuis la banque
        // et pas encore consommé — et non le plafond théorique. C'est exactement le montant
        // que contrôlera le décaissement (DecaissementService) : l'écran prédit donc ce qui
        // se passera vraiment, au lieu d'annoncer un dépassement sur un plafond jamais saisi.
        var budget = (await _uow.BudgetsComptes.ListAsync(b => b.EstActif, ct))
            .OrderByDescending(b => b.Annee).FirstOrDefault();
        ViewBag.BudgetCompteRestant = budget?.DisponibleReel ?? 0m;
        ViewBag.BudgetMaterielRestant = prevision.Chantier?.MaterielDisponible ?? 0m;

        await ChargerResteApresLigneAsync(prevision, ct);
        return View(prevision);
    }

    /// <summary>
    /// Calcule, pour chaque ligne de la prévision, ce qu'il reste sur son enveloppe
    /// APRÈS cette ligne — comme un solde de relevé bancaire. Le cumul est chronologique
    /// et tient compte de toutes les prévisions engagées sur le même poste, pas seulement
    /// de celle-ci. Résultat exposé dans ViewBag.ResteApres (clé = identifiant de ligne).
    /// </summary>
    private async Task ChargerResteApresLigneAsync(PrevisionJournaliere prevision, CancellationToken ct)
    {
        var posteIds = prevision.Lignes
            .Where(l => l.PrevisionGlobaleLigneId != null)
            .Select(l => l.PrevisionGlobaleLigneId!.Value)
            .Distinct().ToList();

        var resteApres = new Dictionary<long, decimal>();
        if (posteIds.Count == 0) { ViewBag.ResteApres = resteApres; return; }

        // Lignes engagées sur ces postes + celles de la prévision courante (même si elle
        // n'est pas encore validée : on affiche alors une projection).
        var engagees = await _uow.PrevisionLignes.Query().AsNoTracking()
            .Include(l => l.PrevisionJournaliere)
            .Include(l => l.PrevisionGlobaleLigne)
            .Where(l => l.PrevisionGlobaleLigneId != null
                     && posteIds.Contains(l.PrevisionGlobaleLigneId.Value)
                     && (l.PrevisionJournaliereId == prevision.Id
                      || l.PrevisionJournaliere.Statut == StatutPrevision.ValideeAdministrateur
                      || l.PrevisionJournaliere.Statut == StatutPrevision.Executee
                      || l.PrevisionJournaliere.Statut == StatutPrevision.RapportSoumis
                      || l.PrevisionJournaliere.Statut == StatutPrevision.Cloturee))
            .ToListAsync(ct);

        foreach (var groupe in engagees.GroupBy(l => l.PrevisionGlobaleLigneId!.Value))
        {
            var poste = groupe.First().PrevisionGlobaleLigne;
            if (poste is null) continue;

            var enveloppe = poste.Quantite * poste.PrixUnitaire;
            decimal cumul = 0m;

            foreach (var ligne in groupe
                .OrderBy(l => l.PrevisionJournaliere.DatePrevision)
                .ThenBy(l => l.Id))
            {
                cumul += ligne.Quantite * ligne.PrixUnitaireEstime;
                resteApres[ligne.Id] = enveloppe - cumul;
            }
        }

        ViewBag.ResteApres = resteApres;
    }

    // Seuls l'Administrateur et le Correspondant créent une prévision (GET et POST alignés).
    // Le chef de chantier passe par un approvisionnement, qui devient une prévision à sa validation.
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
        await ChargerDettesAsync(ct);
        await ChargerCatalogueAsync(ct);
        await ChargerBlocagesAsync(ct);
        await ChargerPostesGlobauxAsync(ct);
        return View(new PrevisionCreateDto());
    }

    /// <summary>
    /// Charge les postes des plans de projet actifs (tous chantiers confondus), avec
    /// l'enveloppe prévue, le montant déjà pris et le reste, ainsi que le reste par
    /// rubrique. La vue filtre ensuite selon le chantier choisi et affiche le reste
    /// en rouge sous chaque ligne.
    /// </summary>
    /// <param name="exclurePrevisionId">Prévision en cours de modification, à ne pas compter deux fois.</param>
    private async Task ChargerPostesGlobauxAsync(CancellationToken ct, long? exclurePrevisionId = null)
    {
        var plans = await SuiviPlanProjet.ChargerAsync(_uow, null, exclurePrevisionId, ct);
        ViewBag.PostesGlobaux = SuiviPlanProjet.Postes(plans);
        ViewBag.RubriquesReste = SuiviPlanProjet.Rubriques(plans);
        // Pour annoncer, sous chaque ligne, l'article du stock qui recevra l'entrée.
        ViewBag.ArticlesStock = await StockPlan.ArticlesAsync(_uow, null, ct);
        ViewBag.PostesHorsStock = await StockPlan.PostesHorsStockAsync(_uow, null, ct);
    }

    /// <summary>Rattache chaque ligne à son article du plan du projet (voir SuiviPlanProjet).</summary>
    private Task RattacherPostesAsync(PrevisionCreateDto dto, CancellationToken ct) =>
        SuiviPlanProjet.RattacherAsync(_uow, dto.ChantierId, dto.Lignes, ct);

    /// <summary>
    /// Détermine, CHANTIER PAR CHANTIER, ceux qui sont bloqués : une prévision déjà exécutée
    /// dont les travaux ne sont pas encore réceptionnés. Un chantier à jour reste libre
    /// même si un autre chantier est bloqué.
    /// </summary>
    private async Task ChargerBlocagesAsync(CancellationToken ct)
    {
        var enAttente = await _uow.Previsions.Query().AsNoTracking()
            .Where(p => p.Statut == StatutPrevision.Executee || p.Statut == StatutPrevision.RapportSoumis)
            .Select(p => new { p.ChantierId, p.Reference, p.Statut, p.DatePrevision })
            .ToListAsync(ct);

        // Une seule entrée par chantier (la plus récente).
        ViewBag.Blocages = enAttente
            .GroupBy(x => x.ChantierId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var d = g.OrderByDescending(x => x.DatePrevision).First();
                    return d.Statut == StatutPrevision.Executee
                        ? $"{d.Reference} : compte rendu des travaux non rendu"
                        : $"{d.Reference} : compte rendu en attente de réception par l'Administrateur";
                });
    }

    // Dettes non soldées, pour les lignes de remboursement de dette.
    private async Task ChargerDettesAsync(CancellationToken ct)
    {
        ViewBag.Dettes = await _uow.DettesFournisseurs.Query()
            .Include(d => d.Fournisseur)
            .Where(d => d.Statut != ETAM.Domain.Enums.StatutDette.Soldee)
            .ToListAsync(ct);
    }

    // Charge le catalogue (désignations + prix) pour l'autocomplétion et le pré-remplissage du prix.
    private async Task ChargerCatalogueAsync(CancellationToken ct)
    {
        ViewBag.Catalogue = (await _uow.Catalogue.ListAllAsync(ct))
            .OrderBy(a => a.Designation).ToList();

        var predefinies = new[] { "Nourriture", "Carburant", "Eau", "Transport", "Gros œuvre",
            "Ferraillage", "Forage", "Bois", "Consommable", "Location", "Déplacement", "Réparation" };
        var catCatalogue = await _uow.Catalogue.Query().Select(a => a.Categorie).ToListAsync(ct);
        ViewBag.Categories = catCatalogue.Concat(predefinies)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x).ToList();
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(PrevisionCreateDto dto, CancellationToken ct)
    {
        // Sans ce contrôle, une prévision sans aucune ligne partait directement dans
        // le service, où le parcours des lignes provoquait une erreur 500 brute.
        if (dto.Lignes is null || dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne à la prévision.");

        if (!ModelState.IsValid)
        {
            ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
            await ChargerDettesAsync(ct);
            await ChargerCatalogueAsync(ct);
            await ChargerBlocagesAsync(ct);
            await ChargerPostesGlobauxAsync(ct);
            return View(dto);
        }
        await AppliquerPrixCatalogueAsync(dto, ct);
        await RattacherPostesAsync(dto, ct);

        // Les montants se contrôlent APRÈS le catalogue : une ligne peut très bien
        // arriver sans prix et le recevoir du catalogue juste au-dessus.
        VerifierLignes(dto);
        if (!ModelState.IsValid)
        {
            ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
            await ChargerDettesAsync(ct);
            await ChargerCatalogueAsync(ct);
            await ChargerBlocagesAsync(ct);
            await ChargerPostesGlobauxAsync(ct);
            return View(dto);
        }

        // BLOCAGE MÉTIER : impossible de demander une nouvelle prévision tant que les travaux
        // financés par la précédente n'ont pas été réceptionnés par l'Administrateur.
        var bloquante = await TrouverPrevisionBloquanteAsync(dto.ChantierId, ct);
        if (bloquante is not null)
        {
            TempData["Error"] = bloquante.Statut == StatutPrevision.Executee
                ? $"Impossible : la prévision {bloquante.Reference} attend le compte rendu des travaux réalisés."
                : $"Impossible : le compte rendu de la prévision {bloquante.Reference} attend la réception de l'Administrateur.";
            return RedirectToAction(nameof(Details), new { id = bloquante.Id });
        }

        var result = await _service.CreerAsync(dto, ct);
        if (!result.Succeeded) { TempData["Error"] = result.Error; }
        else TempData["Success"] = "Prévision créée en brouillon.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Contrôle des montants d'une prévision, ligne par ligne.
    ///
    /// À appeler APRÈS l'application des prix du catalogue. Une quantité ou un prix
    /// négatif produirait une ligne à total négatif : elle viendrait en déduction du
    /// plafond du jour, et l'argent demandé ne correspondrait plus à la somme des
    /// lignes. Une ligne à zéro, elle, n'est qu'une ligne oubliée.
    /// </summary>
    private void VerifierLignes(PrevisionCreateDto dto)
    {
        if (dto.Lignes is null) return;

        for (var i = 0; i < dto.Lignes.Count; i++)
        {
            var l = dto.Lignes[i];
            var ligne = i + 1;

            if (l.Quantite <= 0)
                ModelState.AddModelError(string.Empty,
                    $"Ligne {ligne} « {l.Designation} » : la quantité doit être supérieure à zéro.");

            if (l.PrixUnitaireEstime < 0)
                ModelState.AddModelError(string.Empty,
                    $"Ligne {ligne} « {l.Designation} » : le prix unitaire ne peut pas être négatif.");

            if (l.Quantite > 0 && l.PrixUnitaireEstime == 0)
                ModelState.AddModelError(string.Empty,
                    $"Ligne {ligne} « {l.Designation} » : indiquez un prix unitaire, "
                    + "ou choisissez une désignation du catalogue pour qu'il se remplisse tout seul.");
        }

        // Une journée ne se demande pas six mois à l'avance : c'est presque toujours
        // une faute de frappe sur l'année, et elle fausserait le rattachement au mois.
        if (dto.DatePrevision.Date > DateTime.UtcNow.Date.AddMonths(3))
            ModelState.AddModelError(nameof(PrevisionCreateDto.DatePrevision),
                "Cette date est à plus de trois mois : vérifiez l'année saisie.");
    }

    // --- Exports PDF / Excel ---

    /// <summary>Export de la liste des prévisions.</summary>
    public async Task<IActionResult> ExportListe(string format, CancellationToken ct)
    {
        var data = await _uow.Previsions.Query().AsNoTracking()
            .Include(p => p.Chantier).Include(p => p.Lignes)
            .OrderByDescending(p => p.DatePrevision).Take(500).ToListAsync(ct);

        var cols = new List<ColonneExport<PrevisionJournaliere>>
        {
            new("Référence", p => p.Reference),
            new("Chantier",  p => p.Chantier?.Nom ?? ""),
            new("Date",      p => p.DatePrevision.ToString("dd/MM/yyyy")),
            new("Statut",    p => p.Statut.ToString()),
            new("Montant (Ar)", p => p.Lignes.Sum(l => l.Quantite * l.PrixUnitaireEstime).ToString("N0"), true)
        };

        var total = data.Sum(p => p.Lignes.Sum(l => l.Quantite * l.PrixUnitaireEstime));
        var ligneTotal = ExportService.Total(cols, "Montant (Ar)", total, $"TOTAL ({data.Count} prévisions)");

        if (format == "excel")
            return File(ExportService.Excel("Previsions", data, cols, ligneTotal),
                ExportService.MimeExcel, ExportService.NomFichier("Previsions", "xlsx"));

        return File(ExportService.Pdf("Prévisions journalières", "Toutes les prévisions", data, cols,
                $"{data.Count} prévision(s) · Total : {total:N0} Ar", total: ligneTotal),
            ExportService.MimePdf, ExportService.NomFichier("Previsions", "pdf"));
    }

    /// <summary>Export du détail d'une prévision (ses lignes).</summary>
    public async Task<IActionResult> ExportDetail(long id, string format, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query().AsNoTracking()
            .Include(x => x.Chantier)
            .Include(x => x.Lignes)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        // Même présentation que la fiche du plan du projet : un bloc par rubrique.
        var cols = new List<ColonneExport<PrevisionLigne>>
        {
            new("Désignation",   l => l.Designation),
            new("Unité",         l => l.Unite ?? ""),
            new("Quantité",      l => l.Quantite.ToString("#,0.###"), true),
            new("Prix unitaire", l => l.PrixUnitaireEstime.ToString("N0"), true),
            new("Total",         l => (l.Quantite * l.PrixUnitaireEstime).ToString("N0"), true)
        };
        var lignes = p.Lignes.OrderBy(l => l.Id).ToList();

        // Une colonne « Remise » seulement quand une ligne en a une : prix avant remise − %.
        if (lignes.Any(l => l.RemisePourcent > 0))
            cols.Insert(4, new ColonneExport<PrevisionLigne>("Remise", l => l.RemisePourcent > 0
                ? $"{(l.PrixAvantRemise ?? l.PrixUnitaireEstime):#,0.##} − {Remise.Libelle(l.RemisePourcent)}" : "", true));
        var titre = $"Prévision {p.Reference}";
        var sousTitre = $"{p.Chantier?.Nom} · {p.DatePrevision:dd/MM/yyyy} · Statut : {p.Statut}";

        var nom = $"Prevision_{p.Reference}".Replace(' ', '_');
        if (format == "excel")
            return File(ExportService.ExcelParRubrique(p.Reference, titre, sousTitre, lignes,
                    l => l.Categorie, l => l.Quantite * l.PrixUnitaireEstime, cols, "Total de la prévision",
                    ETAM.Domain.Common.RubriquesPrevision.Ordre, p.Observation),
                ExportService.MimeExcel, ExportService.NomFichier(nom, "xlsx"));

        return File(ExportService.PdfParRubrique(titre, sousTitre, lignes,
                l => l.Categorie, l => l.Quantite * l.PrixUnitaireEstime, cols, "Total de la prévision",
                ETAM.Domain.Common.RubriquesPrevision.Ordre, p.Observation),
            ExportService.MimePdf, ExportService.NomFichier(nom, "pdf"));
    }

    /// <summary>
    /// Sécurité serveur : si une désignation existe au catalogue, son prix de référence
    /// est imposé — impossible de le modifier depuis le formulaire (protection anti-fraude).
    /// </summary>
    private async Task AppliquerPrixCatalogueAsync(PrevisionCreateDto dto, CancellationToken ct)
    {
        if (dto.Lignes is null || dto.Lignes.Count == 0) return;

        var catalogue = await _uow.Catalogue.Query().AsNoTracking()
            .ToDictionaryAsync(a => a.Designation.Trim().ToLower(), a => a.PrixUnitaire, ct);

        foreach (var l in dto.Lignes)
        {
            // Une prévision s'impute toujours sur le budget Matériel du chantier.
            // Le choix a été retiré des écrans ; on le force aussi ici, pour qu'un
            // formulaire modifié à la main ne puisse pas basculer sur le budget Comptes.
            l.TypeBudget = TypeBudget.Materiel;

            if (string.IsNullOrWhiteSpace(l.Designation)) continue;
            if (catalogue.TryGetValue(l.Designation.Trim().ToLower(), out var prixRef))
                l.PrixUnitaireEstime = prixRef;
        }
    }

    /// <summary>Prévision exécutée d'un chantier dont les travaux ne sont pas encore réceptionnés.</summary>
    private async Task<PrevisionJournaliere?> TrouverPrevisionBloquanteAsync(long chantierId, CancellationToken ct)
        => await _uow.Previsions.Query().AsNoTracking()
            .Where(p => p.ChantierId == chantierId &&
                        (p.Statut == StatutPrevision.Executee || p.Statut == StatutPrevision.RapportSoumis))
            .OrderByDescending(p => p.DatePrevision)
            .FirstOrDefaultAsync(ct);

    // --- Compte rendu des travaux (chef) puis réception par l'Administrateur ---

    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(30 * 1024 * 1024)]
    public async Task<IActionResult> SoumettreRapport(
        long id, string rapport,
        List<IFormFile>? factures, string? numeroPiece, string? emetteur, decimal? montantFacture,
        CancellationToken ct)
    {
        var prev = await _uow.Previsions.GetByIdAsync(id, ct);

        var affecteRapport = await ChantierAffecteAsync();
        if (prev is not null && affecteRapport is > 0 && prev.ChantierId != affecteRapport) return Forbid();
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevision.Executee)
        {
            TempData["Error"] = "Seule une prévision exécutée peut faire l'objet d'un compte rendu.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (string.IsNullOrWhiteSpace(rapport))
        {
            TempData["Error"] = "Décrivez les travaux réalisés.";
            return RedirectToAction(nameof(Details), new { id });
        }

        prev.RapportRealisation = rapport;
        prev.DateRapport = DateTime.UtcNow;
        prev.Statut = StatutPrevision.RapportSoumis;
        prev.MotifRefusRapport = null;
        _uow.Previsions.Update(prev);

        // Les factures partent avec le compte rendu, dans le même envoi.
        var refusees = new List<string>();
        var ajoutees = 0;

        foreach (var fichier in factures ?? new List<IFormFile>())
        {
            if (fichier.Length == 0) continue;

            if (fichier.Length > 5 * 1024 * 1024)
            {
                refusees.Add($"{fichier.FileName} (plus de 5 Mo)");
                continue;
            }

            var type = (fichier.ContentType ?? string.Empty).ToLowerInvariant();
            if (!type.StartsWith("image/") && type != "application/pdf")
            {
                refusees.Add($"{fichier.FileName} (photo ou PDF uniquement)");
                continue;
            }

            using var flux = new MemoryStream();
            await fichier.CopyToAsync(flux, ct);

            await _uow.PiecesJointes.AddAsync(new PieceJointe
            {
                PrevisionJournaliereId = prev.Id,
                NomFichier = Path.GetFileName(fichier.FileName),
                TypeMime = type,
                Taille = fichier.Length,
                Contenu = flux.ToArray(),
                NumeroPiece = numeroPiece,
                Emetteur = emetteur,
                MontantFacture = montantFacture,
                DateAjout = DateTime.UtcNow,
                AjouteParId = _currentUser.UserId
            }, ct);

            ajoutees++;
        }

        await _uow.SaveChangesAsync(ct);

        TempData["Success"] = ajoutees switch
        {
            0 => "Compte rendu envoyé à l'Administrateur pour réception.",
            1 => "Compte rendu et 1 facture envoyés à l'Administrateur.",
            _ => $"Compte rendu et {ajoutees} factures envoyés à l'Administrateur."
        };

        if (refusees.Count > 0)
            TempData["Error"] = "Fichiers non joints : " + string.Join(" ; ", refusees);

        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReceptionnerTravaux(long id, CancellationToken ct)
    {
        var prev = await _uow.Previsions.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevision.RapportSoumis)
        {
            TempData["Error"] = "Aucun compte rendu en attente de réception.";
            return RedirectToAction(nameof(Details), new { id });
        }

        prev.Statut = StatutPrevision.Cloturee;
        prev.RapportValideParId = User.Identity?.Name;
        prev.DateValidationRapport = DateTime.UtcNow;
        _uow.Previsions.Update(prev);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Travaux réceptionnés. Une nouvelle prévision peut être demandée pour ce chantier.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefuserRapport(long id, string motif, CancellationToken ct)
    {
        var prev = await _uow.Previsions.GetByIdAsync(id, ct);
        if (prev is null) return NotFound();
        if (prev.Statut != StatutPrevision.RapportSoumis)
        {
            TempData["Error"] = "Aucun compte rendu en attente.";
            return RedirectToAction(nameof(Details), new { id });
        }

        prev.Statut = StatutPrevision.Executee; // renvoyé au chef pour correction
        prev.MotifRefusRapport = motif;
        _uow.Previsions.Update(prev);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Compte rendu renvoyé au chef de chantier.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // --- Modification d'une prévision non encore validée par l'Administrateur ---
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpGet]
    public async Task<IActionResult> Edit(long id, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query().AsNoTracking()
            .Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        // L'Administrateur peut corriger une prévision déjà validée ou exécutée tant
        // qu'aucun argent n'a été distribué : il doit pouvoir changer d'avis.
        if (!p.EstModifiable && !(User.IsInRole("Administrateur") && p.ReversibleParAdministrateur))
        {
            TempData["Error"] = p.MontantDecaisse > 0
                ? $"Cette prévision a déjà donné lieu à {p.MontantDecaisse:N0} Ar de sorties d'argent : elle n'est plus modifiable."
                : "Cette prévision est validée par l'Administrateur : elle n'est plus modifiable.";
            return RedirectToAction(nameof(Details), new { id });
        }

        ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
        await ChargerDettesAsync(ct);
        await ChargerCatalogueAsync(ct);
        await ChargerPostesGlobauxAsync(ct, id);
        ViewBag.PrevId = id;
        var dto = new PrevisionCreateDto
        {
            ChantierId = p.ChantierId,
            DatePrevision = p.DatePrevision,
            Observation = p.Observation,
            Lignes = p.Lignes.Select(l => new PrevisionLigneCreateDto
            {
                Designation = l.Designation, Categorie = l.Categorie, Unite = l.Unite, TypeBudget = l.TypeBudget,
                MateriauId = l.MateriauId, DetteFournisseurId = l.DetteFournisseurId,
                PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
                Quantite = l.Quantite, PrixUnitaireEstime = l.PrixAvantRemise ?? l.PrixUnitaireEstime,
                RemisePourcent = l.RemisePourcent, Stocke = l.Stocke, Observation = l.Observation
            }).ToList()
        };
        return View(dto);
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, PrevisionCreateDto dto, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query()
            .Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!p.EstModifiable && !(User.IsInRole("Administrateur") && p.ReversibleParAdministrateur))
        {
            TempData["Error"] = "Cette prévision n'est plus modifiable.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (dto.Lignes is null || dto.Lignes.Count == 0)
            ModelState.AddModelError(string.Empty, "Ajoutez au moins une ligne.");

        // Le chantier ne se change plus une fois la prévision partie en validation :
        // la Finance a donné son accord POUR UN CHANTIER. Laisser le basculer ensuite,
        // c'est faire partir l'argent ailleurs que là où il a été approuvé.
        if (p.Statut != StatutPrevision.Brouillon && dto.ChantierId != p.ChantierId)
            ModelState.AddModelError(nameof(PrevisionCreateDto.ChantierId),
                "Le chantier ne peut plus être changé : cette prévision est déjà en cours de validation. "
                + "Refusez-la et créez-en une nouvelle sur le bon chantier.");

        if (!ModelState.IsValid)
        {
            ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
            await ChargerDettesAsync(ct);
            await ChargerCatalogueAsync(ct);
            await ChargerPostesGlobauxAsync(ct, id);
            ViewBag.PrevId = id;
            return View(dto);
        }

        await AppliquerPrixCatalogueAsync(dto, ct);
        await RattacherPostesAsync(dto, ct);

        VerifierLignes(dto);
        if (!ModelState.IsValid)
        {
            ViewBag.Chantiers = await _referenceData.ObtenirChantiersAsync(ct);
            await ChargerDettesAsync(ct);
            await ChargerCatalogueAsync(ct);
            await ChargerPostesGlobauxAsync(ct, id);
            ViewBag.PrevId = id;
            return View(dto);
        }

        p.ChantierId = dto.ChantierId;
        p.DatePrevision = dto.DatePrevision;
        p.Observation = dto.Observation;

        foreach (var ancienne in p.Lignes.ToList())
            _uow.PrevisionLignes.Remove(ancienne);
        p.Lignes = dto.Lignes.Select(l => new ETAM.Domain.Entities.PrevisionLigne
        {
            Designation = l.Designation, Categorie = l.Categorie, Unite = l.Unite, TypeBudget = l.TypeBudget,
            MateriauId = l.MateriauId, DetteFournisseurId = l.DetteFournisseurId,
            PrevisionGlobaleLigneId = l.PrevisionGlobaleLigneId,
            Quantite = l.Quantite, PrixUnitaireEstime = Remise.Net(l.PrixUnitaireEstime, l.RemisePourcent),
            RemisePourcent = Remise.Borner(l.RemisePourcent),
            Stocke = l.Stocke,
            PrixAvantRemise = Remise.Avant(l.PrixUnitaireEstime, l.RemisePourcent),
            Observation = l.Observation
        }).ToList();

        _uow.Previsions.Update(p);
        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = "Prévision modifiée.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Soumettre(long id, CancellationToken ct)
        => Retour(await _service.SoumettreAsync(id, ct));

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ValiderRf(long id, CancellationToken ct)
        => Retour(await _service.ValiderResponsableFinancierAsync(id, ct));

    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ValiderAdmin(long id, CancellationToken ct)
        => Retour(await _service.ValiderAdministrateurAsync(id, ct));

    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Executer(long id, bool utiliserReserve, CancellationToken ct)
    {
        // Articles du stock avant l'exécution : ceux qui apparaissent ensuite ont été créés par elle.
        var chantierPrev = await _uow.Previsions.Query().AsNoTracking()
            .Where(x => x.Id == id).Select(x => (long?)x.ChantierId).FirstOrDefaultAsync(ct);
        var articlesAvant = chantierPrev is long cp
            ? (await _uow.Materiaux.Query().AsNoTracking().Where(m => m.ChantierId == cp)
                .Select(m => m.Id).ToListAsync(ct)).ToHashSet()
            : new HashSet<long>();

        var resultat = await _service.ExecuterAsync(id, utiliserReserve, ct);
        if (!resultat.Succeeded) return Retour(resultat);

        // Dire tout de suite ce qui est entré en stock — et surtout ce qui n'y est PAS
        // entré, et pourquoi (unité différente, article absent du stock...). Avant, une
        // ligne ignorée l'était en silence et on croyait à un oubli du logiciel.
        var p = await _uow.Previsions.Query().AsNoTracking()
            .Include(x => x.Lignes).FirstOrDefaultAsync(x => x.Id == id, ct);
        var materiaux = p is null ? new List<Materiau>() : await _uow.Materiaux.Query().AsNoTracking()
            .Where(m => m.ChantierId == p.ChantierId).ToListAsync(ct);

        var postes = p?.Lignes.Where(l => l.PrevisionGlobaleLigneId.HasValue)
            .Select(l => l.PrevisionGlobaleLigneId!.Value).Distinct().ToList() ?? new List<long>();
        var horsStock = (await _uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(g => postes.Contains(g.Id) && !g.Stocke).Select(g => g.Id).ToListAsync(ct)).ToHashSet();

        var entres = new List<string>();
        var nonEntres = new List<string>();
        foreach (var l in p?.Lignes.Where(l => l.Quantite > 0) ?? Enumerable.Empty<PrevisionLigne>())
        {
            var stocke = l.Stocke && !(l.PrevisionGlobaleLigneId is long pg && horsStock.Contains(pg));
            var r = CorrespondanceStock.Trouver(l.Categorie, l.Designation, l.Unite, l.MateriauId, materiaux, stocke);
            if (r.Raison == CorrespondanceStock.Raison.Trouve && r.Materiau is not null)
                entres.Add($"{r.Materiau.Designation} +{l.Quantite:#,0.###} {r.Materiau.Unite}"
                           + (articlesAvant.Contains(r.Materiau.Id) ? "" : " (nouvel article créé)"));
            else if (r.Raison is CorrespondanceStock.Raison.UniteDifferente or CorrespondanceStock.Raison.Ambigu
                     || (r.Raison == CorrespondanceStock.Raison.AbsentDuStock
                         && Texte.Identiques(l.Categorie, RubriquesPrevision.Approvisionnement)))
                nonEntres.Add(CorrespondanceStock.Expliquer(r, l.Designation, l.Unite));
        }

        TempData["Success"] = "Prévision exécutée."
            + (entres.Count > 0 ? " Entré en stock : " + string.Join(" ; ", entres) + "." : "");
        if (nonEntres.Count > 0)
            TempData["Error"] = "Non entré en stock (à saisir par le magasinier ou à corriger) : "
                                + string.Join(" ; ", nonEntres) + ".";
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Refuser(long id, string motif, CancellationToken ct)
    {
        // Le Correspondant ne refuse plus une prévision qu'il a lui-même validée : elle
        // est entre les mains de l'Administrateur. Contrôlé ici, pas seulement à l'écran.
        if (!User.IsInRole("Administrateur"))
        {
            var statut = await _uow.Previsions.Query().AsNoTracking()
                .Where(p => p.Id == id).Select(p => (StatutPrevision?)p.Statut).FirstOrDefaultAsync(ct);
            if (statut is not (StatutPrevision.Brouillon or StatutPrevision.Soumise))
            {
                TempData["Error"] = "Cette prévision attend la décision de l'Administrateur : vous ne pouvez plus la refuser.";
                return RedirectToAction(nameof(Details), new { id });
            }
        }
        return Retour(await _service.RefuserAsync(id, motif ?? "Non précisé", ct));
    }

    /// <summary>
    /// Supprime une prévision journalière. Réservé à l'Administrateur, et seulement
    /// tant qu'aucun argent n'a été distribué.
    ///
    /// Si la prévision avait été exécutée, l'argent était sorti de la banque : on
    /// recrédite le compte et on annule le retrait, sinon le solde resterait faux.
    /// On détache aussi la prévision suivante qui aurait repris son reliquat, pour ne
    /// pas casser la chaîne des reports.
    /// </summary>
    [Authorize(Roles = "Administrateur")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Supprimer(long id, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query()
            .Include(x => x.Lignes)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        if (!p.ReversibleParAdministrateur)
        {
            TempData["Error"] =
                $"Impossible de supprimer : {p.MontantDecaisse:N0} Ar ont déjà été distribués sur cette journée. " +
                "Une prévision qui a servi ne se supprime pas, elle se clôture.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var reference = p.Reference;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            // 1) Rendre l'argent à la banque si la prévision avait été exécutée.
            if (p.Statut == StatutPrevision.Executee || p.Statut == StatutPrevision.RapportSoumis)
            {
                var retrait = await _uow.MouvementsBancaires.Query()
                    .FirstOrDefaultAsync(m => m.ChantierId == p.ChantierId
                                           && m.Type == TypeMouvementBancaire.Retrait
                                           && m.Motif != null && m.Motif.Contains(reference), ct);
                if (retrait is not null)
                {
                    var compte = await _uow.ComptesBancaires.GetByIdAsync(retrait.CompteBancaireId, ct);
                    if (compte is not null)
                    {
                        compte.Solde += retrait.Montant;
                        _uow.ComptesBancaires.Update(compte);
                    }
                    _uow.MouvementsBancaires.Remove(retrait);
                }
            }

            // 1 bis) Retirer du stock ce que l'exécution y avait fait entrer.
            var motifEntree = ETAM.Application.Services.PrevisionService.MotifEntreeStock(reference);
            var entrees = await _uow.MouvementsMateriau.Query()
                .Where(m => m.Motif == motifEntree && m.QuantiteEntree > 0)
                .ToListAsync(ct);
            foreach (var e in entrees)
            {
                var mat = await _uow.Materiaux.GetByIdAsync(e.MateriauxId, ct);
                if (mat is not null)
                {
                    mat.QuantiteRecue -= e.QuantiteEntree;
                    _uow.Materiaux.Update(mat);
                }
                _uow.MouvementsMateriau.Remove(e);
            }

            // 2) Ne pas laisser la journée suivante pointer dans le vide.
            var suivante = await _uow.Previsions.Query()
                .FirstOrDefaultAsync(x => x.PrevisionPrecedenteId == p.Id, ct);
            if (suivante is not null)
            {
                suivante.PrevisionPrecedenteId = null;
                suivante.ReportVeille = 0;
                _uow.Previsions.Update(suivante);
            }

            // 3) Les lignes, puis la prévision.
            foreach (var l in p.Lignes.Where(l => !l.IsDeleted))
                _uow.PrevisionLignes.Remove(l);
            _uow.Previsions.Remove(p);

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitAsync(ct);

            TempData["Success"] = $"Prévision {reference} supprimée.";
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            await _uow.RollbackAsync(ct);
            TempData["Error"] = "La suppression a échoué : " + ex.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    // ===== Les deux feuilles que l'entreprise sort chaque jour =====

    /// <summary>
    /// La commande d'un chantier, au format de la feuille papier : groupée par
    /// catégorie, avec un sous-total par catégorie et les emplacements de signature.
    /// </summary>
    public async Task<IActionResult> Commande(long id, string format, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query().AsNoTracking()
            .Include(x => x.Chantier)
            .Include(x => x.Lignes)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();

        // Numéro de commande : rang de cette prévision dans le mois, pour ce chantier.
        var debutMois = new DateTime(p.DatePrevision.Year, p.DatePrevision.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var numero = await _uow.Previsions.Query().AsNoTracking()
            .CountAsync(x => x.ChantierId == p.ChantierId
                             && x.DatePrevision >= debutMois
                             && x.DatePrevision <= p.DatePrevision
                             && x.Statut != StatutPrevision.Refusee, ct);
        if (numero < 1) numero = 1;

        var nom = $"Commande-{p.Chantier?.Code}-{p.DatePrevision:yyyyMMdd}";

        if (string.Equals(format, "excel", StringComparison.OrdinalIgnoreCase))
            return File(FeuillesJournalieres.CommandeExcel(p, numero),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", nom + ".xlsx");

        return File(FeuillesJournalieres.CommandePdf(p, numero), "application/pdf", nom + ".pdf");
    }

    /// <summary>
    /// Le récapitulatif de la journée : une ligne par chantier, avec le total à
    /// sortir de la banque. C'est la feuille que la direction vise avant le retrait.
    /// </summary>
    public async Task<IActionResult> Recap(DateTime? date, string? format, CancellationToken ct)
    {
        var jour = (date ?? DateTime.UtcNow).Date;
        var debut = DateTime.SpecifyKind(jour, DateTimeKind.Utc);
        var fin = debut.AddDays(1).AddTicks(-1);

        // On ramène les prévisions à plat puis on regroupe en mémoire.
        // Un GroupBy contenant une somme sur une collection liée (les lignes) n'est
        // pas traduisible en SQL par EF Core : la page tombait en erreur.
        var brut = await _uow.Previsions.Query().AsNoTracking()
            .Where(p => p.DatePrevision >= debut && p.DatePrevision <= fin
                        && p.Statut != StatutPrevision.Refusee
                        && p.Statut != StatutPrevision.Brouillon)
            .Select(p => new
            {
                Chantier = p.Chantier.Nom,
                Montant = p.Lignes.Where(l => !l.IsDeleted)
                                  .Sum(l => l.Quantite * l.PrixUnitaireEstime)
            })
            .ToListAsync(ct);

        var lignes = brut
            .GroupBy(x => x.Chantier)
            .Select(g => new LigneRecap(g.Key, g.Sum(x => x.Montant), true))
            .OrderBy(x => x.Libelle)
            .ToList();

        // Les autres sorties de la journée, saisies à la main : DAF chauffeur,
        // carte rose, avance compresseur, chambre d'hôtel, matériaux divers...
        // Elles n'appartiennent à aucun chantier mais partent le même jour.
        var autres = await _uow.AutresDepensesJour.Query().AsNoTracking()
            .Where(a => a.Date >= debut && a.Date <= fin)
            .OrderBy(a => a.Ordre).ThenBy(a => a.Id)
            .Select(a => new LigneRecap(a.Libelle, a.Montant, false))
            .ToListAsync(ct);

        lignes.AddRange(autres);

        if (string.Equals(format, "excel", StringComparison.OrdinalIgnoreCase))
            return File(FeuillesJournalieres.RecapExcel(jour, lignes),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Recap-{jour:yyyyMMdd}.xlsx");

        if (string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase))
            return File(FeuillesJournalieres.RecapPdf(jour, lignes), "application/pdf",
                $"Recap-{jour:yyyyMMdd}.pdf");

        ViewBag.Date = jour;

        // Les lignes libres sont renvoyées avec leur identifiant, pour permettre
        // de les retirer depuis l'écran.
        ViewBag.LignesLibres = await _uow.AutresDepensesJour.Query().AsNoTracking()
            .Where(a => a.Date >= debut && a.Date <= fin)
            .OrderBy(a => a.Ordre).ThenBy(a => a.Id)
            .ToListAsync(ct);

        return View(lignes);
    }

    /// <summary>Ajoute une sortie du jour qui ne dépend d'aucun chantier.</summary>
    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AjouterAutreDepense(
        DateTime date, string libelle, decimal montant, string? observation, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(libelle) || montant <= 0)
        {
            TempData["Error"] = "Indiquez un libellé et un montant supérieur à zéro.";
            return RedirectToAction(nameof(Recap), new { date = date.ToString("yyyy-MM-dd") });
        }

        var jour = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);

        var dernierOrdre = await _uow.AutresDepensesJour.Query().AsNoTracking()
            .Where(a => a.Date == jour)
            .MaxAsync(a => (int?)a.Ordre, ct) ?? 0;

        await _uow.AutresDepensesJour.AddAsync(new AutreDepenseJour
        {
            Date = jour,
            Libelle = libelle.Trim(),
            Montant = montant,
            Observation = observation,
            Ordre = dernierOrdre + 1
        }, ct);

        await _uow.SaveChangesAsync(ct);
        TempData["Success"] = $"{libelle.Trim()} ajouté au récapitulatif.";
        return RedirectToAction(nameof(Recap), new { date = jour.ToString("yyyy-MM-dd") });
    }

    [Authorize(Roles = "Administrateur,Correspondant")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RetirerAutreDepense(long id, CancellationToken ct)
    {
        var ligne = await _uow.AutresDepensesJour.GetByIdAsync(id, ct);
        if (ligne is null) return NotFound();

        var jour = ligne.Date;
        ligne.IsDeleted = true;
        _uow.AutresDepensesJour.Update(ligne);
        await _uow.SaveChangesAsync(ct);

        TempData["Success"] = "Ligne retirée.";
        return RedirectToAction(nameof(Recap), new { date = jour.ToString("yyyy-MM-dd") });
    }

    /// <summary>Accusé de réception imprimable, à faire signer et à classer.</summary>
    public async Task<IActionResult> AccuseRecu(long id, CancellationToken ct)
    {
        var p = await _uow.Previsions.Query().AsNoTracking()
            .Include(x => x.Chantier)
            .Include(x => x.Lignes)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!p.DateAccuseReception.HasValue)
        {
            TempData["Error"] = "La réception de cette enveloppe n'a pas encore été signée.";
            return RedirectToAction(nameof(Details), new { id });
        }
        return View(p);
    }

    /// <summary>
    /// Le chef de chantier atteste avoir reçu l'argent de la journée.
    /// Tant que ce n'est pas signé, aucun décaissement n'est possible.
    /// </summary>
    [Authorize(Roles = "Administrateur,Correspondant,Chef de chantier")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AccuserReception(long id, string nomSignataire, CancellationToken ct)
    {
        var r = await _service.AccuserReceptionAsync(id, nomSignataire ?? string.Empty, ct);
        if (r.Succeeded) TempData["Success"] = "Réception signée. Les décaissements sont maintenant possibles.";
        else TempData["Error"] = r.Error;
        return RedirectToAction(nameof(Details), new { id });
    }

    private IActionResult Retour(ETAM.Application.Common.Models.Result r)
    {
        if (r.Succeeded) TempData["Success"] = "Opération effectuée.";
        else TempData["Error"] = r.Error;
        return RedirectToAction(nameof(Index));
    }
}
