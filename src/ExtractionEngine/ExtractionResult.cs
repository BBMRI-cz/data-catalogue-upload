namespace ExtractionEngine;

/// <summary>
/// What an extraction read: the top-level records that decoded, the records that did not, which
/// extraction file produced them, what the file left undone, and how its top-level records recur.
/// </summary>
/// <param name="Source">The extraction file's <c>source</c>: which source the records came from.</param>
/// <param name="FileHash">The sha256 of the extraction file that was run.</param>
/// <param name="Records">The top-level records, table by table: a table's items in the order the data files and
/// their elements came, and its folders in the order of their paths.</param>
/// <param name="Errors">One error per top-level record that failed, none of whose values is in <see cref="Records"/>;
/// and one per by-key child record that no record was found for.</param>
/// <param name="Gaps">The columns nobody decided, and the mapped lines that found nothing.</param>
/// <param name="Repeats">How each top-level table the file maps recurs across data files, by table name:
/// under <see cref="RepeatStrategy.Once"/> no two of its records share a key, and under
/// <see cref="RepeatStrategy.Accumulate"/> its copies are all in <paramref name="Records"/>, for the API
/// to fold.</param>
public sealed record ExtractionResult(
    string Source,
    string FileHash,
    IReadOnlyList<ExtractedRecord> Records,
    IReadOnlyList<RecordError> Errors,
    GapList Gaps,
    IReadOnlyDictionary<string, RepeatStrategy> Repeats);

/// <summary>
/// A top-level record that failed, and with it everything under it: a value that did not decode, or a
/// data file that could not be read at all. Or a by-key child record that failed on its own, because no
/// parent record holds the key it holds.
/// </summary>
/// <param name="DataFile">Where the record was read, relative to the data directory: its data file, or, for a
/// folder record, its folder.</param>
/// <param name="Column">The column whose value failed - named with its table, as <c>table.column</c>, when
/// it is a child record's; null when the failure is not one column's - a data file that does not
/// parse, or several columns failing at once, which <paramref name="Reason"/> then names.</param>
/// <param name="Reason">Why it failed.</param>
public sealed record RecordError(string DataFile, string? Column, string Reason);
