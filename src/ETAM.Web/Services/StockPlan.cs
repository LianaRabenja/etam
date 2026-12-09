using ETAM.Domain.Common;
using ETAM.Domain.Enums;
using ETAM.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace ETAM.Web.Services;

/// <summary>Article du stock tel que le formulaire de saisie en a besoin.</summary>
public sealed record ArticleStockVue(long Id, long ChantierId, string Designation, string Unite);

/// <summary>
/// Lien entre le plan du projet et le stock du chantier :
/// - création / mise à jour des articles du stock à partir du plan validé ;
/// - liste des articles, pour que les formulaires de prévision et de demande
///   annoncent, ligne par ligne, l'article qui recevra l'entrée en stock.
/// </summary>
public static class StockPlan
{
    /// <summary>
    /// Aligne le stock du chantier sur ses plans actifs (validés ou mis en banque).
    /// N'enregistre pas : l'appelant fait SaveChangesAsync.
    /// </summary>
    public static async Task<StockDepuisPlan.Bilan> SynchroniserAsync(IUnitOfWork uow, long chantierId, CancellationToken ct)
    {
        var lignes = await uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(l => l.PrevisionGlobale.ChantierId == chantierId
                        && (l.PrevisionGlobale.Statut == StatutPrevisionGlobale.ValideeAdministrateur
                            || l.PrevisionGlobale.Statut == StatutPrevisionGlobale.MiseEnBanque))
            .OrderBy(l => l.PrevisionGlobaleId).ThenBy(l => l.Id)
            .ToListAsync(ct);

        var materiaux = await uow.Materiaux.Query()
            .Where(m => m.ChantierId == chantierId)
            .ToListAsync(ct);

        var bilan = StockDepuisPlan.Preparer(chantierId, lignes, materiaux);

        foreach (var m in bilan.Crees)
            await uow.Materiaux.AddAsync(m, ct);
        foreach (var b in bilan.Besoins)
            uow.Materiaux.Update(b.Materiau);

        return bilan;
    }

    /// <summary>Message pour l'utilisateur ; null s'il n'y a rien eu à faire.</summary>
    public static string? Resume(StockDepuisPlan.Bilan bilan)
    {
        var parts = new List<string>();
        if (bilan.Crees.Count > 0)
            parts.Add($"{bilan.Crees.Count} article(s) créé(s) dans le stock ("
                      + string.Join(", ", bilan.Crees.Select(m => m.Designation)) + ")");
        if (bilan.Besoins.Count > 0)
            parts.Add($"besoin mis à jour pour {bilan.Besoins.Count} article(s) ("
                      + string.Join(", ", bilan.Besoins.Select(b => $"{b.Materiau.Designation} {b.Ancien:#,0.###} → {b.Nouveau:#,0.###} {b.Materiau.Unite}")) + ")");
        return parts.Count == 0 ? null : "Stock : " + string.Join(" ; ", parts) + ".";
    }

    public static string? ResumeIgnores(StockDepuisPlan.Bilan bilan) =>
        bilan.Ignores.Count == 0
            ? null
            : "Pas ajouté au stock (à corriger dans le plan ou le stock) : " + string.Join(" ; ", bilan.Ignores) + ".";

    /// <summary>Lignes des plans actifs dont la case « Stock » est décochée.</summary>
    public static Task<List<long>> PostesHorsStockAsync(IUnitOfWork uow, long? chantierId, CancellationToken ct)
    {
        var q = uow.PrevisionsGlobalesLignes.Query().AsNoTracking()
            .Where(l => !l.Stocke
                        && (l.PrevisionGlobale.Statut == StatutPrevisionGlobale.ValideeAdministrateur
                            || l.PrevisionGlobale.Statut == StatutPrevisionGlobale.MiseEnBanque));
        if (chantierId is > 0) q = q.Where(l => l.PrevisionGlobale.ChantierId == chantierId);
        return q.Select(l => l.Id).ToListAsync(ct);
    }

    /// <summary>Articles du stock, d'un chantier ou de tous.</summary>
    public static Task<List<ArticleStockVue>> ArticlesAsync(IUnitOfWork uow, long? chantierId, CancellationToken ct)
    {
        var q = uow.Materiaux.Query().AsNoTracking();
        if (chantierId is > 0) q = q.Where(m => m.ChantierId == chantierId);
        return q.OrderBy(m => m.Designation)
            .Select(m => new ArticleStockVue(m.Id, m.ChantierId, m.Designation, m.Unite))
            .ToListAsync(ct);
    }
}
