using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.Runs;

/// <summary>
/// The bioinformatic analysis of one run-sample's reads: what pipeline ran, against which reference,
/// which files it left and so which kinds of output it produced, and how well the sequencing behind it
/// worked.
/// </summary>
/// <remarks>
/// At most one per run-sample, and identified by it: the sources carry no analysis id, and MMCI's
/// tree holds a single <c>Analysis/</c> folder per sample folder.
/// <para>
/// Pipeline-agnostic in shape: any variant caller fits, and only <see cref="PipelineName"/> records
/// which one it was. The one vendor-specific part here is <c>RoleOf</c>, which knows how
/// NextGENe names its reports: the roles are computed from the file names rather than read, so a
/// source - and an extraction file - states only what it holds. A pipeline that names its outputs
/// differently adds its spellings there.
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
    /// The names of the files the analysis folder holds, as read, relative to that folder
    /// (<c>p0001.bam</c>, <c>Reports/p0001_Coverage_Curve_Report1_Statistics.txt</c>). Only the names
    /// are kept, never the files' sizes or checksums: nothing reads the files.
    /// </summary>
    public IReadOnlyList<string> FileNames { get; init; } = [];

    /// <summary>
    /// Each kind of output the analysis produced, once, in the order of <see cref="FileNames"/>:
    /// computed from the names, the way a library computes its own id, so the source states only
    /// what it holds and the rules that read a role from a name live here. The catalogue's data
    /// formats are built from the roles.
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
        IReadOnlyList<string>? fileNames = null,
        QualityMetrics? quality = null)
    {
        if (Normalize.Collapse(pipelineName) is not { } cleanPipelineName)
        {
            return Error.Validation("Analysis.PipelineName", "pipeline_name must not be empty");
        }

        // Copied, so a caller that later changes its list does not change the analysis.
        IReadOnlyList<string> names = fileNames is null ? [] : [.. fileNames];

        return new Analysis
        {
            PipelineName = cleanPipelineName,
            ReferenceGenome = Normalize.Text(referenceGenome),
            FileNames = names,
            FileRoles = RolesOf(names),
            Quality = quality,
        };
    }

    /// <summary>Each role the names give, once, in the order first seen.</summary>
    private static List<FileRole> RolesOf(IReadOnlyList<string> fileNames) =>
        [.. fileNames.Select(name => RoleOf(name[(name.LastIndexOf('/') + 1)..])).OfType<FileRole>().Distinct()];

    /// <summary>
    /// What an analysis output is, by the file's own name - never its folder's. Anything unrecognised
    /// gives no role rather than <see cref="FileRole.Other"/>: an analysis folder is full of logs,
    /// settings and intermediate tables that are not artifacts anyone would ask for, and recording them
    /// would claim formats nobody stored.
    /// </summary>
    private static FileRole? RoleOf(string fileName)
    {
        if (fileName.EndsWith(".bam", StringComparison.OrdinalIgnoreCase))
        {
            return FileRole.Bam;
        }

        if (fileName.EndsWith(".bam.bai", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".bai", StringComparison.OrdinalIgnoreCase))
        {
            return FileRole.BamIndex;
        }

        if (fileName.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase))
        {
            return fileName.Contains("Filtered", StringComparison.OrdinalIgnoreCase)
                ? FileRole.VcfFiltered
                : FileRole.Vcf;
        }

        if (fileName.EndsWith("_SummaryReport.pdf", StringComparison.OrdinalIgnoreCase))
        {
            return FileRole.SummaryReport;
        }

        // The tabular reports, but never the `_Statistics` summaries beside them (those are metric
        // sources, and their numbers are stored as quality metrics rather than as a role) and never the
        // `_settings` dumps either - the pipeline writes one next to every report, naming the .ini
        // template it used. Recording those as reports tripled the variant-report count and doubled the
        // coverage-report count in the production corpus.
        if (fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            && !fileName.Contains("_Statistics", StringComparison.OrdinalIgnoreCase)
            && !fileName.Contains("_settings", StringComparison.OrdinalIgnoreCase))
        {
            if (fileName.Contains("Coverage_Curve", StringComparison.OrdinalIgnoreCase))
            {
                return FileRole.CoverageReport;
            }

            if (fileName.Contains("Mutation_Report", StringComparison.OrdinalIgnoreCase))
            {
                return FileRole.VariantReport;
            }
        }

        return null;
    }
}
