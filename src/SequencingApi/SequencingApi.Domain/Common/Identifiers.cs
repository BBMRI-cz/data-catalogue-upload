namespace SequencingApi.Domain.Common;

/// <summary>A strongly-typed identifier wrapping a single string value.</summary>
public interface IStronglyTypedId
{
    string Value { get; }
}

/// <summary>
/// Identity of a sequencing run / flowcell. MMCI's instance is the Illumina run-folder name
/// (<c>&lt;YYMMDD&gt;_&lt;instrument&gt;_&lt;run#&gt;_&lt;flowcell&gt;</c>). The same run id can be
/// discovered more than once in a source tree, so it doubles as the de-duplication key.
/// </summary>
public readonly record struct SequencingRunId(string Value) : IStronglyTypedId
{
    public override string ToString() => Value;
}

/// <summary>
/// A sample's predictive number as the pseudonymizer replaced it - MMCI's
/// <c>mmci_predictive_&lt;uuid&gt;</c>, the name of a sample folder in the run tree. Opaque, and
/// named for what it is so that nobody mistakes it for a real identifier: the uploader builds the
/// catalogue's sequencing identifiers from it and relies on it being pseudonymous.
/// </summary>
/// <remarks>
/// It identifies a run-sample within its run, and a <see cref="PredictiveMappings.PredictiveMappingAggregate"/>
/// entry, which is the only route from it to the real predictive number.
/// </remarks>
public readonly record struct PseudonymizedPredictiveNumber(string Value) : IStronglyTypedId
{
    public override string ToString() => Value;
}

/// <summary>
/// Identity of a library - one row of a facility's libraries table: a protocol and the genes it
/// covers. Computed by <see cref="Libraries.LibraryAggregate"/> from the name and the start of the
/// availability window, so two versions of a panel with the same name stay apart.
/// </summary>
public readonly record struct LibraryId(string Value) : IStronglyTypedId
{
    public override string ToString() => Value;
}
