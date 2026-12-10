using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Remise fournisseur sur les lignes du plan du projet, des prévisions réelles et des
    /// demandes de chantier : pourcentage et prix avant remise. Le prix unitaire existant
    /// reste le prix net (aucune ligne existante ne change de montant).
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210140000_RemiseLignes")]
    public partial class RemiseLignes : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "PrevisionsGlobalesLignes", "PrevisionLignes", "ApprovisionnementLignes" })
            {
                migrationBuilder.Sql($@"
ALTER TABLE ""{table}"" ADD COLUMN IF NOT EXISTS ""RemisePourcent"" numeric(5,2) NOT NULL DEFAULT 0;
ALTER TABLE ""{table}"" ADD COLUMN IF NOT EXISTS ""PrixAvantRemise"" numeric(18,2) NULL;");
            }
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in new[] { "PrevisionsGlobalesLignes", "PrevisionLignes", "ApprovisionnementLignes" })
            {
                migrationBuilder.Sql($@"
ALTER TABLE ""{table}"" DROP COLUMN IF EXISTS ""RemisePourcent"";
ALTER TABLE ""{table}"" DROP COLUMN IF EXISTS ""PrixAvantRemise"";");
            }
        }
    }
}
