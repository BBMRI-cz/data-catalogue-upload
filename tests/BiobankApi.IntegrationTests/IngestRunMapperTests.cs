using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Features.Ingest;
using BiobankApi.Infrastructure.Mapping;
using BiobankApi.Infrastructure.Persistence.Entities;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// The run log's mapper, which the repository tests cannot pin on their own: SQLite hands rows back in the
/// order they went in, so a gap list read without its positions would still pass there, and a swapped
/// <c>Records</c>/<c>Empty</c> goes unseen while the two are equal.
/// </summary>
public sealed class IngestRunMapperTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    [Fact]
    public void WritesAnEngineIngestsExtractionWithEachGapAtItsPosition()
    {
        var run = new IngestRunEntity { Id = "run-1" };

        IngestRunMapper.ApplyResult(run, new IngestExportsCommandResult(
            Ingested: 3,
            Failed: 1,
            [new ExportParseError("extraction:mmci", "BBM230301230001-000001.XML", "sex: 'X' is not one of male, female")],
            new ExtractionReport(
                Hash,
                "mmci",
                new ExtractionGaps(
                    ["tissue_sample.material_type", "tissue_sample.biopsy"],
                    [new ExtractionEmptyColumn("patient.accession_numbers", Records: 12, Empty: 11)]))));

        Assert.Equal(3, run.Ingested);
        Assert.Equal(1, run.Failed);
        Assert.Contains("BBM230301230001-000001.XML", run.Errors, StringComparison.Ordinal);
        Assert.NotNull(run.Extraction);
        Assert.Equal(Hash, run.Extraction.FileHash);
        Assert.Equal("mmci", run.Extraction.Source);
        Assert.Equal(
            [(0, "tissue_sample.material_type"), (1, "tissue_sample.biopsy")],
            run.Extraction.UndecidedColumns.Select(column => (column.Position, column.Column)));
        var empty = Assert.Single(run.Extraction.EmptyColumns);
        Assert.Equal((0, "patient.accession_numbers", 12, 11), (empty.Position, empty.Column, empty.Records, empty.Empty));
    }

    [Fact]
    public void AnIngestThroughTheXmlReaderWritesNoExtraction()
    {
        var run = new IngestRunEntity { Id = "run-1" };

        IngestRunMapper.ApplyResult(run, new IngestExportsCommandResult(1, 0, [], Extraction: null));

        Assert.Null(run.Extraction);
    }

    [Fact]
    public void ReadsTheGapListsBackInPositionOrderWhateverOrderTheRowsCameIn()
    {
        var entity = new IngestRunEntity
        {
            Id = "run-1",
            Extraction = new IngestRunExtractionEntity
            {
                IngestRunId = "run-1",
                FileHash = Hash,
                Source = "mmci",
                UndecidedColumns =
                [
                    new() { Position = 2, Column = "serum_sample.taking_date" },
                    new() { Position = 0, Column = "tissue_sample.material_type" },
                    new() { Position = 1, Column = "tissue_sample.biopsy" },
                ],
                EmptyColumns =
                [
                    new() { Position = 1, Column = "patient.sex", Records = 30, Empty = 29 },
                    new() { Position = 0, Column = "patient.accession_numbers", Records = 12, Empty = 11 },
                ],
            },
        };

        var extraction = IngestRunMapper.ToRun(entity).Extraction;

        Assert.NotNull(extraction);
        Assert.Equal(Hash, extraction.FileHash);
        Assert.Equal("mmci", extraction.Source);
        Assert.Equal(
            ["tissue_sample.material_type", "tissue_sample.biopsy", "serum_sample.taking_date"],
            extraction.Gaps.Undecided);
        Assert.Equal(
            [
                new ExtractionEmptyColumn("patient.accession_numbers", Records: 12, Empty: 11),
                new ExtractionEmptyColumn("patient.sex", Records: 30, Empty: 29),
            ],
            extraction.Gaps.FoundNothing);
    }
}
