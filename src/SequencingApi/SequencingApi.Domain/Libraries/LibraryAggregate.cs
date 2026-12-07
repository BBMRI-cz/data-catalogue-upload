using System.Globalization;
using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.Libraries;

/// <summary>
/// A library - one row of a facility's libraries table: how a sample was turned into a sequencing
/// library (kits, input amount, insert size, read length) and the genes it was enriched for, together.
/// Its own aggregate root because hundreds of run-samples share one; each points to it by
/// <see cref="LibraryId"/>.
/// </summary>
/// <remarks>
/// The library is recorded nowhere in a run - at MMCI it comes from a separately maintained, versioned
/// libraries table, matched to a run-sample after the fact. That matching is the ingestion adapter's
/// job; this aggregate holds the row as the table states it, once.
/// <para>
/// Every protocol field is optional: the table's columns differ between versions, and a library that
/// demanded any of them would reject rows that legitimately exist.
/// </para>
/// </remarks>
public sealed class LibraryAggregate : AggregateRoot<LibraryId>
{
    // Private, so Create is the only way to make one: nothing reads one back from storage, because
    // the readers project rows straight into the Application's read models.
    private LibraryAggregate()
    {
    }

    public required string Name { get; init; }

    public string? Abbreviation { get; init; }

    /// <summary>
    /// The text a facility's matcher searches a run-sample's library clue for - at MMCI the table's
    /// "Text in parameters" column, which the analysis pipeline writes into a sample's parameters file.
    /// </summary>
    public string? MatchText { get; init; }

    /// <summary>Start of the window in which this library was in use; null when open-ended.</summary>
    public DateOnly? AvailableFrom { get; init; }

    /// <summary>End of the window in which this library was in use; null when still current.</summary>
    public DateOnly? AvailableTo { get; init; }

    /// <summary>
    /// Genes the library covers, as the table writes them - a trailing star marks a gene whose coding
    /// regions are all covered. Empty when the table does not state them.
    /// </summary>
    public IReadOnlyList<string> Genes { get; init; } = [];

    /// <summary>Amount of material the preparation started from.</summary>
    public int? InputAmount { get; init; }

    public string? LibraryPrepKit { get; init; }

    /// <summary>Whether the preparation avoided a PCR amplification step.</summary>
    public bool? PcrFree { get; init; }

    public string? TargetEnrichmentKit { get; init; }

    /// <summary>Whether unique molecular identifiers were used to distinguish duplicate reads.</summary>
    public bool? UmiPresent { get; init; }

    /// <summary>Fragment length the preparation aimed for.</summary>
    public int? IntendedInsertSize { get; init; }

    /// <summary>Read length the preparation was designed for, as opposed to what was observed.</summary>
    public int? IntendedReadLength { get; init; }

    public static ErrorOr<LibraryAggregate> Create(
        string name,
        DateOnly? availableFrom = null,
        DateOnly? availableTo = null,
        string? abbreviation = null,
        string? matchText = null,
        IReadOnlyList<string>? genes = null,
        int? inputAmount = null,
        string? libraryPrepKit = null,
        bool? pcrFree = null,
        string? targetEnrichmentKit = null,
        bool? umiPresent = null,
        int? intendedInsertSize = null,
        int? intendedReadLength = null)
    {
        if (Normalize.Collapse(name) is not { } cleanName)
        {
            return Error.Validation("Library.Name", "name must not be empty");
        }

        if (KeyOf(cleanName, availableFrom) is not { } libraryId)
        {
            return Error.Validation("Library.Name", $"name has no letter or digit to key the library on: {cleanName}");
        }

        // An inverted window silently selects the wrong library when a run-sample is matched by run date.
        if (availableFrom is { } from && availableTo is { } to && from > to)
        {
            return Error.Validation("Library.AvailableTo", $"availability range is inverted: {from} > {to}");
        }

        if (inputAmount is < 0)
        {
            return Error.Validation("Library.InputAmount", $"input_amount must not be negative, got {inputAmount}");
        }

        if (intendedInsertSize is < 1)
        {
            return Error.Validation(
                "Library.IntendedInsertSize",
                $"intended_insert_size must be positive, got {intendedInsertSize}");
        }

        if (intendedReadLength is < 1)
        {
            return Error.Validation(
                "Library.IntendedReadLength",
                $"intended_read_length must be positive, got {intendedReadLength}");
        }

        return new LibraryAggregate
        {
            Id = libraryId,
            Name = cleanName,
            Abbreviation = Normalize.Upper(abbreviation),
            MatchText = Normalize.Text(matchText),
            AvailableFrom = availableFrom,
            AvailableTo = availableTo,
            Genes = Normalize.Symbols(genes),
            InputAmount = inputAmount,
            LibraryPrepKit = Normalize.Collapse(libraryPrepKit),
            PcrFree = pcrFree,
            TargetEnrichmentKit = Normalize.Collapse(targetEnrichmentKit),
            UmiPresent = umiPresent,
            IntendedInsertSize = intendedInsertSize,
            IntendedReadLength = intendedReadLength,
        };
    }

    /// <summary>
    /// The name as a lower-case slug, followed by the start of the availability window when there is
    /// one (<c>hypercap-mop-20240101</c>): a panel re-validated is re-listed under the same name with a
    /// new window, and the two are different libraries. Stable, so re-ingesting the same table gives
    /// the same keys. Null when the name has nothing to slug.
    /// </summary>
    private static LibraryId? KeyOf(string name, DateOnly? availableFrom)
    {
        var slug = string.Join(
            '-',
            new string([.. name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-')])
                .Split('-', StringSplitOptions.RemoveEmptyEntries));

        if (slug.Length == 0)
        {
            return null;
        }

        return new LibraryId(availableFrom is { } from
            ? string.Create(CultureInfo.InvariantCulture, $"{slug}-{from:yyyyMMdd}")
            : slug);
    }
}
