namespace ExtractionEngine.Repeats;

/// <summary>
/// One top-level record as it was read, before its table's <c>repeats</c> is applied: the record it
/// decoded to, or the error it failed with - one of the two - and its key.
/// </summary>
/// <param name="DataFile">The data file it was read from, relative to the data directory.</param>
/// <param name="Key">The values of its table's primary key, in the key's order; null when the table has no
/// primary key, or when a column of it is empty or failed to decode - a record whose key is not known is
/// never taken for another.</param>
internal sealed record TopLevelRead(string DataFile, IReadOnlyList<object>? Key, ExtractedRecord? Record, RecordError? Error);
