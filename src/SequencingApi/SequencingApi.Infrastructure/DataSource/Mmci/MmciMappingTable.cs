namespace SequencingApi.Infrastructure.DataSource.Mmci;

/// <summary>
/// The pseudonymized → real predictive-number mapping, read from the pseudonymizer's
/// <c>mapping_table/predictive.json</c>.
/// </summary>
/// <remarks>
/// MMCI has two values both called "predictive number": the pseudonymized one
/// (<c>mmci_predictive_&lt;uuid&gt;</c>) that names the sample folders in the run tree, and the real
/// one the biobank knows the sample by. Only the pseudonymized one is present in the tree, so this
/// table is the sole route to the real number — which is exactly the value the patient API stores as
/// a sample's <c>predictive_number</c>, and therefore the only thing that lets the two services be
/// joined. Every entry becomes a <c>PredictiveMappingAggregate</c>, whether or not a sample folder
/// carries its pseudonym.
/// </remarks>
internal sealed class MmciMappingTable
{
    /// <summary>The empty table — used when no mapping file could be read.</summary>
    public static MmciMappingTable Empty { get; } = new([]);

    public MmciMappingTable(IReadOnlyList<MmciMappingEntry> entries)
    {
        Entries = entries;
    }

    /// <summary>The entries in file order, each pseudonym once (the first entry for it wins).</summary>
    public IReadOnlyList<MmciMappingEntry> Entries { get; }

    public int Count => Entries.Count;
}

/// <summary>One pseudonymized predictive number and the real one it replaced, trimmed.</summary>
internal sealed record MmciMappingEntry(string PseudonymizedPredictiveNumber, string RealPredictiveNumber);
