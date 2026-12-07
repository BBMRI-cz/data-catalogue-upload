using ErrorOr;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain.Common;
using SequencingApi.Domain.Libraries;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Domain.Runs;

namespace SequencingApi.Infrastructure.DataSource.Mmci;

/// <summary>
/// Reads MMCI's organised sequencing tree into domain aggregates — the first implementation of
/// <see cref="ISequencingDataSource"/>, and the only place this service knows anything about how MMCI
/// arranges its files.
/// </summary>
/// <remarks>
/// The tree is organised by run: year, then instrument, then (for MiSeq) how complete the run is, then
/// one folder per run holding one folder per sample. The domain is organised the same way — a run
/// owns its run-samples — so each run folder becomes one run aggregate. The libraries table and the
/// pseudonymizer's mapping sit outside the tree and become aggregates of their own.
/// <para>
/// The guiding rule throughout, taken from the source survey: the folder tree is the truth about what
/// data exists, not the sample sheet, and almost every "always" — always paired-end, always two read
/// files, one run in one place — is violated somewhere in the corpus.
/// </para>
/// </remarks>
internal sealed class MmciSequencingDataSource : ISequencingDataSource
{
    private const string SamplesFolder = "Samples";
    private const string NextSeqFolder = "NextSeq";
    private const string MiSeqFolder = "MiSEQ";

    /// <summary>
    /// Top-level folders that are not part of the year tree. <c>errors/</c> holds runs that failed to
    /// organise — every one of which also exists, properly organised, in the tree — and <c>backups/</c>
    /// holds raw copies of runs already processed. Serving either would double-count the corpus.
    /// </summary>
    private static readonly string[] ExcludedTopLevelFolders = ["backups", "errors", "logs"];

    private readonly string _organisedRunsPath;
    private readonly string _librariesPath;
    private readonly string _mappingTablePath;

    public MmciSequencingDataSource(string organisedRunsPath, string librariesPath, string mappingTablePath)
    {
        _organisedRunsPath = organisedRunsPath;
        _librariesPath = librariesPath;
        _mappingTablePath = mappingTablePath;
    }

    public string Name => $"mmci:{_organisedRunsPath}";

