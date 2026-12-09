using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SequencingApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalysisFileNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // An empty JSON list, not the scaffolded empty string, which the column's converter cannot
            // read: an analysis stored before this has no names until the next ingest refills the table.
            migrationBuilder.AddColumn<string>(
                name: "FileNames",
                table: "analysis",
                type: "text",
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FileNames",
                table: "analysis");
        }
    }
}
