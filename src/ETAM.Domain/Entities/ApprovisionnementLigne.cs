using ETAM.Domain.Common;
using ETAM.Domain.Enums;

namespace ETAM.Domain.Entities;

/// <summary>
/// Ligne d'un bon d'approvisionnement. Sa structure reflète celle d'une ligne
/// de prévision : le type de budget (Compte / Matériel) est défini par ligne,
/// ce qui déterminera l'impact lors de l'exécution de la prévision générée.
/// </summary>
public class ApprovisionnementLigne : BaseEntity
{
    public long ApprovisionnementId { get; set; }
    public Approvisionnement Approvisionnement { get; set; } = null!;

    public string Designation { get; set; } = null!;
    public string Categorie { get; set; } = null!;
    public TypeBudget TypeBudget { get; set; }

    public long? MateriauId { get; set; }
    public Materiau? Materiau { get; set; }

    /// <summary>Dette fournisseur ciblée (ligne de remboursement de dette).</summary>
    public long? DetteFournisseurId { get; set; }
    public DetteFournisseur? DetteFournisseur { get; set; }

    /// <summary>Unité de la quantité (m³, sac, jour...), comme dans le plan du projet.</summary>
    public string? Unite { get; set; }

    /// <summary>
    /// Article du plan du projet visé par la demande. Reporté sur la prévision réelle
    /// créée à la validation, pour que la demande consomme le bon poste.
    /// </summary>
    public long? PrevisionGlobaleLigneId { get; set; }

    public decimal Quantite { get; set; }
    public decimal PrixUnitaireEstime { get; set; }

    /// <summary>Remise fournisseur en % (0 = aucune). Le prix unitaire est le prix NET.</summary>
    public decimal RemisePourcent { get; set; }

    /// <summary>Prix unitaire avant remise ; null sans remise.</summary>
    public decimal? PrixAvantRemise { get; set; }

    /// <summary>
    /// Matériau suivi en stock (rubrique Approvisionnement). Décoché pour ce qui n'a pas
    /// de stock (consommé aussitôt) : pas d'entrée, ni de création d'article, à l'exécution.
    /// </summary>
    public bool Stocke { get; set; } = true;
    public string? Observation { get; set; }

    public decimal Total => Quantite * PrixUnitaireEstime;
}
