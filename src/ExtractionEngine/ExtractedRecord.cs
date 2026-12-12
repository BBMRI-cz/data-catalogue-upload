namespace ExtractionEngine;

/// <summary>
/// One record of a target schema table, as the extraction read and decoded it: a value for every column
/// of the table, and the child records under it - read under it, or joined to it by key.
/// </summary>
/// <remarks>
/// <see cref="Values"/> holds every column the target schema gives the table, whether or not the
/// extraction file maps it: a column it has no line for, or a <c>no_source</c> one, is null - or, for a
/// list, empty. A child record's parent keys hold the values of its parent record: a nested child's are
/// filled from the record it was read under, and a by-key child's are what it read, which matched it.
/// Each value is held as its column's type decodes it: a <see cref="string"/>, an
/// <see cref="int"/>, a <see cref="double"/>, a <see cref="bool"/>, a <see cref="DateOnly"/>, a <see cref="DateTime"/> or a list of
/// strings. The typed getters read it back; asking for a column the table does not have, or as a type it
/// is not, is a programming error and throws.
/// </remarks>
public sealed class ExtractedRecord
{
    internal ExtractedRecord(
        string table,
        string dataFile,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyList<ExtractedRecord> children)
    {
        Table = table;
        DataFile = dataFile;
        Values = values;
        Children = children;
    }

    /// <summary>The target schema table the record belongs to.</summary>
    public string Table { get; }

    /// <summary>
    /// Where the record was read, relative to the data directory: its data file - for a nested item record,
    /// the data file of the record it sits in - or, for a folder record, its folder.
    /// </summary>
    public string DataFile { get; }

    /// <summary>The decoded value of every column of <see cref="Table"/>, by column name.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>
    /// The records of the child tables under this one, nested or by key alike: table by table, in the order the extraction
    /// file lists them, and each table's in the order they were read.
    /// </summary>
    public IReadOnlyList<ExtractedRecord> Children { get; }

    public string? GetString(string column) => (string?)Value(column);

    public int? GetInteger(string column) => (int?)Value(column);

    public double? GetNumber(string column) => (double?)Value(column);

    public bool? GetBoolean(string column) => (bool?)Value(column);

    public DateOnly? GetDate(string column) => (DateOnly?)Value(column);

    public DateTime? GetDateTime(string column) => (DateTime?)Value(column);

    /// <summary>A list column's items; empty when nothing was read.</summary>
    public IReadOnlyList<string> GetList(string column) => (IReadOnlyList<string>)Value(column)!;

    private object? Value(string column) =>
        Values.TryGetValue(column, out var value)
            ? value
            : throw new ArgumentException($"Table '{Table}' has no column '{column}'.", nameof(column));
}
