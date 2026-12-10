using ETAM.Domain.Common;
using ETAM.Domain.Entities;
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

/// <summary>
/// Entrée automatique en stock : retrouver l'article du stock qui correspond à une
/// ligne de prévision, et refuser ce qui fausserait la fiche.
/// </summary>
public class CorrespondanceStockTests
{
    private static readonly List<ETAM.Domain.Entities.Materiau> Stock = new()
    {
        new() { Id = 1, Designation = "Sable fin", Unite = "m³" },
        new() { Id = 2, Designation = "Ciment CEM II", Unite = "sac" },
        new() { Id = 3, Designation = "Fer de 10", Unite = "barre" },
        new() { Id = 4, Designation = "Fer de 12", Unite = "barre" }
    };

    [Theory]
    [InlineData("m3", "m³")]
    [InlineData("M3", "m³")]
    [InlineData("sacs", "sac")]
    [InlineData("Tonnes", "t")]
    [InlineData("pcs", "u")]
    public void Les_unites_ecrites_autrement_sont_reconnues(string a, string b)
    {
        Assert.True(CorrespondanceStock.MemeUnite(a, b));
    }

    [Fact]
    public void Le_sable_en_m3_entre_dans_le_stock_compte_en_m3_exposant()
    {
        var r = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "sable", "m3", null, Stock);

        Assert.Equal(CorrespondanceStock.Raison.Trouve, r.Raison);
        Assert.Equal(1, r.Materiau!.Id);
    }

    [Fact]
    public void Une_unite_vraiment_differente_n_entre_pas()
    {
        var r = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "Ciment CEM II", "t", null, Stock);

        Assert.Equal(CorrespondanceStock.Raison.UniteDifferente, r.Raison);
    }

    [Fact]
    public void Deux_articles_ressemblants_ne_sont_pas_choisis_au_hasard()
    {
        var r = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "Fer", "barre", null, Stock);

        Assert.Equal(CorrespondanceStock.Raison.Ambigu, r.Raison);
    }

    [Fact]
    public void La_main_d_oeuvre_n_entre_jamais_en_stock()
    {
        var r = CorrespondanceStock.Trouver(RubriquesPrevision.MainOeuvreEtPrestation, "Sable fin", "m3", null, Stock);

        Assert.Equal(CorrespondanceStock.Raison.PasUnMateriau, r.Raison);
    }
}

/// <summary>
/// Le plan du projet validé prépare le stock du chantier : chaque matériau de la
/// rubrique Approvisionnement devient un article, sous le même nom.
/// </summary>
public class StockDepuisPlanTests
{
    private static PrevisionGlobaleLigne L(string rubrique, string designation, string? unite, decimal qte, decimal pu = 1000) =>
        new() { Rubrique = rubrique, Designation = designation, Unite = unite, Quantite = qte, PrixUnitaire = pu };

    [Fact]
    public void Les_materiaux_du_plan_sont_crees_dans_le_stock()
    {
        var lignes = new[]
        {
            L(RubriquesPrevision.Approvisionnement, "Sable fin", "m3", 11),
            L(RubriquesPrevision.Approvisionnement, "Fer de 10", "barre", 40),
            L(RubriquesPrevision.MainOeuvreEtPrestation, "Maçon", "j", 20),
            L(RubriquesPrevision.MaterielEtEngin, "Bétonnière", "j", 5)
        };

        var bilan = StockDepuisPlan.Preparer(10, lignes, new List<Materiau>());

        Assert.Equal(2, bilan.Crees.Count);
        var sable = bilan.Crees.Single(m => m.Designation == "Sable fin");
        Assert.Equal(11m, sable.Besoin);
        Assert.Equal("m3", sable.Unite);
        Assert.Equal(10L, sable.ChantierId);
    }

    [Fact]
    public void Un_article_deja_en_stock_n_est_pas_cree_deux_fois()
    {
        var stock = new List<Materiau>
        {
            new() { Id = 1, ChantierId = 10, Categorie = "Agrégats", Designation = "SABLE FIN", Unite = "m³", Besoin = 5 }
        };

        var bilan = StockDepuisPlan.Preparer(10, new[] { L(RubriquesPrevision.Approvisionnement, "Sable fin", "m3", 11) }, stock);

        Assert.Equal(0, bilan.Crees.Count);
        Assert.Equal(11m, stock[0].Besoin);
        Assert.Equal(1, bilan.Besoins.Count);
    }

