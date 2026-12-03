using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BiobankApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIngestRunExtraction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ingest_run_extraction",
                columns: table => new
                {
                    IngestRunId = table.Column<string>(type: "text", nullable: false),
                    FileHash = table.Column<string>(type: "text", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ingest_run_extraction", x => x.IngestRunId);
                    table.ForeignKey(
                        name: "FK_ingest_run_extraction_ingest_run_IngestRunId",
                        column: x => x.IngestRunId,
                        principalTable: "ingest_run",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "extraction_empty_column",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IngestRunId = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Column = table.Column<string>(type: "text", nullable: false),
                    Records = table.Column<int>(type: "integer", nullable: false),
                    Empty = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_extraction_empty_column", x => x.Id);
                    table.ForeignKey(
                        name: "FK_extraction_empty_column_ingest_run_extraction_IngestRunId",
                        column: x => x.IngestRunId,
                        principalTable: "ingest_run_extraction",
                        principalColumn: "IngestRunId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "extraction_undecided_column",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IngestRunId = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Column = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_extraction_undecided_column", x => x.Id);
                    table.ForeignKey(
                        name: "FK_extraction_undecided_column_ingest_run_extraction_IngestRun~",
                        column: x => x.IngestRunId,
                        principalTable: "ingest_run_extraction",
                        principalColumn: "IngestRunId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_extraction_empty_column_IngestRunId_Position",
                table: "extraction_empty_column",
                columns: new[] { "IngestRunId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_extraction_undecided_column_IngestRunId_Position",
                table: "extraction_undecided_column",
                columns: new[] { "IngestRunId", "Position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "extraction_empty_column");

            migrationBuilder.DropTable(
                name: "extraction_undecided_column");

            migrationBuilder.DropTable(
                name: "ingest_run_extraction");
        }
    }
}
