using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Domain.Common;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="ISequencingReader"/>.</summary>
/// <remarks>
/// One query: the mapping entries the number finds, joined to their run-samples, each run-sample's
/// run, its library (left-joined: a run-sample linked to no library is still served) and its
/// analysis. Joining through the mapping is what keeps a run-sample with no entry out of every answer.
/// </remarks>
internal sealed class SqlSequencingReader : ISequencingReader
{
    private readonly SequencingDbContext _context;

    public SqlSequencingReader(SequencingDbContext context) => _context = context;

    public async Task<IReadOnlyList<SequencedSample>> GetByPredictiveNumberAsync(
        string predictiveNumber,
        CancellationToken cancellationToken)
    {
        // A blank number must find nothing, not match every blank-ish row.
        if (string.IsNullOrWhiteSpace(predictiveNumber))
        {
            return [];
        }

        // Compared on the normalized form, so the biobank's 2029/5678 finds the sample sheet's
        // 2029_5678_DNA. The verbatim comparison stays for a number with no recognisable form.
        var normalized = Normalize.PredictiveNumber(predictiveNumber);
        var verbatim = predictiveNumber.Trim();

        var rows = await (
            from mapping in _context.PredictiveMappings
            where (normalized != null && mapping.NormalizedPredictiveNumber == normalized)
                || mapping.PredictiveNumber == verbatim
            join runSample in _context.RunSamples
                on mapping.PseudonymizedPredictiveNumber equals runSample.PseudonymizedPredictiveNumber
            join run in _context.SequencingRuns on runSample.RunId equals run.RunId
            join library in _context.Libraries on runSample.LibraryId equals library.LibraryId into linked
            from library in linked.DefaultIfEmpty()
            select new
            {
                runSample.PseudonymizedPredictiveNumber,
                RunSample = new SequencedRunSample(
                    run.RunId,
                    run.RunDate,
                    run.Platform,
                    run.InstrumentId,
                    run.FlowcellId,
                    run.LaneCount,
                    run.SourceClass,
                    run.ExperimentName,
                    run.PercentageQ30,
                    run.ClusterCountPassingFilter,
                    run.PercentageClustersPassingFilter,
                    run.ClusterDensity,
                    run.EstimatedYield,
                    run.CompletionStatus,
                    run.ErrorDescription,
                    library == null
                        ? null
                        : new SequencedLibrary(
                            library.InputAmount,
                            library.LibraryPrepKit,
                            library.PcrFree,
                            library.TargetEnrichmentKit,
                            library.UmiPresent,
                            library.IntendedInsertSize,
                            library.IntendedReadLength,
                            library.Genes),
                    runSample.Analysis == null
                        ? null
                        : new SequencedAnalysis(
                            runSample.Analysis.PipelineName,
                            runSample.Analysis.ReferenceGenome,
                            runSample.Analysis.FileRoles,
                            runSample.Analysis.Quality == null
                                ? null
                                : new SequencedQuality(
                                    runSample.Analysis.Quality!.MedianReadDepth,
                                    runSample.Analysis.Quality!.ObservedReadLength))),
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        // Grouped and ordered here, with an ordinal comparison, so the answer reads the same on
        // PostgreSQL and SQLite: the two collate text differently, and the uploader fingerprints
        // what it builds from this order.
        return
        [
            .. rows
                .GroupBy(row => row.PseudonymizedPredictiveNumber, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new SequencedSample(
                    group.Key,
                    [.. group.Select(row => row.RunSample).OrderBy(runSample => runSample.RunId, StringComparer.Ordinal)])),
        ];
    }
}
