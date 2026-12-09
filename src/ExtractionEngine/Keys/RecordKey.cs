using System.Globalization;

namespace ExtractionEngine.Keys;

/// <summary>
/// A record's key - the decoded values of some of its columns, in order - as the engine compares and
/// quotes one: <c>repeats: once</c> groups records on it, and <c>join: by_key</c> attaches a child on it.
/// </summary>
internal static class RecordKey
{
    /// <summary>Two keys are one when each value equals its counterpart - a list item by item.</summary>
    public static IEqualityComparer<IReadOnlyList<object>> Comparer { get; } = new KeyComparer();

    /// <summary>A key's value as an error quotes it: dates as ISO 8601, numbers in the invariant culture.</summary>
    public static string Show(object value) => value switch
    {
        DateOnly date => $"'{date:yyyy-MM-dd}'",
        DateTime dateTime => $"'{dateTime:yyyy-MM-ddTHH:mm:ss}'",
        bool boolean => boolean ? "'true'" : "'false'",
        IReadOnlyList<string> list => $"'{string.Join(", ", list)}'",
        IFormattable formattable => $"'{formattable.ToString(null, CultureInfo.InvariantCulture)}'",
        _ => $"'{value}'",
    };

    /// <summary>
    /// A key of <paramref name="values"/>, in their order; null when one of them is empty - null, or a list
    /// with no item - since a key that is not known is never taken for another.
    /// </summary>
    public static IReadOnlyList<object>? Of(IEnumerable<object?> values)
    {
        var key = values.ToList();
        return key.Any(IsEmpty) ? null : [.. key.OfType<object>()];
    }

    /// <summary>
    /// A key of several columns as an error names it, each column with its value:
    /// <c>ward 'A', day '2024-05-01'</c>, and an empty value as <c>(empty)</c>.
    /// </summary>
    public static string Describe(IReadOnlyList<string> columns, IReadOnlyList<object?> values) =>
        string.Join(", ", columns.Select((column, index) => $"{column} {(IsEmpty(values[index]) ? "(empty)" : Show(values[index]!))}"));

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        IReadOnlyList<string> list => list.Count == 0,
        _ => false,
    };

    private sealed class KeyComparer : IEqualityComparer<IReadOnlyList<object>>
    {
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
