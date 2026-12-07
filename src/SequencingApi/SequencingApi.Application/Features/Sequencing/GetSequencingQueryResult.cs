using SequencingApi.Application.Abstractions.Repositories;

namespace SequencingApi.Application.Features.Sequencing;

/// <summary>
/// Everything the service knows about one predictive number: one entry per pseudonymized predictive
/// number it maps to that was sequenced, each with its run-samples, their libraries and analyses.
/// </summary>
/// <param name="Samples">Empty when the number is unknown or none of its pseudonyms was sequenced.</param>
public sealed record GetSequencingQueryResult(IReadOnlyList<SequencedSample> Samples);
