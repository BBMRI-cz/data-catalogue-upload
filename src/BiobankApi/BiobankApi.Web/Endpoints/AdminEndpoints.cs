using System.Text;
using BiobankApi.Application.Features.Extraction;
using BiobankApi.Application.Features.Ingest;
using BiobankApi.Web.Http;
using BiobankApi.Web.Mapping;
using BiobankApi.Web.Scheduling;
using Mediator;

namespace BiobankApi.Web.Endpoints;

internal static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        // Manual ingestion trigger: starts the same ingest the weekly Quartz job runs, in the
        // background, and returns at once. 409 while one is already running. Ingestion is idempotent.
        app.MapPost("/admin/ingest", (IngestionRunner runner) =>
            runner.TryStart() ? Results.Accepted() : Results.Conflict())
        .WithTags("admin");

        // Whether an ingest is running, and how the latest one went - including one still in
        // progress (no finished_at yet) or one that never finished (no finished_at, nothing running).
        app.MapGet("/admin/ingest", async (IngestionRunner runner, ISender sender, CancellationToken cancellationToken) =>
        {
            // Asked before the run log is read: an ingest writes its finished row before it lets go of the
            // runner, so "not running" seen first means the read below sees that row. Asked after, an
            // ingest finishing in between would answer "not running" with its unfinished row.
            var running = runner.IsRunning;
            var result = await sender.Send(new GetLatestIngestRunQuery(), cancellationToken);
            return result.Match(
                latest => Results.Ok(IngestStatusResponseMapper.ToResponse(running, latest)),
                ErrorResults.Problem);
        })
        .WithTags("admin");

        // The target schema this API publishes for extraction files (Frictionless Table Schema v2), exactly as
        // embedded: what the Tool 1 student's tools read to learn every table and column an extraction
        // file can fill. It describes columns, never patients.
        app.MapGet("/admin/extraction/schema", async (ISender sender, CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(new GetExtractionSchemaQuery(), cancellationToken);
            return result.Match(
                schema => Results.Text(schema, "application/json", Encoding.UTF8),
                ErrorResults.Problem);
        })
        .WithTags("admin");

        // The gap list of the latest finished ingest that ran the engine - the columns the extraction file
        // has no line for and the mapped lines that found nothing - for the Tool 1 student to read without
        // starting a run. 404 before the first such ingest. It names columns and counts records, never
        // patients.
        app.MapGet("/admin/extraction/gaps", async (ISender sender, CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(new GetExtractionGapsQuery(), cancellationToken);
            return result.Match(
                latest => Results.Ok(ExtractionGapsResponseMapper.ToResponse(latest)),
                ErrorResults.Problem);
        })
        .WithTags("admin");

        return app;
    }
}

/// <summary>
/// Response shape for <c>GET /admin/extraction/gaps</c>: the gap list of the ingest <c>run_id</c>, which
/// finished at <c>finished_at</c> having run the extraction file <c>file_hash</c> over <c>source</c>.
/// </summary>
/// <param name="Undecided">The target schema's columns, as <c>table.column</c>, the extraction file has no line for.</param>
/// <param name="FoundNothing">The mapped lines that found no value in any record of their table.</param>
public sealed record ExtractionGapsResponse(
    string RunId,
    DateTimeOffset FinishedAt,
    string Source,
    string FileHash,
    IReadOnlyList<string> Undecided,
    IReadOnlyList<EmptyColumnResponse> FoundNothing);

/// <summary>A mapped line that left its column empty in all <c>records</c> its table read.</summary>
public sealed record EmptyColumnResponse(string Column, int Records, int Empty);

/// <summary>Response shape for <c>GET /admin/ingest</c>.</summary>
public sealed record IngestStatusResponse(bool Running, IngestRunResponse? LastRun);

/// <summary>
/// One ingest. <c>finished_at</c> is null while it runs, and stays null if it never finished;
/// <c>failure</c> says why an ingest could not run at all. Parse and persistence failures of single
/// records are reported in <c>errors</c> rather than failing the ingest, so the counts and the
/// per-record reasons are the point of the payload. <c>extraction_file_hash</c> is the sha256 of the
/// extraction file the engine ran, null for an ingest that ran none (one that failed before the engine
/// ran, or one recorded before the engine became the only reader).
/// </summary>
public sealed record IngestRunResponse(
    string RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string? Failure,
    int Ingested,
    int Failed,
    IReadOnlyList<IngestErrorResponse> Errors,
    string? ExtractionFileHash);

/// <summary>One export record that could not be turned into a valid patient.</summary>
public sealed record IngestErrorResponse(string Source, string Reference, string Reason);