    [Fact]
    public void Deux_lignes_proches_du_plan_donnent_deux_articles()
    {
        var lignes = new[]
        {
            L(RubriquesPrevision.Approvisionnement, "Sable", "m3", 4),
            L(RubriquesPrevision.Approvisionnement, "Sable fin", "m3", 11)
        };

        var bilan = StockDepuisPlan.Preparer(10, lignes, new List<Materiau>());

        Assert.Equal(2, bilan.Crees.Count);
    }

    [Fact]
    public void Relancer_ne_change_rien()
    {
        var stock = new List<Materiau>();
        var lignes = new[] { L(RubriquesPrevision.Approvisionnement, "Ciment", "sac", 70) };
        stock.AddRange(StockDepuisPlan.Preparer(10, lignes, stock).Crees);

        var bilan = StockDepuisPlan.Preparer(10, lignes, stock);

        Assert.True(bilan.Vide);
    }

    [Fact]
    public void Une_unite_differente_est_signalee_sans_doublon()
    {
        var stock = new List<Materiau>
        {
            new() { Id = 1, ChantierId = 10, Categorie = "x", Designation = "Ciment", Unite = "t" }
        };

        var bilan = StockDepuisPlan.Preparer(10, new[] { L(RubriquesPrevision.Approvisionnement, "Ciment", "sac", 70) }, stock);

        Assert.Equal(0, bilan.Crees.Count);
        Assert.Equal(1, bilan.Ignores.Count);
    }
    [Fact]
    public void Un_materiau_decoche_n_entre_pas_au_stock()
    {
        var carburant = L(RubriquesPrevision.Approvisionnement, "Gasoil", "l", 500);
        carburant.Stocke = false;

        var bilan = StockDepuisPlan.Preparer(10, new[] { carburant, L(RubriquesPrevision.Approvisionnement, "Ciment", "sac", 70) },
            new List<Materiau>());

        Assert.Equal(1, bilan.Crees.Count);
        Assert.Equal("Ciment", bilan.Crees[0].Designation);
    }

    [Fact]
    public void Une_prevision_sur_un_materiau_decoche_n_entre_pas_meme_si_l_article_existe()
    {
        var stock = new List<Materiau> { new() { Id = 1, ChantierId = 10, Categorie = "x", Designation = "Gasoil", Unite = "l" } };

        var r = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "Gasoil", "l", null, stock, stocke: false);

        Assert.Equal(CorrespondanceStock.Raison.NonStocke, r.Raison);
    }
}

/// <summary>Résumé lisible d'une modification du plan du projet.</summary>
public class ResumePlanTests
{
    private static ResumePlan.LigneVue V(long id, string des, decimal q, decimal pu = 0, bool stocke = true) =>
        new(id, RubriquesPrevision.Imprevus, des, "u", q, pu, stocke);

    [Fact]
    public void Dit_ce_qui_a_ete_ajoute_retire_et_change()
    {
        var avant = new[] { V(1, "Bonbonne", 2), V(2, "Bidon", 30), V(3, "Rano", 10) };
        var apres = new[] { V(1, "Bonbonne", 3), V(3, "Rano", 10, 500), V(0, "Bâche", 4) };

        var r = ResumePlan.Comparer(avant, apres);

        Assert.Contains(r, x => x.StartsWith("Ajouté : Bâche"));
        Assert.Contains(r, x => x == "Retiré : Bidon (Imprévus)");
        Assert.Contains(r, x => x == "Bonbonne : quantité 2 → 3 u");
        Assert.Contains(r, x => x.StartsWith(ResumePlan.MarqueMontant + "Rano : prix unitaire"));
        Assert.DoesNotContain(r, x => x.StartsWith("Rano :"));
    }

    [Fact]
    public void Rien_change_donne_un_resume_vide()
    {
        var lignes = new[] { V(1, "Bonbonne", 2) };
        Assert.Empty(ResumePlan.Comparer(lignes, lignes));
    }
}

/// <summary>
/// Enveloppe Imprévus : un montant pour toute la rubrique, dans lequel les lignes
/// d'imprévus sont comprises, même chiffrées.
/// </summary>
public class EnveloppeImprevusTests
{
    private static PrevisionGlobaleLigne L(string rub, string des, decimal q, decimal pu) =>
        new() { Rubrique = rub, Designation = des, Quantite = q, PrixUnitaire = pu };

