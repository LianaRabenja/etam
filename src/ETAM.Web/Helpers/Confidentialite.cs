using System.Security.Claims;
using Microsoft.AspNetCore.Html;

namespace ETAM.Web.Helpers;

/// <summary>
/// Les montants sensibles — trésorerie, soldes bancaires, montant du marché, bénéfice,
/// budget du projet, budgets et consommations des chantiers — ne sont visibles que par
/// l'Administrateur. Les autres rôles voient « Réservé à l'Administrateur » à la place.
///
/// Une seule règle, ici, pour que tous les écrans disent la même chose.
/// </summary>
public static class Confidentialite
{
    /// <summary>L'utilisateur peut voir les montants sensibles.</summary>
    public static bool VoitMontants(this ClaimsPrincipal utilisateur) =>
        utilisateur.IsInRole("Administrateur");

    /// <summary>
    /// Budgets d'exécution : ce qui a été fléché vers le budget d'un chantier (ou le
    /// Budget Comptes), ce qui en est dépensé et ce qui reste. Visibles par
    /// l'Administrateur et le Correspondant — mais pas les soldes des comptes.
    /// </summary>
    public static bool VoitBudgetsExecution(this ClaimsPrincipal utilisateur) =>
        utilisateur.IsInRole("Administrateur") || utilisateur.IsInRole("Correspondant");

    /// <summary>Texte affiché à la place d'un montant masqué.</summary>
    public static readonly IHtmlContent Masque = new HtmlString(
        "<span class=\"text-muted fst-italic small\" title=\"Montant visible par l'Administrateur uniquement\">"
        + "<i class=\"fa-solid fa-lock me-1\"></i>Réservé à l'Administrateur</span>");

    /// <summary>Le montant formaté, ou « Réservé à l'Administrateur ».</summary>
    public static IHtmlContent Montant(this ClaimsPrincipal utilisateur, decimal montant, string suffixe = " Ar") =>
        utilisateur.VoitMontants()
            ? new HtmlString(System.Net.WebUtility.HtmlEncode(montant.ToString("N0") + suffixe))
            : Masque;
}
