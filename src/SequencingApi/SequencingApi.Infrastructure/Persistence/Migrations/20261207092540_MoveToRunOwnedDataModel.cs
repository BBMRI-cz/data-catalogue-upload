using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SequencingApi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MoveToRunOwnedDataModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No data is migrated: the next ingest refills every table from the source. The run
            // aggregate's rows are deleted first because their keys change - the new composite keys
            // are added over columns every existing row would hold as the same empty default - and
            // because nothing in them can be read in the new shape.
            migrationBuilder.Sql("DELETE FROM quality_metrics;");
            migrationBuilder.Sql("DELETE FROM analysis;");
            migrationBuilder.Sql("DELETE FROM run_sample;");
            migrationBuilder.Sql("DELETE FROM sequencing_run;");

            migrationBuilder.DropForeignKey(
                name: "FK_analysis_run_sample_RunSampleId",
                table: "analysis");

            migrationBuilder.DropForeignKey(
                name: "FK_quality_metrics_analysis_AnalysisId",
                table: "quality_metrics");

            migrationBuilder.DropForeignKey(
                name: "FK_run_sample_sample_SampleExternalId",
                table: "run_sample");

            migrationBuilder.DropTable(
                name: "library_preparation");

            migrationBuilder.DropTable(
                name: "panel");

            migrationBuilder.DropTable(
                name: "run_read");

            migrationBuilder.DropTable(
                name: "sample");

            migrationBuilder.DropTable(
                name: "sequencing_file");

            migrationBuilder.DropPrimaryKey(
                name: "PK_run_sample",
                table: "run_sample");

            migrationBuilder.DropIndex(
                name: "IX_run_sample_RunId",
                table: "run_sample");

            migrationBuilder.DropIndex(
                name: "IX_run_sample_SampleExternalId_RunId",
                table: "run_sample");

            migrationBuilder.DropPrimaryKey(
                name: "PK_quality_metrics",
                table: "quality_metrics");

            migrationBuilder.DropPrimaryKey(
                name: "PK_analysis",
                table: "analysis");

            migrationBuilder.DropIndex(
                name: "IX_analysis_RunSampleId",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "Assay",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "Chemistry",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "InstrumentModel",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "ReagentKit",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "RunNumber",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "Workflow",
                table: "sequencing_run");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "run_sample");

            migrationBuilder.DropColumn(
                name: "LaneCount",
                table: "run_sample");

            migrationBuilder.DropColumn(
                name: "SampleIndex",
                table: "run_sample");

            migrationBuilder.DropColumn(
                name: "AnalysisId",
                table: "quality_metrics");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "RunSampleId",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "SampleType",
                table: "run_sample");

            migrationBuilder.AddColumn<string>(
                name: "LibraryId",
                table: "run_sample",
                type: "text",
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "SampleExternalId",
                table: "run_sample",
                newName: "PseudonymizedPredictiveNumber");

            // Not renamed: a sample count is not a run-sample count, nor a panel count a mapping-entry
            // count. An ingest recorded before this reads zero for the new counts.
            migrationBuilder.DropColumn(
                name: "IngestedSamples",
                table: "ingest_run");

            migrationBuilder.AddColumn<int>(
                name: "IngestedRunSamples",
                table: "ingest_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.DropColumn(
                name: "IngestedPanels",
                table: "ingest_run");

            migrationBuilder.AddColumn<int>(
                name: "IngestedMappingEntries",
                table: "ingest_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.DropColumn(
                name: "AnalysisType",
                table: "analysis");

            migrationBuilder.AddColumn<string>(
                name: "FileRoles",
                table: "analysis",
                type: "text",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "LibraryClue",
                table: "run_sample",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RunId",
                table: "quality_metrics",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PseudonymizedPredictiveNumber",
                table: "quality_metrics",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "IngestedLibraries",
                table: "ingest_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "RunId",
                table: "analysis",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PseudonymizedPredictiveNumber",
                table: "analysis",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddPrimaryKey(
                name: "PK_run_sample",
                table: "run_sample",
                columns: new[] { "RunId", "PseudonymizedPredictiveNumber" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_quality_metrics",
                table: "quality_metrics",
                columns: new[] { "RunId", "PseudonymizedPredictiveNumber" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_analysis",
                table: "analysis",
                columns: new[] { "RunId", "PseudonymizedPredictiveNumber" });

            migrationBuilder.CreateTable(
                name: "library",
                columns: table => new
                {
                    LibraryId = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Abbreviation = table.Column<string>(type: "text", nullable: true),
                    MatchText = table.Column<string>(type: "text", nullable: true),
                    AvailableFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    AvailableTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Genes = table.Column<string>(type: "text", nullable: false),
                    InputAmount = table.Column<int>(type: "integer", nullable: true),
                    LibraryPrepKit = table.Column<string>(type: "text", nullable: true),
                    PcrFree = table.Column<bool>(type: "boolean", nullable: true),
                    TargetEnrichmentKit = table.Column<string>(type: "text", nullable: true),
                    UmiPresent = table.Column<bool>(type: "boolean", nullable: true),
                    IntendedInsertSize = table.Column<int>(type: "integer", nullable: true),
                    IntendedReadLength = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_library", x => x.LibraryId);
                });

            migrationBuilder.CreateTable(
                name: "predictive_mapping",
                columns: table => new
                {
                    PseudonymizedPredictiveNumber = table.Column<string>(type: "text", nullable: false),
                    PredictiveNumber = table.Column<string>(type: "text", nullable: false),
                    NormalizedPredictiveNumber = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_predictive_mapping", x => x.PseudonymizedPredictiveNumber);
                });

            migrationBuilder.CreateIndex(
                name: "IX_run_sample_LibraryId",
                table: "run_sample",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_run_sample_PseudonymizedPredictiveNumber",
                table: "run_sample",
                column: "PseudonymizedPredictiveNumber");

            migrationBuilder.CreateIndex(
                name: "IX_predictive_mapping_NormalizedPredictiveNumber",
                table: "predictive_mapping",
                column: "NormalizedPredictiveNumber");

            migrationBuilder.CreateIndex(
                name: "IX_predictive_mapping_PredictiveNumber",
                table: "predictive_mapping",
                column: "PredictiveNumber");

            migrationBuilder.AddForeignKey(
                name: "FK_analysis_run_sample_RunId_PseudonymizedPredictiveNumber",
                table: "analysis",
                columns: new[] { "RunId", "PseudonymizedPredictiveNumber" },
                principalTable: "run_sample",
                principalColumns: new[] { "RunId", "PseudonymizedPredictiveNumber" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_quality_metrics_analysis_RunId_PseudonymizedPredictiveNumber",
                table: "quality_metrics",
                columns: new[] { "RunId", "PseudonymizedPredictiveNumber" },
                principalTable: "analysis",
                principalColumns: new[] { "RunId", "PseudonymizedPredictiveNumber" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_run_sample_sequencing_run_RunId",
                table: "run_sample",
                column: "RunId",
                principalTable: "sequencing_run",
                principalColumn: "RunId",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // As in Up: nothing is migrated, and the next ingest refills every table.
            migrationBuilder.Sql("DELETE FROM quality_metrics;");
            migrationBuilder.Sql("DELETE FROM analysis;");
            migrationBuilder.Sql("DELETE FROM run_sample;");
            migrationBuilder.Sql("DELETE FROM sequencing_run;");

            migrationBuilder.DropForeignKey(
                name: "FK_analysis_run_sample_RunId_PseudonymizedPredictiveNumber",
                table: "analysis");

            migrationBuilder.DropForeignKey(
                name: "FK_quality_metrics_analysis_RunId_PseudonymizedPredictiveNumber",
                table: "quality_metrics");

            migrationBuilder.DropForeignKey(
                name: "FK_run_sample_sequencing_run_RunId",
                table: "run_sample");

            migrationBuilder.DropTable(
                name: "library");

            migrationBuilder.DropTable(
                name: "predictive_mapping");

            migrationBuilder.DropPrimaryKey(
                name: "PK_run_sample",
                table: "run_sample");

            migrationBuilder.DropIndex(
                name: "IX_run_sample_LibraryId",
                table: "run_sample");

            migrationBuilder.DropIndex(
                name: "IX_run_sample_PseudonymizedPredictiveNumber",
                table: "run_sample");

            migrationBuilder.DropPrimaryKey(
                name: "PK_quality_metrics",
                table: "quality_metrics");

            migrationBuilder.DropPrimaryKey(
                name: "PK_analysis",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "LibraryClue",
                table: "run_sample");

            migrationBuilder.DropColumn(
                name: "RunId",
                table: "quality_metrics");

            migrationBuilder.DropColumn(
                name: "PseudonymizedPredictiveNumber",
                table: "quality_metrics");

            migrationBuilder.DropColumn(
                name: "IngestedLibraries",
                table: "ingest_run");

            migrationBuilder.DropColumn(
                name: "RunId",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "PseudonymizedPredictiveNumber",
                table: "analysis");

            migrationBuilder.DropColumn(
                name: "LibraryId",
                table: "run_sample");

            migrationBuilder.AddColumn<string>(
                name: "SampleType",
                table: "run_sample",
                type: "text",
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "PseudonymizedPredictiveNumber",
                table: "run_sample",
                newName: "SampleExternalId");

            migrationBuilder.DropColumn(
                name: "IngestedRunSamples",
                table: "ingest_run");

            migrationBuilder.AddColumn<int>(
                name: "IngestedSamples",
                table: "ingest_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.DropColumn(
                name: "IngestedMappingEntries",
                table: "ingest_run");

            migrationBuilder.AddColumn<int>(
                name: "IngestedPanels",
                table: "ingest_run",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.DropColumn(
                name: "FileRoles",
                table: "analysis");

            migrationBuilder.AddColumn<string>(
                name: "AnalysisType",
                table: "analysis",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Assay",
                table: "sequencing_run",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Chemistry",
                table: "sequencing_run",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InstrumentModel",
                table: "sequencing_run",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReagentKit",
                table: "sequencing_run",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RunNumber",
                table: "sequencing_run",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Workflow",
                table: "sequencing_run",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Id",
                table: "run_sample",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<int>(
                name: "LaneCount",
                table: "run_sample",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SampleIndex",
                table: "run_sample",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AnalysisId",
                table: "quality_metrics",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "Id",
                table: "analysis",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<long>(
                name: "RunSampleId",
                table: "analysis",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddPrimaryKey(
                name: "PK_run_sample",
                table: "run_sample",
                column: "Id");

            migrationBuilder.AddPrimaryKey(
                name: "PK_quality_metrics",
                table: "quality_metrics",
                column: "AnalysisId");

            migrationBuilder.AddPrimaryKey(
                name: "PK_analysis",
                table: "analysis",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "library_preparation",
                columns: table => new
                {
                    RunSampleId = table.Column<long>(type: "bigint", nullable: false),
                    InputAmount = table.Column<int>(type: "integer", nullable: true),
                    IntendedInsertSize = table.Column<int>(type: "integer", nullable: true),
                    IntendedReadLength = table.Column<int>(type: "integer", nullable: true),
                    LibraryPrepKit = table.Column<string>(type: "text", nullable: true),
                    PanelId = table.Column<string>(type: "text", nullable: true),
                    PcrFree = table.Column<bool>(type: "boolean", nullable: true),
                    TargetEnrichmentKit = table.Column<string>(type: "text", nullable: true),
                    UmiPresent = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_library_preparation", x => x.RunSampleId);
                    table.ForeignKey(
                        name: "FK_library_preparation_run_sample_RunSampleId",
                        column: x => x.RunSampleId,
                        principalTable: "run_sample",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "panel",
                columns: table => new
                {
                    PanelId = table.Column<string>(type: "text", nullable: false),
                    Abbreviation = table.Column<string>(type: "text", nullable: true),
                    Assay = table.Column<string>(type: "text", nullable: true),
                    AvailableFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    AvailableTo = table.Column<DateOnly>(type: "date", nullable: true),
                    CatalogueCode = table.Column<string>(type: "text", nullable: true),
                    Genes = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    TargetRegionsRef = table.Column<string>(type: "text", nullable: true),
                    Vendor = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_panel", x => x.PanelId);
                });

            migrationBuilder.CreateTable(
                name: "run_read",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IsIndexedRead = table.Column<bool>(type: "boolean", nullable: false),
                    NumCycles = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    RunId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_run_read", x => x.Id);
                    table.ForeignKey(
                        name: "FK_run_read_sequencing_run_RunId",
                        column: x => x.RunId,
                        principalTable: "sequencing_run",
                        principalColumn: "RunId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sample",
                columns: table => new
                {
                    ExternalId = table.Column<string>(type: "text", nullable: false),
                    IdScheme = table.Column<string>(type: "text", nullable: false),
                    PredictiveKey = table.Column<string>(type: "text", nullable: true),
                    PredictiveNumber = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sample", x => x.ExternalId);
                });

            migrationBuilder.CreateTable(
                name: "sequencing_file",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AnalysisId = table.Column<long>(type: "bigint", nullable: true),
                    Checksum = table.Column<string>(type: "text", nullable: true),
                    Format = table.Column<string>(type: "text", nullable: true),
                    Lane = table.Column<int>(type: "integer", nullable: true),
                    Path = table.Column<string>(type: "text", nullable: false),
                    Read = table.Column<int>(type: "integer", nullable: true),
                    Role = table.Column<string>(type: "text", nullable: false),
                    RunSampleId = table.Column<long>(type: "bigint", nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sequencing_file", x => x.Id);
                    table.CheckConstraint("CK_sequencing_file_single_owner", "(\"RunSampleId\" IS NULL) <> (\"AnalysisId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_sequencing_file_analysis_AnalysisId",
                        column: x => x.AnalysisId,
                        principalTable: "analysis",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_sequencing_file_run_sample_RunSampleId",
                        column: x => x.RunSampleId,
                        principalTable: "run_sample",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_run_sample_RunId",
                table: "run_sample",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_run_sample_SampleExternalId_RunId",
                table: "run_sample",
                columns: new[] { "SampleExternalId", "RunId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_analysis_RunSampleId",
                table: "analysis",
                column: "RunSampleId");

            migrationBuilder.CreateIndex(
                name: "IX_library_preparation_PanelId",
                table: "library_preparation",
                column: "PanelId");

            migrationBuilder.CreateIndex(
                name: "IX_run_read_RunId_Position",
                table: "run_read",
                columns: new[] { "RunId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sample_IdScheme",
                table: "sample",
                column: "IdScheme");

            migrationBuilder.CreateIndex(
                name: "IX_sample_PredictiveKey",
                table: "sample",
                column: "PredictiveKey");

            migrationBuilder.CreateIndex(
                name: "IX_sample_PredictiveNumber",
                table: "sample",
                column: "PredictiveNumber");

            migrationBuilder.CreateIndex(
                name: "IX_sequencing_file_AnalysisId",
                table: "sequencing_file",
                column: "AnalysisId");

            migrationBuilder.CreateIndex(
                name: "IX_sequencing_file_Role",
                table: "sequencing_file",
                column: "Role");

            migrationBuilder.CreateIndex(
                name: "IX_sequencing_file_RunSampleId",
                table: "sequencing_file",
                column: "RunSampleId");

            migrationBuilder.AddForeignKey(
                name: "FK_analysis_run_sample_RunSampleId",
                table: "analysis",
                column: "RunSampleId",
                principalTable: "run_sample",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_quality_metrics_analysis_AnalysisId",
                table: "quality_metrics",
                column: "AnalysisId",
                principalTable: "analysis",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_run_sample_sample_SampleExternalId",
                table: "run_sample",
                column: "SampleExternalId",
                principalTable: "sample",
                principalColumn: "ExternalId",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
