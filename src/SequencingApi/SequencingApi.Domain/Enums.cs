namespace SequencingApi.Domain;

/// <summary>
/// What an analysis output is, independent of its format or producer. An analysis keeps only the
/// distinct roles of its files (<see cref="Runs.Analysis.FileRoles"/>): the catalogue's data formats
/// are built from them, and nothing reads the files themselves.
/// </summary>
public enum FileRole
{
    /// <summary>Reads aligned to a reference genome.</summary>
    Bam,

    /// <summary>Index accompanying a <see cref="Bam"/>.</summary>
    BamIndex,

    /// <summary>Called variants, unfiltered.</summary>
    Vcf,

    /// <summary>Called variants after the caller's quality filters.</summary>
    VcfFiltered,

    /// <summary>Tabular per-variant report (the same calls in the vendor's own format).</summary>
    VariantReport,

    /// <summary>Per-region coverage report backing the coverage QC metrics.</summary>
    CoverageReport,

    /// <summary>Human-readable summary for clinical review.</summary>
    SummaryReport,

    /// <summary>
    /// Anything else the source carries. The escape hatch that keeps this a closed enum: an
    /// unrecognised artifact is still representable.
    /// </summary>
    Other,
}
