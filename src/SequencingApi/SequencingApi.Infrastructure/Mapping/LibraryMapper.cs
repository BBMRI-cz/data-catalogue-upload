using SequencingApi.Domain.Libraries;
using SequencingApi.Infrastructure.Persistence.Entities;

namespace SequencingApi.Infrastructure.Mapping;

/// <summary>Maps a <see cref="LibraryAggregate"/> onto its EF persistence row.</summary>
internal static class LibraryMapper
{
    public static LibraryEntity ToEntity(LibraryAggregate library) => new()
    {
        LibraryId = library.Id.Value,
        Name = library.Name,
        Abbreviation = library.Abbreviation,
        MatchText = library.MatchText,
        AvailableFrom = library.AvailableFrom,
        AvailableTo = library.AvailableTo,
        Genes = [.. library.Genes],
        InputAmount = library.InputAmount,
        LibraryPrepKit = library.LibraryPrepKit,
        PcrFree = library.PcrFree,
        TargetEnrichmentKit = library.TargetEnrichmentKit,
        UmiPresent = library.UmiPresent,
        IntendedInsertSize = library.IntendedInsertSize,
        IntendedReadLength = library.IntendedReadLength,
    };
}