    public ErrorOr<RecordReadResult> ReadRecords(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_organisedRunsPath))
        {
            return Error.Failure(
                "Sequencing.DirectoryMissing",
                $"sequencing data directory not found: {_organisedRunsPath}");
        }

        var errors = new List<RecordReadError>();
        var runFolders = DiscoverRunFolders(errors);
        if (runFolders.Count == 0)
        {
            return Error.Failure("Sequencing.NoRuns", $"no sequencing runs found in: {_organisedRunsPath}");
        }

        // The libraries table is optional: without it no run-sample is linked to a library, which the
        // model can express — unlike a failed ingest, which loses the sequencing data too.
        var (libraryRows, libraryProblems) = MmciLibrariesTableReader.ReadDirectory(_librariesPath);
        Report(errors, _librariesPath, libraryProblems);
        var (libraries, libraryIdByRow) = BuildLibraries(libraryRows, errors);

        // The mapping table is not optional; see ReadMappingTable. Read before the tree walk so the
        // refusal costs seconds rather than the minutes the walk takes.
        var mappingTable = ReadMappingTable(errors);
        if (mappingTable.IsError)
        {
            return mappingTable.Errors;
        }

        var runs = new List<SequencingRunAggregate>();
        foreach (var folder in runFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadRun(folder, libraryRows, libraryIdByRow, runs, errors);
        }

        var mappings = BuildMappings(mappingTable.Value, errors);

        return new RecordReadResult(runs, libraries, mappings, errors);
    }

    /// <summary>
    /// Walk the year tree and return one entry per run, de-duplicated by run id.
    /// </summary>
    /// <remarks>
    /// De-duplication is not optional: a run id can appear under two different completeness folders,
    /// and a run is stored once. The copy with more sample folders wins, because the reason a run is
    /// filed twice is that one copy is the incomplete one.
    /// </remarks>
    private List<MmciRunFolder> DiscoverRunFolders(List<RecordReadError> errors)
    {
        var byRunId = new Dictionary<string, MmciRunFolder>(StringComparer.Ordinal);

        foreach (var yearPath in Subdirectories(_organisedRunsPath))
        {
            var year = Path.GetFileName(yearPath);
            if (ExcludedTopLevelFolders.Contains(year, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            // Year buckets are four digits; anything else at this level is not part of the tree.
            if (year.Length != 4 || !year.All(char.IsAsciiDigit))
            {
                continue;
            }

            foreach (var machinePath in Subdirectories(yearPath))
            {
                var machine = Path.GetFileName(machinePath);
                var isNextSeq = machine.Equals(NextSeqFolder, StringComparison.OrdinalIgnoreCase);
                var isMiSeq = machine.Equals(MiSeqFolder, StringComparison.OrdinalIgnoreCase);
                if (!isNextSeq && !isMiSeq)
                {
                    continue;
                }

                // NextSeq runs sit directly under the machine; MiSeq adds a completeness level.
                if (isNextSeq)
                {
                    foreach (var runPath in Subdirectories(machinePath))
                    {
                        Keep(byRunId, new MmciRunFolder(runPath, "nextseq"), errors);
                    }

                    continue;
                }

                foreach (var subtypePath in Subdirectories(machinePath))
                {
                    var subtype = Path.GetFileName(subtypePath);
                    foreach (var runPath in Subdirectories(subtypePath))
                    {
                        Keep(byRunId, new MmciRunFolder(runPath, subtype), errors);
                    }
                }
            }
        }

        return [.. byRunId.Values.OrderBy(folder => folder.RunId, StringComparer.Ordinal)];
    }

    private void Keep(Dictionary<string, MmciRunFolder> byRunId, MmciRunFolder folder, List<RecordReadError> errors)
    {
        if (!byRunId.TryGetValue(folder.RunId, out var existing))
        {
            byRunId[folder.RunId] = folder;
            return;
        }

        var (winner, loser) = folder.SampleFolderCount > existing.SampleFolderCount
            ? (folder, existing)
            : (existing, folder);

        byRunId[folder.RunId] = winner;
        errors.Add(new RecordReadError(
            Name,
            Relative(loser.Path),
            $"run {folder.RunId} found in more than one place; kept {Relative(winner.Path)} "
            + $"({winner.SampleFolderCount} sample folders) over {loser.SampleFolderCount}"));
    }

    private void ReadRun(
        MmciRunFolder folder,
        IReadOnlyList<MmciLibraryRow> libraryRows,
        IReadOnlyDictionary<MmciLibraryRow, LibraryId> libraryIdByRow,
        List<SequencingRunAggregate> runs,
        List<RecordReadError> errors)
    {
        var sheet = ReadSampleSheet(folder.Path);

        // Read ahead of the run itself: matching a sample folder to its library needs the date.
        var runDate = MmciRunMetadataReader.RunDate(folder.Path, folder.RunId);

        var samplesPath = Path.Join(folder.Path, SamplesFolder);
        ReportRepeatedSheetRows(sheet, samplesPath, errors);
        var seenInTree = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runSamples = new List<RunSample>();

        foreach (var samplePath in Subdirectories(samplesPath))
        {
            var pseudonym = Path.GetFileName(samplePath);
            seenInTree.Add(pseudonym);

            // The library is recorded nowhere in the run, so it is matched here, from the parameters
            // file the pipeline wrote or the run's experiment name. The file's text is stored too, as
            // the run-sample's library clue, so the match can be re-checked against what it read.
            var libraryClue = ReadParametersFile(samplePath);
            var matched = MmciPanelMatcher.Match(libraryRows, libraryClue, sheet.ExperimentName, runDate);
            LibraryId? libraryId = matched is not null && libraryIdByRow.TryGetValue(matched, out var id) ? id : null;

            var runSample = RunSample.Create(
                pseudonym,
                libraryClue,
                libraryId,
                MmciSampleFolderReader.ReadAnalysis(samplePath));

            if (runSample.IsError)
            {
                errors.Add(new RecordReadError(Name, Relative(samplePath), Describe(runSample.Errors)));
                continue;
            }

            runSamples.Add(runSample.Value);
        }

        // The other half of the reconciliation: the sheet promised a sample the tree never produced.
        foreach (var missing in sheet.Rows.Where(row => !seenInTree.Contains(row.SampleId)))
        {
            errors.Add(new RecordReadError(
                Name,
                Relative(Path.Join(samplesPath, missing.SampleId)),
                "sample listed in the sample sheet has no folder in the run"));
        }

        var run = MmciRunMetadataReader.Read(folder.Path, folder.RunId, folder.SourceClass, sheet, runSamples);
        if (run.IsError)
        {
            errors.Add(new RecordReadError(Name, Relative(folder.Path), Describe(run.Errors)));
            return;
        }

        runs.Add(run.Value);
    }

    /// <summary>
    /// Report a sample the run's sample sheet lists more than once.
    /// </summary>
    /// <remarks>
    /// The sheet is not what decides which samples a run holds — the folders are — so a repeated line
    /// changes nothing that is stored. It is reported because it is the source's own inconsistency,
    /// and the same sheet is what the operators fill the experiment name in.
    /// </remarks>
    private void ReportRepeatedSheetRows(MmciSampleSheet sheet, string samplesPath, List<RecordReadError> errors)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in sheet.Rows)
        {
            if (!seen.Add(row.SampleId))
            {
                errors.Add(new RecordReadError(
                    Name,
                    Relative(Path.Join(samplesPath, row.SampleId)),
                    "sample listed more than once in the sample sheet; the first row was used"));
            }
        }
    }

    /// <summary>
    /// One library per row of the libraries table, keyed by the id the library computes from its name
    /// and start date, together with the id each row was given, for the matcher's answers.
    /// </summary>
    /// <remarks>
    /// Two rows that give the same id are one library listed twice: the first is kept and the second
    /// is reported. A run-sample matched to the second still links to that id, which is the library
    /// of the same name and window.
    /// </remarks>
    private (List<LibraryAggregate> Libraries, Dictionary<MmciLibraryRow, LibraryId> IdByRow) BuildLibraries(
        IReadOnlyList<MmciLibraryRow> rows,
        List<RecordReadError> errors)
    {
        var libraries = new List<LibraryAggregate>();
        var idByRow = new Dictionary<MmciLibraryRow, LibraryId>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<LibraryId>();

        foreach (var row in rows)
        {
            var library = LibraryAggregate.Create(
                row.PanelName,
                availableFrom: row.AvailableFrom,
                availableTo: row.AvailableTo,
                abbreviation: row.Abbreviation,
                matchText: row.ParametersText,
                genes: row.Genes,
                inputAmount: row.InputAmount,
                libraryPrepKit: row.LibraryPrepKit,
                pcrFree: row.PcrFree,
                targetEnrichmentKit: row.TargetEnrichmentKit,
                umiPresent: row.UmiPresent,
                intendedInsertSize: row.IntendedInsertSize,
                intendedReadLength: row.IntendedReadLength);

            if (library.IsError)
            {
                errors.Add(new RecordReadError(Name, row.PanelName, Describe(library.Errors)));
                continue;
            }

            idByRow[row] = library.Value.Id;
            if (!seen.Add(library.Value.Id))
            {
                errors.Add(new RecordReadError(
                    Name,
                    row.PanelName,
                    $"library {library.Value.Id} is listed more than once in the libraries table; the first row was used"));
                continue;
            }

            libraries.Add(library.Value);
        }

        return (libraries, idByRow);
    }

    /// <summary>
    /// Every entry of the mapping, whether or not a sample folder carries its pseudonym: an entry is
    /// stored as read, and only a lookup decides what it reaches.
    /// </summary>
    private List<PredictiveMappingAggregate> BuildMappings(MmciMappingTable mappingTable, List<RecordReadError> errors)
    {
        var mappings = new List<PredictiveMappingAggregate>();

        foreach (var entry in mappingTable.Entries)
        {
            var mapping = PredictiveMappingAggregate.Create(entry.PseudonymizedPredictiveNumber, entry.RealPredictiveNumber);
            if (mapping.IsError)
            {
                errors.Add(new RecordReadError(Name, entry.PseudonymizedPredictiveNumber, Describe(mapping.Errors)));
                continue;
            }

            mappings.Add(mapping.Value);
        }

        return mappings;
    }

    /// <summary>
    /// Read the predictive-number mapping, which ingestion cannot proceed without.
    /// </summary>
    /// <remarks>
    /// Required rather than optional. Every ingest replaces the stored mapping, so falling back to an
    /// empty table would erase the one route the uploader joins on, for every sample at once, the
    /// first time the mapping file is briefly unreadable. Nothing downstream can distinguish that from
    /// a corpus that genuinely has no mapping.
    /// <para>
    /// Refusing to ingest keeps the stored data intact and says why, which is the safe direction:
    /// stale sequencing data is a smaller harm than sequencing data no patient can be matched to.
    /// </para>
    /// </remarks>
    private ErrorOr<MmciMappingTable> ReadMappingTable(List<RecordReadError> errors)
    {
        var path = Path.Join(_mappingTablePath, MmciMappingTableReader.FileName);
        if (!File.Exists(path))
        {
            return Error.Failure(
                "Sequencing.MappingTableMissing",
                $"predictive-number mapping table not found: {path}. Ingestion cannot proceed without "
                + "it — no sample could be found by its predictive number, which is the only field "
                + "the patient data can be joined on.");
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (IOException exception)
        {
            return Error.Failure(
                "Sequencing.MappingTableUnreadable",
                $"predictive-number mapping table unreadable: {path}: {exception.Message}");
        }

        var (table, problems) = MmciMappingTableReader.Read(json);

        // A table that parsed to nothing is the same catastrophe as an absent one, so it is refused
        // on the same grounds rather than reported and walked past.
        if (table.Count == 0)
        {
            return Error.Failure(
                "Sequencing.MappingTableEmpty",
                $"predictive-number mapping table has no usable entries: {path}. "
                + string.Join("; ", problems));
        }

        Report(errors, path, problems);
        return table;
    }

    private static string? ReadParametersFile(string samplePath)
    {
        var analysisPath = Path.Join(samplePath, "Analysis");
        if (!Directory.Exists(analysisPath))
        {
            return null;
        }

        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        var path = Directory.EnumerateFiles(analysisPath, "*_Parameters.txt", options)
            .OrderBy(candidate => candidate, StringComparer.Ordinal)
            .FirstOrDefault();

        return path is null ? null : MmciSourceValues.ReadLegacyText(path);
    }

    private void Report(List<RecordReadError> errors, string reference, IReadOnlyList<string> problems) =>
        errors.AddRange(problems.Select(problem => new RecordReadError(Name, reference, problem)));

    private static IEnumerable<string> Subdirectories(string path)
    {
        if (!Directory.Exists(path))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateDirectories(path).OrderBy(entry => entry, StringComparer.Ordinal);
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

    private static MmciSampleSheet ReadSampleSheet(string runPath)
    {
        var path = Path.Join(runPath, MmciSampleSheetReader.FileName);
        return File.Exists(path) && MmciSourceValues.ReadLegacyText(path) is { } content
            ? MmciSampleSheetReader.Read(content)
            : MmciSampleSheet.Empty;
    }

    private string Relative(string path) =>
        Path.GetRelativePath(_organisedRunsPath, path).Replace('\\', '/');

    private static string Describe(IReadOnlyList<Error> errors) =>
        string.Join("; ", errors.Select(error => error.Description));
}
