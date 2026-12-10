namespace ETAM.Application.DTOs;

public class PrevisionGlobaleCreateDto
{
    public long ChantierId { get; set; }
    public DateTime DateCreation { get; set; } = DateTime.UtcNow;
    public string? Observation { get; set; }

    /// <summary>Montant réservé à toute la rubrique Imprévus (détail compris). 0 = pas d'enveloppe.</summary>
    public decimal EnveloppeImprevus { get; set; }

    public List<PrevisionGlobaleLigneCreateDto> Lignes { get; set; } = new();
}

public class PrevisionGlobaleLigneCreateDto
{
    /// <summary>
    /// Ligne existante (modification). Vide pour une ligne ajoutée. Garder l'identifiant
    /// permet de modifier une ligne SANS casser le lien avec les prévisions réelles qui
    /// l'ont déjà consommée.
    /// </summary>
    public long? Id { get; set; }

    public string Rubrique { get; set; } = null!;
    public string Designation { get; set; } = null!;
    public string? Unite { get; set; }
    public decimal Quantite { get; set; }
    public decimal PrixUnitaire { get; set; }

    /// <summary>Remise en % ; le prix saisi est le prix AVANT remise.</summary>
    public decimal RemisePourcent { get; set; }
    public string? Observation { get; set; }

    /// <summary>Matériau suivi en stock (case « Stock » de la rubrique Approvisionnement).</summary>
    public bool Stocke { get; set; } = true;
}
