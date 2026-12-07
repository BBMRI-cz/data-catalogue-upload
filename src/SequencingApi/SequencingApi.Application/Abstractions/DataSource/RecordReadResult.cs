using SequencingApi.Domain.Libraries;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Domain.Runs;

namespace SequencingApi.Application.Abstractions.DataSource;

/// <summary>
/// The outcome of reading one data source: the aggregates that validated, and the records that
/// failed. Invalid records are reported here, never silently dropped.
/// </summary>
/// <remarks>
/// One list per aggregate root, because each has its own repository and each is saved independently.
/// Runs carry their run-samples; libraries and mapping entries are not nested under them, because a
/// library is shared by many run-samples and a mapping entry may have no sample folder at all.
/// </remarks>
public sealed record RecordReadResult(
    IReadOnlyList<SequencingRunAggregate> Runs,
    IReadOnlyList<LibraryAggregate> Libraries,
    IReadOnlyList<PredictiveMappingAggregate> PredictiveMappings,
    IReadOnlyList<RecordReadError> Errors);
