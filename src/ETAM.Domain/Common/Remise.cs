namespace ETAM.Domain.Common;

/// <summary>
/// Remise fournisseur sur une ligne (plan du projet, prévision, demande de chantier).
///
/// La ligne garde le prix NET dans son prix unitaire : c'est lui que tous les totaux,
/// restes, alertes et décaissements utilisent. Le prix avant remise et le pourcentage
/// sont gardés à côté, pour l'affichage (« 20 833,33 − 10 % »).
/// </summary>
public static class Remise
{
    /// <summary>Pourcentage ramené entre 0 et 100.</summary>
    public static decimal Borner(decimal pourcent) => Math.Clamp(pourcent, 0m, 100m);

    /// <summary>Prix unitaire après remise, arrondi au centime.</summary>
    public static decimal Net(decimal prixAvantRemise, decimal pourcent)
    {
        var p = Borner(pourcent);
        return p <= 0 ? prixAvantRemise
            : Math.Round(prixAvantRemise * (1m - p / 100m), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Prix avant remise à garder : null quand il n'y a pas de remise.</summary>
    public static decimal? Avant(decimal prixAvantRemise, decimal pourcent) =>
        Borner(pourcent) > 0 ? prixAvantRemise : null;

    /// <summary>Économie sur une ligne : quantité × (prix avant − prix net).</summary>
    public static decimal Economie(decimal quantite, decimal? prixAvantRemise, decimal prixNet) =>
        prixAvantRemise is decimal avant && avant > prixNet ? quantite * (avant - prixNet) : 0m;

    /// <summary>« 10 % » ou « 12,5 % ».</summary>
    public static string Libelle(decimal pourcent) => $"{pourcent:0.##} %";
}
