using ErrorOr;
using SequencingApi.Domain;
using SequencingApi.Domain.Runs;

namespace SequencingApi.Infrastructure.DataSource.Mmci;

/// <summary>
/// Reads the analysis in one <c>Samples/&lt;pseudonymized predictive number&gt;/</c> folder: which
/// pipeline ran, against which reference, which kinds of output it left, and its quality metrics.
/// </summary>
/// <remarks>
/// Only MiSeq complete-runs carry an <c>Analysis/</c> — every other sample in the corpus is reads
/// only, and has no analysis. That is represented, not an error. The reads themselves are not read:
/// nothing the service stores comes from them.
/// </remarks>
internal static class MmciSampleFolderReader
{
    private const string AnalysisFolder = "Analysis";

    /// <summary>The pipeline that produced every analysis in this tree, named in its own reports.</summary>
    private const string PipelineName = "NextGENe";

    /// <summary>
    /// The analysis, when one was run, or null. At most one per sample here: the tree holds a single
    /// <c>Analysis/</c> folder, and everything in it is the output of one variant-calling pass.
    /// </summary>
    public static Analysis? ReadAnalysis(string samplePath)
    {
        var analysisPath = Path.Join(samplePath, AnalysisFolder);
        if (!Directory.Exists(analysisPath))
        {
            return null;
        }

        // In path order, so the roles come out in the same order on every ingest; the analysis keeps
        // each role once, in the order first seen.
        var roles = EnumerateFiles(analysisPath, "*", recursive: true)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => RoleOf(Path.GetFileName(path)))
            .OfType<FileRole>()
            .ToList();

        // A failed metrics parse costs the metrics, not the analysis: the alignment and variant files
        // are still real, and dropping them because one statistics line was malformed loses more.
        var quality = ReadQuality(analysisPath) is { IsError: false } parsed ? parsed.Value : null;

        if (roles.Count == 0 && quality is null)
        {
            // An Analysis folder holding nothing this model recognises is not an analysis.
            return null;
        }

        var analysis = Analysis.Create(
            PipelineName,
            referenceGenome: ReferenceGenome(analysisPath),
            fileRoles: roles,
            quality: quality);

        return analysis.IsError ? null : analysis.Value;
    }

    private static ErrorOr<QualityMetrics>? ReadQuality(string analysisPath)
    {
        var reportsPath = Path.Join(analysisPath, "Reports");

        // The mutation statistics are not read: everything they state is a variant summary, and the
        // catalogue has no field for one.
        return MmciNextGeneStatsReader.Read(
            ReadFirst(analysisPath, "*_StatInfo.txt"),
            ReadFirst(reportsPath, "*_Coverage_Curve_Report*_Statistics.txt"));
    }

    /// <summary>
    /// The reference build the alignment used, as the genome accession the data catalogue accepts.
    /// </summary>
    /// <remarks>
    /// The pipeline names the reference by the file it loaded, e.g.
    /// <c>E:\SoftGenetics\NextGene\References\Human_v37p10_dbsnp135</c>. That is a local path, not an
    /// accession, and the catalogue's field is a controlled vocabulary, so the build is translated
    /// rather than passed through — an unrecognised build is left unset instead of published as a
    /// value that would be rejected on arrival.
    /// <para>
    /// Matching on the key alone does not work here: every path in this file opens with a Windows
    /// drive letter, so a key/value split lands on the drive's colon and yields the key <c>E</c>. The
    /// reference is found by its section marker and read from the line beneath it, which is also what
    /// keeps <c>Reference Length</c> — a measurement, in base pairs — from being mistaken for it.
    /// </para>
    /// </remarks>
    private static string? ReferenceGenome(string analysisPath)
    {
        if (ReadFirst(analysisPath, "*_StatInfo.txt") is not { } statInfo)
        {
            return null;
        }

        var lines = MmciSourceValues.Lines(statInfo);
        for (var index = 0; index < lines.Length - 1; index++)
        {
            if (!lines[index].Contains("Reference File", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var build = Path.GetFileNameWithoutExtension(lines[index + 1].Trim().Replace('\\', '/'));
            if (GenomeAccession(build) is { } accession)
            {
                return accession;
            }
        }

        return null;
    }

    /// <summary>
    /// The catalogue's genome accession for a reference build named the way NextGENe names it, or
    /// null when the build is not one this adapter knows.
    /// </summary>
    private static string? GenomeAccession(string build) => build switch
    {
        _ when build.Contains("v37", StringComparison.OrdinalIgnoreCase) => "GRCh37",
        _ when build.Contains("hg19", StringComparison.OrdinalIgnoreCase) => "GRCh37",
        _ when build.Contains("v38", StringComparison.OrdinalIgnoreCase) => "GRCh38",
        _ when build.Contains("hg38", StringComparison.OrdinalIgnoreCase) => "GRCh38",
        _ => null,
    };

    /// <summary>
    /// What an analysis output is, by filename. Anything unrecognised is skipped rather than stored as
    /// <c>Other</c>: the folder is full of logs, settings and intermediate tables that are not
    /// artifacts anyone would ask for, and recording them would claim formats nobody stored.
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
        // sources, and their numbers are stored as quality metrics rather than as a role)
        // and never the `_settings` dumps either — the pipeline writes one next to every report,
        // naming the .ini template it used. Recording those as reports tripled the variant-report
        // count and doubled the coverage-report count in the production corpus.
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

    private static string? ReadFirst(string directory, string pattern) =>
        EnumerateFiles(directory, pattern).OrderBy(path => path, StringComparer.Ordinal).FirstOrDefault() is { } path
            ? MmciSourceValues.ReadLegacyText(path)
            : null;

    private static IEnumerable<string> EnumerateFiles(string directory, string pattern, bool recursive = false)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            // Case-insensitive so the same code finds `.BAM` on a case-sensitive Linux server.
            var options = new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                RecurseSubdirectories = recursive,
            };
            return Directory.EnumerateFiles(directory, pattern, options);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }
}
