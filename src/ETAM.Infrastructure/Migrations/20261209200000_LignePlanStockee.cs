using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Case « Stock » des lignes du plan du projet : un matériau de la rubrique
    /// Approvisionnement peut être déclaré non suivi en stock (carburant, nourriture…).
    /// Les lignes existantes restent suivies en stock (valeur par défaut TRUE).
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261209200000_LignePlanStockee")]
    public partial class LignePlanStockee : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionsGlobalesLignes"" ADD COLUMN IF NOT EXISTS ""Stocke"" boolean NOT NULL DEFAULT TRUE;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionsGlobalesLignes"" DROP COLUMN IF EXISTS ""Stocke"";");
        }
    }
}
