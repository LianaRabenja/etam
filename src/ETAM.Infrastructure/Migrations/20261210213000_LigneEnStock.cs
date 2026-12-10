using ETAM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ETAM.Infrastructure.Migrations
{
    /// <summary>
    /// Case « En stock » des lignes de prévision réelle et de demande de chantier :
    /// décochée, la ligne n'entre pas au stock et n'y crée pas d'article.
    /// Les lignes existantes restent « en stock » (TRUE), comme avant.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210213000_LigneEnStock")]
    public partial class LigneEnStock : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionLignes"" ADD COLUMN IF NOT EXISTS ""Stocke"" boolean NOT NULL DEFAULT TRUE;
ALTER TABLE ""ApprovisionnementLignes"" ADD COLUMN IF NOT EXISTS ""Stocke"" boolean NOT NULL DEFAULT TRUE;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE ""PrevisionLignes"" DROP COLUMN IF EXISTS ""Stocke"";
ALTER TABLE ""ApprovisionnementLignes"" DROP COLUMN IF EXISTS ""Stocke"";");
        }
    }
}
