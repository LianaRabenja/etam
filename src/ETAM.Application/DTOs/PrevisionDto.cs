using System.ComponentModel.DataAnnotations;
using ETAM.Domain.Enums;

namespace ETAM.Application.DTOs;

public class PrevisionDto
{
    public long Id { get; set; }
    public long ChantierId { get; set; }
    public string? ChantierNom { get; set; }
    public DateTime DatePrevision { get; set; }
    public string Reference { get; set; } = null!;
    public StatutPrevision Statut { get; set; }
    public decimal Total { get; set; }
    public string? Observation { get; set; }
    public List<PrevisionLigneDto> Lignes { get; set; } = new();
}

public class PrevisionLigneDto
{
    public long Id { get; set; }
    public string Designation { get; set; } = null!;
    public string Categorie { get; set; } = null!;
    public TypeBudget TypeBudget { get; set; }
    public long? MateriauId { get; set; }
    public decimal Quantite { get; set; }
    public decimal PrixUnitaireEstime { get; set; }
    public decimal Total { get; set; }
    public string? Observation { get; set; }
}

public class PrevisionCreateDto
{
    [Range(1, long.MaxValue, ErrorMessage = "Choisissez le chantier.")]
    public long ChantierId { get; set; }

    [Required(ErrorMessage = "La date de la journée est obligatoire.")]
    public DateTime DatePrevision { get; set; } = DateTime.UtcNow;

    [StringLength(1000)]
    public string? Observation { get; set; }

    public List<PrevisionLigneCreateDto> Lignes { get; set; } = new();
}

// Comme pour le chantier : sans [Required] explicite, une ligne sans désignation
// passe la validation et se retrouve en base avec un libellé vide, impossible à
// relire plus tard. Les montants, eux, sont contrôlés dans le contrôleur — APRÈS
// que le prix du catalogue a été appliqué, sinon une ligne qui attend son prix
// du catalogue serait refusée avant même de l'avoir reçu.
public class PrevisionLigneCreateDto : ILigneSaisie
{
    [Required(ErrorMessage = "Chaque ligne doit avoir une désignation.")]
    [StringLength(150)]
    public string Designation { get; set; } = null!;

    /// <summary>Rubrique de la ligne (Approvisionnement, Matériel et engin...), comme dans le plan du projet.</summary>
    [Required(ErrorMessage = "Chaque ligne doit avoir une rubrique.")]
    [StringLength(80)]
    public string Categorie { get; set; } = null!;

    [StringLength(20, ErrorMessage = "L'unité ne doit pas dépasser 20 caractères.")]
    public string? Unite { get; set; }

    public TypeBudget TypeBudget { get; set; }
    public long? MateriauId { get; set; }
    public long? DetteFournisseurId { get; set; }

    /// <summary>Poste de la prévision globale sur lequel cette dépense est imputée.</summary>
    public long? PrevisionGlobaleLigneId { get; set; }

    public decimal Quantite { get; set; }
    public decimal PrixUnitaireEstime { get; set; }

    /// <summary>Remise en % ; le prix saisi est le prix AVANT remise.</summary>
    public decimal RemisePourcent { get; set; }

    /// <summary>Case « En stock » de la ligne (rubrique Approvisionnement).</summary>
    public bool Stocke { get; set; } = true;

    [StringLength(500)]
    public string? Observation { get; set; }
}

/// <summary>
/// Poste de la prévision globale proposé à la saisie : enveloppe prévue,
/// montant déjà consommé et reste disponible.
/// </summary>
public class PosteGlobalDto
{
    public long Id { get; set; }
    public long ChantierId { get; set; }
    public string Rubrique { get; set; } = null!;
    public string Designation { get; set; } = null!;
    public string? Unite { get; set; }
    public decimal PrixUnitaire { get; set; }
    public decimal QuantitePrevue { get; set; }
    public decimal QuantitePrise { get; set; }

    /// <summary>Quantité déjà demandée mais pas encore validée (demandes, prévisions en cours).</summary>
    public decimal QuantiteEnCours { get; set; }
    public decimal Enveloppe { get; set; }
    public decimal Consomme { get; set; }
    public decimal Reste => Enveloppe - Consomme;
}

/// <summary>
/// Rubrique du plan d'un chantier proposée à la saisie : prévu, déjà pris
/// (postes et lignes hors plan confondus) et reste.
/// </summary>
public class RubriqueResteDto
{
    public long ChantierId { get; set; }
    public string Rubrique { get; set; } = null!;
    public decimal Prevu { get; set; }
    public decimal Consomme { get; set; }
    public decimal Reste => Prevu - Consomme;
}
