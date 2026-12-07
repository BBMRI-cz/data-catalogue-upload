using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.Repositories;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="ISequencingStatsReader"/>.</summary>
/// <remarks>
/// Every figure is aggregated by the database on demand — nothing is cached or denormalized. The
/// queries deliberately stay within LINQ both Npgsql and SQLite can translate, so the integration
/// tests exercise the same code path production does. A "sample" is a distinct pseudonymized
/// predictive number among the run-samples; there is no sample table.
/// </remarks>
internal sealed class SqlSequencingStatsReader : ISequencingStatsReader
{
    private readonly SequencingDbContext _context;

    public SqlSequencingStatsReader(SequencingDbContext context) => _context = context;

    public async Task<SequencingSummary> GetSummaryAsync(CancellationToken cancellationToken)
    {
        var sampleCount = await _context.RunSamples
            .Select(runSample => runSample.PseudonymizedPredictiveNumber)
            .Distinct()
            .CountAsync(cancellationToken);

        var samplesWithAnalysis = await _context.Analyses
            .Select(analysis => analysis.PseudonymizedPredictiveNumber)
            .Distinct()
            .CountAsync(cancellationToken);

        var resequencedSampleCount = await _context.RunSamples
            .GroupBy(runSample => runSample.PseudonymizedPredictiveNumber)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .CountAsync(cancellationToken);

        // Linked to a library that is stored, so this agrees with GET /sequencing, which serves no
        // library preparation for an id with nothing behind it.
        var samplesWithLibrary = await _context.RunSamples
            .Where(runSample => _context.Libraries.Any(library => library.LibraryId == runSample.LibraryId))
            .Select(runSample => runSample.PseudonymizedPredictiveNumber)
            .Distinct()
            .CountAsync(cancellationToken);

        var runSampleCount = await _context.RunSamples.CountAsync(cancellationToken);
        var runCount = await _context.SequencingRuns.CountAsync(cancellationToken);
        var libraryCount = await _context.Libraries.CountAsync(cancellationToken);
        var mappingEntryCount = await _context.PredictiveMappings.CountAsync(cancellationToken);

        // SQL MIN/MAX skip nulls and yield null over no rows, which is exactly the "no run carries a
        // date" answer - so undated runs need no filtering out.
        var firstRunDate = await _context.SequencingRuns
            .MinAsync(run => run.RunDate, cancellationToken);
        var lastRunDate = await _context.SequencingRuns
            .MaxAsync(run => run.RunDate, cancellationToken);

        return new SequencingSummary(
            SampleCount: sampleCount,
            SamplesWithAnalysis: samplesWithAnalysis,
            ResequencedSampleCount: resequencedSampleCount,
            RunSampleCount: runSampleCount,
            RunCount: runCount,
            LibraryCount: libraryCount,
            SamplesWithUnresolvedLibrary: sampleCount - samplesWithLibrary,
            MappingEntryCount: mappingEntryCount,
            FirstRunDate: firstRunDate,
            LastRunDate: lastRunDate);
    }
}
