using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Ajoute l'unité aux lignes de la prévision réelle, pour que sa saisie soit
    /// identique à celle du plan du projet (rubrique, désignation, unité, quantité,
    /// prix unitaire).
    ///
    /// Colonne facultative : les lignes déjà saisies restent valides, sans unité.
    /// « IF NOT EXISTS » rend la migration rejouable sans erreur.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261208120000_UniteLignePrevision")]
    public partial class UniteLignePrevision : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"ALTER TABLE ""PrevisionLignes"" ADD COLUMN IF NOT EXISTS ""Unite"" character varying(20);");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"ALTER TABLE ""PrevisionLignes"" DROP COLUMN IF EXISTS ""Unite"";");
        }
    }
}
