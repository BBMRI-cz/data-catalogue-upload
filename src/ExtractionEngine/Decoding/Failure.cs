namespace ExtractionEngine.Decoding;

/// <summary>
/// One reason a record fails: a value that did not decode.
/// </summary>
/// <param name="Column">The column it is about - bare for a top-level record's, <c>table.column</c> for a
/// child record's.</param>
/// <param name="Reason">Why it fails.</param>
internal sealed record Failure(string Column, string Reason)
{
    /// <summary>
    /// A record's failures as the one error it is reported with: naming the column when there is one
    /// failure, and each failure in its reason - <c>column: reason; ...</c> - when there are several.
    /// </summary>
    public static RecordError ToError(string dataFile, IReadOnlyList<Failure> failures) => failures switch
    {
        [var failure] => new RecordError(dataFile, failure.Column, failure.Reason),
        _ => new RecordError(dataFile, null, string.Join("; ", failures.Select(failure => $"{failure.Column}: {failure.Reason}"))),
    };
}
