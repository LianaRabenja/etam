using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Les demandes de chantier (approvisionnements) reçoivent la même saisie que la
    /// prévision réelle : une unité et le poste du plan du projet qu'elles visent.
    /// Colonnes facultatives : les demandes déjà saisies restent valides.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261208150000_UniteEtPosteDemandeChantier")]
    public partial class UniteEtPosteDemandeChantier : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""ApprovisionnementLignes"" ADD COLUMN IF NOT EXISTS ""Unite"" character varying(20);
ALTER TABLE ""ApprovisionnementLignes"" ADD COLUMN IF NOT EXISTS ""PrevisionGlobaleLigneId"" bigint;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""ApprovisionnementLignes"" DROP COLUMN IF EXISTS ""PrevisionGlobaleLigneId"";
ALTER TABLE ""ApprovisionnementLignes"" DROP COLUMN IF EXISTS ""Unite"";");
        }
    }
}
