using ErrorOr;
using SequencingApi.Domain;
using SequencingApi.Domain.Runs;

namespace SequencingApi.Infrastructure.DataSource.Mmci;

/// <summary>
/// Reads the analysis in one <c>Samples/&lt;pseudonymized predictive number&gt;/</c> folder: which
/// pipeline ran, against which reference, the names of the files it left, and its quality metrics.
/// Which kinds of output those files are is the analysis's own rule, computed from the names.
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

        // Every file at any depth, named relative to the analysis folder with '/' between folders, in
        // path order, so the names - and the roles the analysis computes from them - come out in the
        // same order on every ingest.
        var fileNames = EnumerateFiles(analysisPath, "*", recursive: true)
            .Select(path => Path.GetRelativePath(analysisPath, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        // A failed metrics parse costs the metrics, not the analysis: the alignment and variant files
        // are still real, and dropping them because one statistics line was malformed loses more.
        var quality = ReadQuality(analysisPath) is { IsError: false } parsed ? parsed.Value : null;

        var analysis = Analysis.Create(
            PipelineName,
            referenceGenome: ReferenceGenome(analysisPath),
            fileNames: fileNames,
            quality: quality);

        // An Analysis folder holding no file that gives a role, and no metrics, is not an analysis.
        return analysis is { IsError: false, Value: { FileRoles.Count: > 0 } or { Quality: not null } }
            ? analysis.Value
            : null;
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
