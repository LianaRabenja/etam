using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Enveloppe Imprévus du plan du projet : un montant réservé à toute la rubrique,
    /// dans lequel les lignes d'imprévus sont comprises (elles ne s'y ajoutent pas).
    /// 0 pour les plans existants : leur rubrique Imprévus reste la somme de ses lignes.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210120000_EnveloppeImprevus")]
    public partial class EnveloppeImprevus : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionsGlobales"" ADD COLUMN IF NOT EXISTS ""EnveloppeImprevus"" numeric(18,2) NOT NULL DEFAULT 0;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionsGlobales"" DROP COLUMN IF EXISTS ""EnveloppeImprevus"";");
        }
    }
}
