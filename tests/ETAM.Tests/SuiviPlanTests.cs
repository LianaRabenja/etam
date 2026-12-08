using ETAM.Domain.Common;
using ETAM.Domain.Suivi;
using Xunit;

namespace ETAM.Tests;

/// <summary>
/// Suivi du plan du projet : chaque prévision réelle fait baisser le reste de
/// l'article du plan qu'elle consomme, et celui de sa rubrique.
/// </summary>
public class SuiviPlanTests
{
    private static PosteSource Poste(long id, string rubrique, string designation, decimal qte, decimal pu,
        long plan = 1, long chantier = 10) =>
        new(id, plan, $"PGLOB-{plan}", chantier, "NOSY BE", rubrique, designation, "t", qte, pu);

    private static Imputation Ligne(long id, long? poste, string rubrique, string designation, decimal qte, decimal montant,
        long chantier = 10) =>
        new(id, 100 + id, $"PREV-{id}", new DateTime(2026, 12, 1).AddDays(id), chantier, poste,
            rubrique, designation, "t", qte, montant);

    [Fact]
    public void Chaque_prevision_diminue_le_reste_de_son_article()
    {
        var postes = new[] { Poste(1, RubriquesPrevision.Approvisionnement, "Ciment", 70, 30_000) }; // 2 100 000
        var lignes = new[]
        {
            Ligne(1, 1, RubriquesPrevision.Approvisionnement, "Ciment", 10, 300_000),
            Ligne(2, 1, RubriquesPrevision.Approvisionnement, "Ciment", 5, 150_000)
        };

        var poste = CalculSuiviPlan.Calculer(postes, lignes).Single().Rubriques.Single().Postes.Single();

        Assert.Equal(2_100_000m, poste.Prevu);
        Assert.Equal(450_000m, poste.Consomme);
        Assert.Equal(1_650_000m, poste.Reste);
        Assert.Equal(15m, poste.QuantiteConsommee);
        Assert.Equal(2, poste.Imputations.Count);   // le détail des diminutions
    }

    [Fact]
    public void Une_ligne_hors_plan_diminue_quand_meme_le_reste_de_sa_rubrique()
    {
        var postes = new[] { Poste(1, RubriquesPrevision.Approvisionnement, "Ciment", 10, 100_000) }; // 1 000 000
        var lignes = new[] { Ligne(1, null, "approvisionnement", "Gravillons", 2, 200_000) };

        var rub = CalculSuiviPlan.Calculer(postes, lignes).Single().Rubriques.Single();

        Assert.Single(rub.HorsPlan);
        Assert.Equal(0m, rub.Postes.Single().Consomme);
        Assert.Equal(800_000m, rub.Reste);
    }

    [Fact]
    public void Un_depassement_donne_un_reste_negatif()
    {
        var postes = new[] { Poste(1, RubriquesPrevision.MainOeuvreEtPrestation, "Maçons", 10, 20_000) }; // 200 000
        var lignes = new[] { Ligne(1, 1, RubriquesPrevision.MainOeuvreEtPrestation, "Maçons", 15, 300_000) };

        var poste = CalculSuiviPlan.Calculer(postes, lignes).Single().Rubriques.Single().Postes.Single();

        Assert.Equal(-100_000m, poste.Reste);
    }

    [Fact]
    public void Les_lignes_d_un_autre_chantier_ne_touchent_pas_le_plan()
    {
        var postes = new[] { Poste(1, RubriquesPrevision.Divers, "Eau", 1, 50_000, chantier: 10) };
        var lignes = new[] { Ligne(1, null, RubriquesPrevision.Divers, "Eau", 1, 50_000, chantier: 99) };

        var plan = CalculSuiviPlan.Calculer(postes, lignes).Single();

        Assert.Equal(0m, plan.Consomme);
    }

    [Fact]
    public void Les_rubriques_suivent_l_ordre_officiel()
    {
        var postes = new[]
        {
            Poste(1, RubriquesPrevision.Personnel, "Gardien", 1, 1),
            Poste(2, RubriquesPrevision.Approvisionnement, "Ciment", 1, 1),
            Poste(3, RubriquesPrevision.MaterielEtEngin, "Pelle", 1, 1)
        };

        var noms = CalculSuiviPlan.Calculer(postes, Array.Empty<Imputation>())
            .Single().Rubriques.Select(r => r.Nom).ToArray();

        Assert.Equal(new[]
        {
            RubriquesPrevision.Approvisionnement, RubriquesPrevision.MaterielEtEngin, RubriquesPrevision.Personnel
        }, noms);
    }

    [Fact]
    public void Une_demande_en_attente_reduit_le_reste_a_demander_sans_compter_comme_prise()
    {
        // Sable : 11 m³ au plan. 3 m³ validés, 5 m³ encore en attente de validation.
        var postes = new[] { Poste(1, RubriquesPrevision.Approvisionnement, "Sable", 11, 30_000) };
        var lignes = new[]
        {
            Ligne(1, 1, RubriquesPrevision.Approvisionnement, "Sable", 3, 90_000),
            Ligne(2, 1, RubriquesPrevision.Approvisionnement, "Sable", 5, 150_000) with { EnCours = true }
        };

        var poste = CalculSuiviPlan.Calculer(postes, lignes).Single().Rubriques.Single().Postes.Single();

        Assert.Equal(3m, poste.QuantiteConsommee);
        Assert.Equal(5m, poste.QuantiteEnCours);
        Assert.Equal(3m, poste.QuantiteRestante);   // 11 − 3 − 5
        Assert.Equal(90_000m, poste.Consomme);       // l'argent n'est compté qu'une fois validé
    }

    [Theory]
    [InlineData("Ciment CEM II", "ciment  cem-ii")]
    [InlineData("Main d'œuvre et prestation", "main d oeuvre et prestation")]
    [InlineData("Imprévus", "IMPREVUS")]
    public void Les_libelles_se_comparent_sans_accents_ni_majuscules(string a, string b)
    {
        Assert.True(Texte.Identiques(a, b));
    }

    [Fact]
    public void Deux_libelles_vides_ne_sont_pas_identiques()
    {
        Assert.False(Texte.Identiques("", "  "));
    }
}
