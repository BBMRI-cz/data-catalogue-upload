namespace ExtractionEngine;

/// <summary>
/// What an extraction left undone, for whoever writes the extraction file - Tool 1's to-do list. It names
/// columns as <c>table.column</c> and counts records, and never carries a value or an identifier.
/// </summary>
/// <param name="Undecided">The target schema's columns the extraction file has no line for, in the target
/// schema's order, minus those the engine fills itself (a child table's key to its parent). Known when the
/// extraction file loads.</param>
/// <param name="FoundNothing">The <c>mapped</c> lines that found no value in any record of their table. A
/// table that read no records lists none.</param>
public sealed record GapList(IReadOnlyList<string> Undecided, IReadOnlyList<EmptyColumn> FoundNothing)
{
    /// <summary>How the gap list names a column.</summary>
    internal static string Column(string table, string column) => $"{table}.{column}";
}

/// <summary>A <c>mapped</c> line that found no value in any record of its table.</summary>
/// <param name="Column">The column, as <c>table.column</c>.</param>
/// <param name="Records">How many records the table read, including any that failed.</param>
/// <param name="Empty">How many of them left the column empty.</param>
public sealed record EmptyColumn(string Column, int Records, int Empty);
