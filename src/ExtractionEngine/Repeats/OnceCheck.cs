using System.Globalization;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Repeats;

/// <summary>
/// <c>repeats: once</c>, the default: each record of a top-level table is read from one place. The
/// records are grouped by the table's primary key, and a key read more than once - from several data
/// files, or twice in one - is one error, naming the key and its data files, with none of its copies
/// returned: the engine never guesses which copy is right. A copy that failed counts too, its own error
/// giving way to that one. Pure.
/// </summary>
internal static class OnceCheck
{
    /// <summary>
    /// <paramref name="reads"/>, in their order, with each repeated key's copies replaced by one error
    /// where its first copy was. A table without a primary key has nothing to group on: every record
    /// stands alone.
    /// </summary>
    public static List<TopLevelRead> Apply(SchemaTable table, IReadOnlyList<TopLevelRead> reads)
    {
        var repeated = reads
            .Where(read => read.Key is not null)
            .GroupBy(read => read.Key!, KeyComparer.Instance)
            .Where(copies => copies.Skip(1).Any())
            .ToDictionary(copies => copies.Key, copies => copies.ToList(), KeyComparer.Instance);

        var result = new List<TopLevelRead>(reads.Count);
        foreach (var read in reads)
        {
            if (read.Key is null || !repeated.TryGetValue(read.Key, out var copies))
            {
                result.Add(read);
            }
            else if (ReferenceEquals(read, copies[0]))
            {
                result.Add(read with { Record = null, Error = Repeated(table, read.Key, copies) });
            }
        }

        return result;
    }

    private static RecordError Repeated(SchemaTable table, IReadOnlyList<object> key, List<TopLevelRead> copies)
    {
        var dataFiles = string.Join(", ", copies.Select(copy => copy.DataFile).Distinct(StringComparer.Ordinal));
        var where = $"appears in {copies.Count} records ({dataFiles}), and {table.Name} repeats once, so none of them is read";

        // A one-column key is named as the column its value failed in, as a value that does not decode is.
        return table.PrimaryKey.Count == 1
            ? new RecordError(copies[0].DataFile, table.PrimaryKey[0], $"{Show(key[0])} {where}")
            : new RecordError(
                copies[0].DataFile,
                null,
                $"key {string.Join(", ", table.PrimaryKey.Select((column, index) => $"{column} {Show(key[index])}"))} {where}");
    }

    /// <summary>A key's value as an error quotes it: dates as ISO 8601, numbers in the invariant culture.</summary>
    private static string Show(object value) => value switch
    {
        DateOnly date => $"'{date:yyyy-MM-dd}'",
        DateTime dateTime => $"'{dateTime:yyyy-MM-ddTHH:mm:ss}'",
        bool boolean => boolean ? "'true'" : "'false'",
        IReadOnlyList<string> list => $"'{string.Join(", ", list)}'",
        IFormattable formattable => $"'{formattable.ToString(null, CultureInfo.InvariantCulture)}'",
        _ => $"'{value}'",
    };

    /// <summary>Two keys are one when each value equals its counterpart - a list item by item.</summary>
    private sealed class KeyComparer : IEqualityComparer<IReadOnlyList<object>>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals(IReadOnlyList<object>? x, IReadOnlyList<object>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Count == y.Count && x.Zip(y).All(pair => Same(pair.First, pair.Second)));

        public int GetHashCode(IReadOnlyList<object> key)
        {
            var hash = new HashCode();
            foreach (var value in key)
            {
                hash.Add(value is IReadOnlyList<string> list ? list.Count : value);
            }

            return hash.ToHashCode();
        }

        private static bool Same(object x, object y) =>
            x is IReadOnlyList<string> xs && y is IReadOnlyList<string> ys ? xs.SequenceEqual(ys, StringComparer.Ordinal) : x.Equals(y);
    }
}
