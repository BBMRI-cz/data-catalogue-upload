using System.Text.Json;
using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Abstractions.Repositories;
using BiobankApi.Application.Features.Ingest;
using BiobankApi.Infrastructure.Persistence.Entities;

namespace BiobankApi.Infrastructure.Mapping;

/// <summary>
/// Maps between the run log's EF rows and what <see cref="IIngestRunRepository"/> takes and returns. A run
/// log has no aggregate, so the read side is the flat <see cref="IngestRun"/>. The gap lists are ordered
/// child rows, so their order is written as a position and restored from it.
/// </summary>
internal static class IngestRunMapper
{
    // --- command result -> entity -------------------------------------------------------

    /// <summary>
    /// Writes what an ingest reported onto its started row: the counts, the per-record errors and, for an
    /// ingest through the extraction engine, the extraction row with its gap rows.
    /// </summary>
    public static void ApplyResult(IngestRunEntity run, IngestExportsCommandResult result)
    {
        run.Ingested = result.Ingested;
        run.Failed = result.Failed;
        run.Errors = JsonSerializer.Serialize(result.Errors);
        run.Extraction = result.Extraction is null ? null : ToEntity(result.Extraction);
    }

    private static IngestRunExtractionEntity ToEntity(ExtractionReport extraction) => new()
    {
        FileHash = extraction.FileHash,
        Source = extraction.Source,
        UndecidedColumns = [.. extraction.Gaps.Undecided.Select(ToEntity)],
        EmptyColumns = [.. extraction.Gaps.FoundNothing.Select(ToEntity)],
    };

    private static ExtractionUndecidedColumnEntity ToEntity(string column, int position) =>
        new() { Position = position, Column = column };

    private static ExtractionEmptyColumnEntity ToEntity(ExtractionEmptyColumn column, int position) =>
        new() { Position = position, Column = column.Column, Records = column.Records, Empty = column.Empty };

    // --- entity -> run log record -------------------------------------------------------

    /// <summary>A run's row, with its extraction and gap rows loaded, as the run log reads it back.</summary>
    public static IngestRun ToRun(IngestRunEntity entity) => new(
        entity.Id,
        entity.StartedAt,
        entity.FinishedAt,
        entity.Failure,
        entity.Ingested,
        entity.Failed,
        JsonSerializer.Deserialize<List<ExportParseError>>(entity.Errors) ?? [],
        entity.Extraction is null ? null : ToReport(entity.Extraction));

    private static ExtractionReport ToReport(IngestRunExtractionEntity extraction) => new(
        extraction.FileHash,
        extraction.Source,
        new ExtractionGaps(
            [.. extraction.UndecidedColumns.OrderBy(column => column.Position).Select(column => column.Column)],
            [.. extraction.EmptyColumns.OrderBy(column => column.Position).Select(ToReport)]));

    private static ExtractionEmptyColumn ToReport(ExtractionEmptyColumnEntity column) =>
        new(column.Column, column.Records, column.Empty);
}
