namespace ETAM.Application.DTOs;

/// <summary>
/// Ce qu'ont en commun une ligne de prévision réelle et une ligne de demande de
/// chantier : de quoi la rattacher à un article du plan du projet.
/// </summary>
public interface ILigneSaisie
{
    string Categorie { get; set; }
    string Designation { get; set; }
    string? Unite { get; set; }
    long? PrevisionGlobaleLigneId { get; set; }
}
