using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Uploader.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Records which mapping file each sync run resolved its terms through - its sha256 and source - in a
    /// row of its own keyed on the run, so a run that stopped before loading the file has no row. The
    /// runs recorded before this have none either.
    /// </summary>
    public partial class AddSyncRunMappingFile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sync_run_mapping_file",
                columns: table => new
                {
                    SyncRunId = table.Column<string>(type: "text", nullable: false),
                    FileHash = table.Column<string>(type: "text", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sync_run_mapping_file", x => x.SyncRunId);
                    table.ForeignKey(
                        name: "FK_sync_run_mapping_file_sync_run_SyncRunId",
                        column: x => x.SyncRunId,
                        principalTable: "sync_run",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sync_run_mapping_file");
        }
    }
}
