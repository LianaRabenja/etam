using ETAM.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Controllers;

[Authorize(Roles = "Administrateur")]
public class AuditController : Controller
{
    private readonly IUnitOfWork _uow;

    public AuditController(IUnitOfWork uow) => _uow = uow;

    /// <summary>
    /// Modules du journal : chaque module regroupe les noms d'entités qui le composent.
    /// Les anciens noms techniques (« PrevisionJournaliere »...) sont gardés pour que
    /// les entrées écrites avant les libellés lisibles restent filtrables.
    /// </summary>
    public static readonly Dictionary<string, string[]> Modules = new()
    {
        ["Stock"] = new[] { "Matériau", "Mouvement matériau", "Materiau", "MouvementMateriau" },
        ["Prévision réelle"] = new[] { "Prévision", "Ligne de prévision", "Sortie d'argent", "Pièce jointe",
                                       "PrevisionJournaliere", "PrevisionLigne", "Decaissement", "PieceJointe" },
        ["Plan du projet"] = new[] { "Plan du projet", "Ligne du plan du projet", ETAM.Web.Services.JournalPlan.Entite, "PrevisionGlobale", "PrevisionGlobaleLigne" },
        ["Enveloppe du mois"] = new[] { "Enveloppe du mois", "PrevisionMensuelle", "PrevisionMensuelleLigne" },
        ["Demandes de chantier"] = new[] { "Approvisionnement", "Ligne d'approvisionnement", "ApprovisionnementLigne" },
        ["Banque"] = new[] { "Compte bancaire", "Mouvement bancaire", "CompteBancaire", "MouvementBancaire", "Banque" },
        ["Chantiers"] = new[] { "Chantier" }
    };

    public async Task<IActionResult> Index(string? module, string? utilisateur, DateTime? du, DateTime? au,
        string? recherche, CancellationToken ct)
    {
        var q = _uow.AuditLogs.Query().AsNoTracking();

        if (!string.IsNullOrWhiteSpace(module) && Modules.TryGetValue(module, out var entites))
            q = q.Where(a => a.Entite != null && entites.Contains(a.Entite));
        if (!string.IsNullOrWhiteSpace(utilisateur))
            q = q.Where(a => a.UtilisateurNom == utilisateur);
        if (du.HasValue)
            q = q.Where(a => a.DateAction >= DateTime.SpecifyKind(du.Value.Date, DateTimeKind.Utc).AddHours(-3));
        if (au.HasValue)
            q = q.Where(a => a.DateAction < DateTime.SpecifyKind(au.Value.Date.AddDays(1), DateTimeKind.Utc).AddHours(-3));
        if (!string.IsNullOrWhiteSpace(recherche))
        {
            var motif = $"%{recherche.Trim()}%";
            q = q.Where(a => EF.Functions.ILike(a.NouvelleValeur ?? "", motif)
                          || EF.Functions.ILike(a.AncienneValeur ?? "", motif)
                          || a.CleEntite == recherche.Trim());
        }

        ViewBag.Module = module;
        ViewBag.Utilisateur = utilisateur;
        ViewBag.Du = du;
        ViewBag.Au = au;
        ViewBag.Recherche = recherche;
        ViewBag.Utilisateurs = await _uow.AuditLogs.Query().AsNoTracking()
            .Where(a => a.UtilisateurNom != null)
            .Select(a => a.UtilisateurNom!).Distinct().OrderBy(x => x).ToListAsync(ct);

        var logs = await q.OrderByDescending(a => a.DateAction).Take(1000).ToListAsync(ct);
        return View(logs);
    }
}
