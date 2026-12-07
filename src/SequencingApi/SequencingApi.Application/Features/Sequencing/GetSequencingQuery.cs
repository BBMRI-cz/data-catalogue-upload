using ErrorOr;
using Mediator;
using SequencingApi.Application.Abstractions.Repositories;

namespace SequencingApi.Application.Features.Sequencing;

/// <summary>
/// The read the uploader arrives with: everything held for one predictive number.
/// </summary>
/// <remarks>
/// This is the <em>real</em> predictive number — the one the patient API serves as a sample's
/// <c>predictive_number</c>, stored here in the pseudonymizer's mapping. Not the pseudonymized one
/// naming the sample folders, which the patient API has never seen.
/// </remarks>
public sealed record GetSequencingQuery(string PredictiveNumber) : IQuery<ErrorOr<GetSequencingQueryResult>>;

internal sealed class GetSequencingQueryHandler
    : IQueryHandler<GetSequencingQuery, ErrorOr<GetSequencingQueryResult>>
{
    private readonly ISequencingReader _reader;

    public GetSequencingQueryHandler(ISequencingReader reader) => _reader = reader;

    // No match is a normal answer, not an error: most patients have no sequencing at all, and the
    // uploader asks about every one of them.
    public async ValueTask<ErrorOr<GetSequencingQueryResult>> Handle(
        GetSequencingQuery query,
        CancellationToken cancellationToken) =>
        new GetSequencingQueryResult(await _reader.GetByPredictiveNumberAsync(query.PredictiveNumber, cancellationToken));
}
