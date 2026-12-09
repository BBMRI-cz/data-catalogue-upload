using System.Globalization;
using System.Text.RegularExpressions;
using ErrorOr;
using ExtractionEngine.Files;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Decoding;

/// <summary>
/// Turns the text a line selected into its column's value, in four steps: trim, with an empty value
/// becoming null; the line's <c>null_values</c>; its <c>match</c>; then the column's type. Nothing here
/// changes what a value means - there are no value maps - so a value the type does not accept fails.
/// </summary>
internal static class ValueDecoder
{
    /// <summary>
    /// The column's value: a list column gets every selected item, any other column the first. A value
    /// that does not decode is an error whose description says why.
    /// </summary>
    public static ErrorOr<object?> Decode(ColumnPlan column, IReadOnlyList<string> selected)
    {
        if (column.Field.Type is FieldType.List)
        {
            var items = new List<string>();
            foreach (var item in selected.Select(raw => Narrow(column, raw)))
            {
                if (item.IsError)
                {
                    return item.Errors;
                }

                var text = item.Value;
                if (text is not null)
                {
                    items.Add(text);
                }
            }

            return items;
        }

        if (selected.Count == 0)
        {
            return (object?)null;
        }

        var narrowed = Narrow(column, selected[0]);
        if (narrowed.IsError)
        {
            return narrowed.Errors;
        }

        var value = narrowed.Value;
        return value is not null ? DecodeType(column.Field, value) : (object?)null;
    }

    // Steps 1-3: trim (empty is null), null_values, match.
    private static ErrorOr<string?> Narrow(ColumnPlan column, string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0 || column.NullValues.Contains(text, StringComparer.Ordinal))
        {
            return (string?)null;
        }

        var pattern = column.Match;
        if (pattern is null)
        {
            return text;
        }

        Match match;
        try
        {
            match = pattern.Match(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return Fail($"'{text}' took too long to match {pattern}");
        }

        if (!match.Success)
        {
            return Fail($"'{text}' does not match {pattern}");
        }

        // The first capture group, or the whole match when the pattern has none; keeping nothing is no value.
        var kept = match.Groups.Count > 1 ? match.Groups[1].Value : match.Value;
        return kept.Length == 0 ? (string?)null : kept;
    }

    // Step 4: the column's type.
    private static ErrorOr<object?> DecodeType(SchemaField field, string text)
    {
        switch (field.Type)
        {
            case FieldType.String when field.Categories.Count == 0:
                return text;

            case FieldType.String:
                var listed = field.Categories.FirstOrDefault(category => string.Equals(category, text, StringComparison.OrdinalIgnoreCase));
                return listed is not null
                    ? listed
                    : Fail($"'{text}' is not one of {string.Join(", ", field.Categories)}");

            case FieldType.Integer:
                return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                    ? integer
                    : Fail($"'{text}' is not an integer");

            // A decimal point and an optional sign, nothing else: no group separators, no exponent, and
            // neither NaN nor infinity, so a source writing "3,5" fails rather than being misread.
            case FieldType.Number:
                return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    && double.IsFinite(number)
                    ? number
                    : Fail($"'{text}' is not a number");

            case FieldType.Boolean:
                return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) ? true
                    : string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) ? false
                    : Fail($"'{text}' is neither true nor false");

            // Parsed as biobank_api's former XML reader parsed a date and time, which the parity run over
            // MMCI's archive (#139) confirmed; a date then refuses a time of day, which that reader (having no
            // date-only column) never had to.
            case FieldType.Date:
                return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.TimeOfDay == TimeSpan.Zero
                    ? DateOnly.FromDateTime(date)
                    : Fail($"'{text}' is not a date");

            case FieldType.DateTime:
                return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)
                    ? dateTime
                    : Fail($"'{text}' is not a date and time");

            default:
                throw new InvalidOperationException($"Column '{field.Name}' has type {field.Type}, which has no decoding.");
        }
    }

    private static Error Fail(string reason) => Error.Validation(description: reason);
}
