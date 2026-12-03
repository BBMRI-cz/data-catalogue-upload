namespace BiobankApi.Application.Abstractions.Extraction;

/// <summary>
/// What an ingest that ran the extraction engine reports about the extraction: which extraction file
/// produced the data, which source it read, and what that file left undone. An ingest through the XML
/// reader has none.
/// </summary>
/// <param name="FileHash">The sha256 of the extraction file that ran, as lowercase hex.</param>
/// <param name="Source">The extraction file's <c>source</c>.</param>
/// <param name="Gaps">The gap list.</param>
public sealed record ExtractionReport(string FileHash, string Source, ExtractionGaps Gaps);

/// <summary>
/// The gap list: Tool 1's to-do list, as the uploader's unmapped list is Tool 2's. It names columns and
/// counts records - never a value or an identifier.
/// </summary>
/// <param name="Undecided">The target schema's columns, as <c>table.column</c>, that the extraction file has no
/// line for, minus those the engine fills.</param>
/// <param name="FoundNothing">The mapped lines that found no value in any record of their table.</param>
public sealed record ExtractionGaps(IReadOnlyList<string> Undecided, IReadOnlyList<ExtractionEmptyColumn> FoundNothing);

/// <summary>A mapped line that found no value in any record of its table.</summary>
/// <param name="Column">The column, as <c>table.column</c>.</param>
/// <param name="Records">How many records the table read.</param>
/// <param name="Empty">How many of them left the column empty.</param>
public sealed record ExtractionEmptyColumn(string Column, int Records, int Empty);
