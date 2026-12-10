using System.Security.Claims;
using ETAM.Domain.Common;
using ETAM.Domain.Entities;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Services;

/// <summary>Une mise à jour du plan du projet, telle que l'écran l'affiche.</summary>
public sealed record MiseAJourPlan(long PlanId, DateTime Date, string Auteur, string Titre, List<string> Details);

/// <summary>
/// Petit historique des mises à jour de chaque plan du projet : création, modification
/// (ligne par ligne), soumission, validations, refus, mise en banque, stock.
///
/// Rangé dans le journal d'audit (module « Plan du projet ») sous le nom
/// <see cref="Entite"/>, avec l'identifiant du plan : il n'a pas besoin de table à lui.
/// </summary>
public static class JournalPlan
{
    public const string Entite = "Mise à jour du plan du projet";

    /// <summary>Ajoute une entrée. N'enregistre pas : l'appelant fait SaveChangesAsync.</summary>
    public static Task NoterAsync(IUnitOfWork uow, ClaimsPrincipal user, PrevisionGlobale plan,
        string titre, IEnumerable<string>? details, CancellationToken ct)
    {
        var lignes = details?.Where(d => !string.IsNullOrWhiteSpace(d)).ToList() ?? new List<string>();
        var texte = string.Join("\n", new[] { titre }.Concat(lignes));
        if (texte.Length > 3900) texte = texte[..3900] + "…";
        var nom = user.Identity?.Name ?? "système";
        var maintenant = DateTime.UtcNow;

        return uow.AuditLogs.AddAsync(new AuditLog
        {
            Action = TypeActionAudit.Modification,
            Entite = Entite,
            CleEntite = plan.Id.ToString(),
            UtilisateurId = user.FindFirstValue(ClaimTypes.NameIdentifier),
            UtilisateurNom = nom,
            NouvelleValeur = $"{plan.Reference} — {texte}",
            DateAction = maintenant,
            CreatedAt = maintenant,
            CreatedBy = nom
        }, ct);
    }

    /// <summary>Dernières mises à jour, des plans donnés (ou de tous), les plus récentes d'abord.</summary>
    public static async Task<List<MiseAJourPlan>> ListerAsync(IUnitOfWork uow, IEnumerable<long>? planIds,
        int max, CancellationToken ct)
    {
        var q = uow.AuditLogs.Query().AsNoTracking().Where(a => a.Entite == Entite);
        if (planIds is not null)
        {
            var cles = planIds.Select(i => i.ToString()).ToList();
            q = q.Where(a => a.CleEntite != null && cles.Contains(a.CleEntite));
        }

        var brut = await q.OrderByDescending(a => a.DateAction).ThenByDescending(a => a.Id)
            .Take(max).ToListAsync(ct);

        return brut.Select(a =>
        {
            var texte = a.NouvelleValeur ?? "";
            // « REF — titre\ndétail\ndétail » : la référence est déjà connue de l'écran.
            var tiret = texte.IndexOf(" — ", StringComparison.Ordinal);
            if (tiret >= 0) texte = texte[(tiret + 3)..];
            var parts = texte.Split('\n');
            return new MiseAJourPlan(
                long.TryParse(a.CleEntite, out var id) ? id : 0,
                a.DateAction, a.UtilisateurNom ?? "—", parts[0], parts.Skip(1).ToList());
        }).ToList();
    }

    /// <summary>Retire les détails chiffrés pour qui ne voit pas les montants.</summary>
    public static IEnumerable<string> DetailsVisibles(MiseAJourPlan m, bool voitMontants) =>
        m.Details
            .Where(d => voitMontants || !d.StartsWith(ResumePlan.MarqueMontant, StringComparison.Ordinal))
            .Select(d => d.StartsWith(ResumePlan.MarqueMontant, StringComparison.Ordinal) ? d[ResumePlan.MarqueMontant.Length..] : d);
}
