using ErrorOr;
using Mediator;
using SequencingApi.Application.Abstractions.Extraction;

namespace SequencingApi.Application.Features.Extraction;

/// <summary>The target schema this API publishes for extraction files, backing <c>GET /admin/extraction/schema</c>.</summary>
public sealed record GetExtractionSchemaQuery : IQuery<ErrorOr<string>>;

internal sealed class GetExtractionSchemaQueryHandler : IQueryHandler<GetExtractionSchemaQuery, ErrorOr<string>>
{
    private readonly IExtractionSchema _schema;

    public GetExtractionSchemaQueryHandler(IExtractionSchema schema) => _schema = schema;

    public ValueTask<ErrorOr<string>> Handle(GetExtractionSchemaQuery query, CancellationToken cancellationToken) =>
        ValueTask.FromResult<ErrorOr<string>>(_schema.Json);
}