    [Fact]
    public void Les_imprevus_chiffres_sont_compris_dans_l_enveloppe()
    {
        var plan = new PrevisionGlobale
        {
            EnveloppeImprevus = 20_000_000,
            Lignes =
            {
                L(RubriquesPrevision.Approvisionnement, "Ciment", 100, 30_000),   //  3 000 000
                L(RubriquesPrevision.Imprevus, "Huile béton", 4, 500_000),        //  2 000 000, compris
                L(RubriquesPrevision.Imprevus, "Bonbonne", 2, 0)
            }
        };

        Assert.Equal(20_000_000m, plan.TotalRubrique(RubriquesPrevision.Imprevus));
        Assert.Equal(23_000_000m, plan.Total);
    }

    [Fact]
    public void Sans_enveloppe_les_imprevus_s_additionnent()
    {
        var plan = new PrevisionGlobale { Lignes = { L(RubriquesPrevision.Imprevus, "Huile béton", 4, 500_000) } };
        Assert.Equal(2_000_000m, plan.Total);
    }

    [Fact]
    public void Le_suivi_prend_l_enveloppe_comme_prevu_de_la_rubrique()
    {
        var postes = new[]
        {
            new PosteSource(1, 1, "PGLOB-1", 10, "NOSY BE", RubriquesPrevision.Imprevus, "Huile béton", "fût", 4, 500_000),
            new PosteSource(2, 1, "PGLOB-1", 10, "NOSY BE", RubriquesPrevision.Imprevus, "Bonbonne", "u", 2, 0)
        };
        var lignes = new[]
        {
            new Imputation(1, 101, "PREV-1", new DateTime(2026, 12, 1), 10, 2, RubriquesPrevision.Imprevus, "Bonbonne", "u", 1, 85_000),
            new Imputation(2, 102, "PREV-2", new DateTime(2026, 12, 2), 10, null, RubriquesPrevision.Imprevus, "Bâche", "u", 3, 60_000)
        };

        var rub = CalculSuiviPlan.Calculer(postes, lignes, new Dictionary<long, decimal> { [1] = 20_000_000 })
            .Single().Rubriques.Single();

        Assert.Equal(20_000_000m, rub.Prevu);
        Assert.Equal(2_000_000m, rub.PrevuDetail);
        Assert.Equal(145_000m, rub.Consomme);
        Assert.Equal(19_855_000m, rub.Reste);
    }
}

/// <summary>Remise fournisseur : le prix unitaire gardé est le prix net.</summary>
public class RemiseTests
{
    [Fact]
    public void Cinq_pieces_a_20833_33_avec_10_pourcent_de_remise()
    {
        var net = Remise.Net(20_833.33m, 10);
        Assert.Equal(18_750.00m, net);
        Assert.Equal(93_750.00m, 5 * net);
        Assert.Equal(10_416.65m, Remise.Economie(5, Remise.Avant(20_833.33m, 10), net));
    }

    [Fact]
    public void Sans_remise_le_prix_ne_change_pas()
    {
        Assert.Equal(20_833.33m, Remise.Net(20_833.33m, 0));
        Assert.Null(Remise.Avant(20_833.33m, 0));
        Assert.Equal(0m, Remise.Net(1000m, 150));   // ramenée à 100 %
    }
}

/// <summary>Matériau hors plan absent du stock : créé à l'exécution, sauf case « En stock » décochée.</summary>
public class CreationStockTests
{
    private static readonly List<Materiau> Stock = new()
    {
        new() { Id = 1, ChantierId = 10, Categorie = "x", Designation = "Sable fin", Unite = "m3" }
    };

    [Fact]
    public void Un_materiau_absent_est_a_creer()
    {
        var r = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "Gravillon", "m3", null, Stock);
        Assert.True(CorrespondanceStock.ACreer(r, RubriquesPrevision.Approvisionnement));
        var m = CorrespondanceStock.NouvelArticle(10, " Gravillon ", "m3", 45_000, 3);
        Assert.Equal("Gravillon", m.Designation);
        Assert.Equal(3m, m.Besoin);
    }

    [Fact]
    public void Case_decochee_ou_autre_rubrique_ne_cree_rien()
    {
        var decoche = CorrespondanceStock.Trouver(RubriquesPrevision.Approvisionnement, "Gravillon", "m3", null, Stock, stocke: false);
        Assert.False(CorrespondanceStock.ACreer(decoche, RubriquesPrevision.Approvisionnement));

        var divers = CorrespondanceStock.Trouver(RubriquesPrevision.Divers, "Gravillon", "m3", null, Stock);
        Assert.False(CorrespondanceStock.ACreer(divers, RubriquesPrevision.Divers));
    }
}

