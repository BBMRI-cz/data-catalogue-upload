using ExtractionEngine.Decoding;
using ExtractionEngine.Files;
using ExtractionEngine.Keys;

namespace ExtractionEngine.Joins;

/// <summary>
/// The by-key children of one top-level table: each read on its own and decoded before the table's
/// records, then attached under the record whose primary key its foreign key - the target schema's - holds.
/// A child attached under a record goes with it, as a nested child does: its failures are that record's,
/// each saying where the child was read - its data file or its folder - as the record's error names its own.
/// A child attached under no record is an error of its own.
/// </summary>
internal sealed class ByKeyChildren
{
    private readonly TablePlan _parent;

    // Everything read, in the order it was read: a decoded child, or a data file that did not parse.
    private readonly List<(RecordError? Unreadable, Child? Child)> _read = [];

    // The children with a key, by table and key.
    private readonly Dictionary<TablePlan, Dictionary<IReadOnlyList<object>, List<Child>>> _byKey = new(ReferenceEqualityComparer.Instance);

    public ByKeyChildren(TablePlan parent) => _parent = parent;

    /// <summary>A data file of a by-key child table that did not parse.</summary>
    public void AddUnreadable(RecordError error) => _read.Add((error, null));

    /// <summary>
    /// A decoded record of <paramref name="table"/>, a by-key child of the parent, read at <paramref name="place"/> -
    /// its data file or its folder, relative to the data directory - with what failed in it.
    /// </summary>
    public void Add(TablePlan table, string place, ExtractedRecord record, IReadOnlyList<Failure> failures)
    {
        var foreignKey = table.ParentKeys[0];

        // The foreign key's values in the order of the parent's primary key, which the load checks hold it to.
        var key = RecordKey.Of(_parent.Table.PrimaryKey.Select(column => record.Values[foreignKey.Fields[IndexOf(foreignKey.ReferencedFields, column)]]));
        var child = new Child(table, place, record, failures, key);
        _read.Add((null, child));
        if (child.Key is null)
        {
            return;
        }

        if (!_byKey.TryGetValue(table, out var byKey))
        {
            byKey = new Dictionary<IReadOnlyList<object>, List<Child>>(RecordKey.Comparer);
            _byKey.Add(table, byKey);
        }

        if (!byKey.TryGetValue(child.Key, out var children))
        {
            children = [];
            byKey.Add(child.Key, children);
        }

        children.Add(child);
    }

    /// <summary>
    /// The records of <paramref name="table"/> whose key is the primary key in <paramref name="parentValues"/>,
    /// in the order they were read, with their failures added to <paramref name="failures"/>, the parent's.
    /// </summary>
    public IReadOnlyList<ExtractedRecord> Attach(TablePlan table, IReadOnlyDictionary<string, object?> parentValues, List<Failure> failures)
    {
        var key = RecordKey.Of(_parent.Table.PrimaryKey.Select(column => parentValues[column]));
        if (key is null || !_byKey.TryGetValue(table, out var byKey) || !byKey.TryGetValue(key, out var children))
        {
            return [];
        }

        foreach (var child in children)
        {
            // The parent's error names where the parent was read, so each failure says where the child was.
            child.Attached = true;
            failures.AddRange(child.Failures.Select(failure => failure with { Reason = $"{failure.Reason} (in {child.Place})" }));
        }

        return [.. children.Select(child => child.Record)];
    }

    /// <summary>
    /// In the order they were read, each data file that did not parse, and each child attached under no
    /// record: one error naming where it was read, what failed in it and the key it holds.
    /// </summary>
    public IEnumerable<RecordError> Errors()
    {
        foreach (var (unreadable, child) in _read)
        {
            if (unreadable is not null)
            {
                yield return unreadable;
            }
            else if (child is { Attached: false })
            {
                var unmatched = Unmatched(child);
                yield return Failure.ToError(child.Place, unmatched is null ? child.Failures : [.. child.Failures, unmatched]);
            }
        }
    }

    // Why a child matched no parent record: the key it holds, or that it holds none. A key that did not
    // decode needs no more said than its failure.
    private Failure? Unmatched(Child child)
    {
        var table = child.Table.Table.Name;
        var parent = _parent.Table.Name;
        var columns = child.Table.ParentKeys[0].Fields;
        if (child.Failures.Any(failure => columns.Any(column => failure.Column == $"{table}.{column}")))
        {
            return null;
        }

        if (columns is [var column])
        {
            return new Failure(
                $"{table}.{column}",
                child.Key is null ? $"is empty, so it matches no {parent} record" : $"{RecordKey.Show(child.Key[0])} matches no {parent} record");
        }

        return new Failure(null, $"key {RecordKey.Describe(columns, [.. columns.Select(column => child.Record.Values[column])])} matches no {parent} record");
    }

    private static int IndexOf(IReadOnlyList<string> columns, string column)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i] == column)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"The load checks let through a by-key child whose foreign key does not reference '{column}'.");
    }

    /// <summary>A decoded by-key child waiting for its parent record.</summary>
    /// <remarks>Key: its foreign key's values in the order of the parent's primary key; null when one is empty.</remarks>
    private sealed class Child
    {
        public Child(TablePlan table, string place, ExtractedRecord record, IReadOnlyList<Failure> failures, IReadOnlyList<object>? key)
        {
            Table = table;
            Place = place;
            Record = record;
            Failures = failures;
            Key = key;
        }

        public TablePlan Table { get; }

        /// <summary>Where it was read: its data file or its folder, relative to the data directory.</summary>
        public string Place { get; }

        public ExtractedRecord Record { get; }

        public IReadOnlyList<Failure> Failures { get; }

        public IReadOnlyList<object>? Key { get; }

        public bool Attached { get; set; }
    }
}
