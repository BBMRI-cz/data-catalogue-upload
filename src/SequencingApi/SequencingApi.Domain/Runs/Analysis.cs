using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.Runs;

/// <summary>
/// The bioinformatic analysis of one run-sample's reads: what pipeline ran, against which reference,
/// which kinds of output it produced, and how well the sequencing behind it worked.
/// </summary>
/// <remarks>
/// At most one per run-sample, and identified by it: the sources carry no analysis id, and MMCI's
/// tree holds a single <c>Analysis/</c> folder per sample folder.
/// <para>
/// Pipeline-agnostic: any variant caller fits, because the vendor-specific parts stay in the
/// ingestion adapter and only <see cref="PipelineName"/> records which one it was.
/// </para>
/// </remarks>
public sealed record Analysis : ValueObject
{
    // Private, so Create is the only way to make one: nothing reads one back from storage, because
    // the readers project rows straight into the Application's read models.
    private Analysis()
    {
    }

    /// <summary>The pipeline that produced this. Required — an analysis with no pipeline is not one.</summary>
    public required string PipelineName { get; init; }

    /// <summary>
    /// Reference genome the reads were aligned against. Case preserved: reference-build names are
    /// conventionally mixed-case and are compared against external catalogues verbatim.
    /// </summary>
    public string? ReferenceGenome { get; init; }

    // ponytail: individual variant records are deliberately not modelled — the data catalogue
    // consumes none of them, and they would be by far the largest table in the service. Analyses
    // record that they produced variant calls as a role (FileRole.Vcf / VariantReport). Add a Variant
    // entity the day something actually queries variants.

    /// <summary>
    /// Each kind of output the analysis produced, once, in the order first given. Only the roles are
    /// kept, never the files' paths, sizes or checksums: the catalogue's data formats are built from
    /// the roles, and nothing reads the files.
    /// </summary>
    public IReadOnlyList<FileRole> FileRoles { get; init; } = [];

    /// <summary>
    /// How well the sequencing behind this analysis worked, when the pipeline reported it. This is
    /// the only place quality metrics hang: they are all computed here, while aligning reads and
    /// calling variants.
    /// </summary>
    public QualityMetrics? Quality { get; init; }

    public static ErrorOr<Analysis> Create(
        string pipelineName,
        string? referenceGenome = null,
        IEnumerable<FileRole>? fileRoles = null,
        QualityMetrics? quality = null)
    {
        if (Normalize.Collapse(pipelineName) is not { } cleanPipelineName)
        {
            return Error.Validation("Analysis.PipelineName", "pipeline_name must not be empty");
        }

        return new Analysis
        {
            PipelineName = cleanPipelineName,
            ReferenceGenome = Normalize.Text(referenceGenome),
            FileRoles = fileRoles is null ? [] : [.. fileRoles.Distinct()],
            Quality = quality,
        };
    }
}
