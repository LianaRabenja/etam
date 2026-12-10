using System.ComponentModel.DataAnnotations;
using ETAM.Domain.Enums;

namespace ETAM.Application.DTOs;

public class ApprovisionnementCreateDto
{
    public long ChantierId { get; set; }
    public DateTime DateAppro { get; set; } = DateTime.UtcNow;
    public string? Observation { get; set; }
    public List<ApprovisionnementLigneCreateDto> Lignes { get; set; } = new();
}

/// <summary>
/// Ligne d'une demande de chantier : même saisie que la prévision réelle et que le
/// plan du projet (rubrique, désignation, unité, quantité, prix unitaire).
/// </summary>
public class ApprovisionnementLigneCreateDto : ILigneSaisie
{
    [Required(ErrorMessage = "Chaque ligne doit avoir une désignation.")]
    [StringLength(150)]
    public string Designation { get; set; } = null!;

    /// <summary>Rubrique de la ligne (Approvisionnement, Matériel et engin...).</summary>
    [Required(ErrorMessage = "Chaque ligne doit avoir une rubrique.")]
    [StringLength(80)]
    public string Categorie { get; set; } = null!;

    [StringLength(20, ErrorMessage = "L'unité ne doit pas dépasser 20 caractères.")]
    public string? Unite { get; set; }

    public TypeBudget TypeBudget { get; set; }
    public long? MateriauId { get; set; }
    public long? DetteFournisseurId { get; set; }

    /// <summary>Article du plan du projet visé par la demande.</summary>
    public long? PrevisionGlobaleLigneId { get; set; }

    public decimal Quantite { get; set; }
    public decimal PrixUnitaireEstime { get; set; }

    /// <summary>Remise en % ; le prix saisi est le prix AVANT remise.</summary>
    public decimal RemisePourcent { get; set; }

    /// <summary>Case « En stock » de la ligne (rubrique Approvisionnement).</summary>
    public bool Stocke { get; set; } = true;
    public string? Observation { get; set; }
}
