using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// Folder records at <see cref="Extractor.Extract"/>: a table whose records are the folders its globs find,
/// read one folder level at a time, and the lines that read a folder record - its folder's name, a file
/// inside it, and the names of the files it holds.
/// </summary>
public sealed class FolderRecordTests
{
    /// <summary>
    /// Runs; the samples under each run; each sample's analysis and the analysis's metrics, both one-to-one
    /// (their primary key is their foreign key); notes under each run, one-to-many; and libraries, read as
    /// XML items.
    /// </summary>
    private static readonly TargetSchema Schema = TargetSchema.Parse("""
        {
          "name": "test-api",
          "version": 1,
          "tables": {
            "run": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "run_id", "type": "string", "constraints": { "required": true } },
                { "name": "source_class", "type": "string" },
                { "name": "instrument", "type": "string" },
                { "name": "lanes", "type": "integer" }
              ],
              "primaryKey": ["run_id"]
            },
            "sample": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "run_id", "type": "string", "constraints": { "required": true } },
                { "name": "sample_id", "type": "string", "constraints": { "required": true } },
                { "name": "clue", "type": "string" }
              ],
              "primaryKey": ["run_id", "sample_id"],
              "foreignKeys": [
                { "fields": ["run_id"], "reference": { "resource": "run", "fields": ["run_id"] } }
              ]
            },
            "analysis": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "run_id", "type": "string", "constraints": { "required": true } },
                { "name": "sample_id", "type": "string", "constraints": { "required": true } },
                { "name": "reference", "type": "string" },
                { "name": "file_names", "type": "list", "itemType": "string" }
              ],
              "primaryKey": ["run_id", "sample_id"],
              "foreignKeys": [
                { "fields": ["run_id", "sample_id"], "reference": { "resource": "sample", "fields": ["run_id", "sample_id"] } }
              ]
            },
            "metrics": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "run_id", "type": "string", "constraints": { "required": true } },
                { "name": "sample_id", "type": "string", "constraints": { "required": true } },
                { "name": "depth", "type": "number" }
              ],
              "primaryKey": ["run_id", "sample_id"],
              "foreignKeys": [
                { "fields": ["run_id", "sample_id"], "reference": { "resource": "analysis", "fields": ["run_id", "sample_id"] } }
              ]
            },
            "note": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "run_id", "type": "string", "constraints": { "required": true } },
                { "name": "text", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["run_id"], "reference": { "resource": "run", "fields": ["run_id"] } }
              ]
            },
            "library": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "name", "type": "string" },
                { "name": "genes", "type": "list", "itemType": "string" }
              ]
            }
          }
        }
        """).Value;

    [Fact]
    public void EachFolderAGlobFindsIsARecordNamedByItsPathRelativeToTheDataDirectory()
    {
        using var data = new DataDirectory().WithFolder("runs/R1").WithFolder("runs/R2");

        var result = Extract(data, Run("""["runs/*"]""", ("run_id", FolderName(0))));

        Assert.Empty(result.Errors);
        Assert.Equal(["R1", "R2"], result.Records.Select(run => run.GetString("run_id")));
        Assert.Equal(["runs/R1", "runs/R2"], result.Records.Select(run => run.DataFile));
        Assert.All(result.Records, run => Assert.Equal("run", run.Table));
    }

    [Fact]
    public void AFolderIsARecordWhenItsWholePathFitsAGlobReadOneLevelAtATime()
    {
        using var data = new DataDirectory()
            .WithFolder("organised-runs/2024/MiSEQ/research/R1")
            .WithFolder("organised-runs/2024/NextSeq/R2/Samples/S1")
            .WithFolder("organised-runs/2024/MiSEQ/R3")
            .WithFolder("organised-runs/2024/MiSEQ/research/R4/deeper/R5")
            .WithFolder("organised-runs/2024/backups/R6")
            .WithFolder("organised-runs/R7");

        var result = Extract(data, Run("""["organised-runs/*/MiSEQ/*/*", "organised-runs/*/NextSeq/*"]""", ("run_id", FolderName(0))));

        // R3 sits a level too shallow for the MiSEQ shape, R5 and S1 too deep, and R6 and R7 fit no shape.
        Assert.Empty(result.Errors);
        Assert.Equal(
            ["organised-runs/2024/MiSEQ/research/R1", "organised-runs/2024/MiSEQ/research/R4", "organised-runs/2024/NextSeq/R2"],
            result.Records.Select(run => run.DataFile));
    }

    [Fact]
    public void AFixedNameMatchesAFolderWhateverItsCase()
    {
        using var data = new DataDirectory().WithFolder("runs/MiSEQ/R1").WithFolder("runs/miseq/R2").WithFolder("runs/MiSeq/R3");

        var result = Extract(data, Run("""["RUNS/MiSeq/*"]""", ("run_id", FolderName(0))));

        Assert.Equal(["R1", "R3", "R2"], result.Records.Select(run => run.GetString("run_id")));
    }

    [Fact]
    public void AWildcardMatchesWithinOneFolderName()
    {
        using var data = new DataDirectory().WithFolder("runs/240101_M1").WithFolder("runs/240102_M2").WithFolder("runs/old_M3");

        var result = Extract(data, Run("""["runs/24????_*"]""", ("run_id", FolderName(0))));

        Assert.Equal(["240101_M1", "240102_M2"], result.Records.Select(run => run.GetString("run_id")));
    }

    [Fact]
    public void AFolderTwoGlobsFindIsOneRecord()
    {
        using var data = new DataDirectory().WithFolder("runs/NextSeq/R1").WithFolder("runs/NextSeq/R2");

        var result = Extract(data, Run("""["runs/*/*", "runs/NextSeq/R1", "runs/NEXTSEQ/*"]""", ("run_id", FolderName(0))));

        Assert.Empty(result.Errors);
        Assert.Equal(["runs/NextSeq/R1", "runs/NextSeq/R2"], result.Records.Select(run => run.DataFile));
    }

    [Fact]
    public void AFolderGlobFindsFoldersNotFiles()
    {
        using var data = new DataDirectory().WithFolder("runs/R1").With("runs/R2", "a file, not a run");

        var result = Extract(data, Run("""["runs/*"]""", ("run_id", FolderName(0))));

        Assert.Equal(["R1"], result.Records.Select(run => run.GetString("run_id")));
    }

    [Fact]
    public void FolderNameOneReadsTheFolderAboveTheRecordsAsTheDiskSpellsIt()
    {
        using var data = new DataDirectory().WithFolder("runs/2024/MiSeq/R1").WithFolder("runs/2024/NextSeq/R2");

        var result = Extract(data, Run("""["runs/*/miseq/*", "runs/*/NEXTSEQ/*"]""", ("run_id", FolderName(0)), ("source_class", FolderName(1))));

        Assert.Equal([("R1", "MiSeq"), ("R2", "NextSeq")], result.Records.Select(run => (run.GetString("run_id"), run.GetString("source_class"))));
    }

    [Fact]
    public void AFolderNameGoesThroughTheLinesHintsLikeAnyValue()
    {
        using var data = new DataDirectory().WithFolder("runs/240101_M1_0042").WithFolder("runs/unknown");

        var result = Extract(data, Run(
            """["runs/*"]""",
            ("run_id", FolderName(0)),
            ("lanes", """{ "decision": "mapped", "folder_name": 0, "match": "_([0-9]+)$", "null_values": ["unknown"] }""")));

        Assert.Equal([42, null], result.Records.Select(run => run.GetInteger("lanes")));
    }

    [Fact]
    public void AFileLineReadsTheFileOfItsKindInsideTheFolderMatchingItsNameWhateverItsCase()
    {
        using var data = new DataDirectory()
            .With("runs/R1/RunInfo.xml", RunInfo("M001"))
            .With("runs/R2/runinfo.XML", RunInfo("N002"))
            .With("runs/R3/REPORTS/R3_statistics.Xml", Statistics("4"));

        var result = Extract(data, Run(
            """["runs/*"]""",
            ("run_id", FolderName(0)),
            ("instrument", InFile("run_info", "/RunInfo/Run/Instrument")),
            ("lanes", InFile("statistics", "//Lanes"))));

        Assert.Empty(result.Errors);
        Assert.Equal(
            [("R1", "M001", null), ("R2", "N002", null), ("R3", null, 4)],
            result.Records.Select(run => (run.GetString("run_id"), run.GetString("instrument"), run.GetInteger("lanes"))));
    }

    [Fact]
    public void AMissingFileLeavesItsLinesEmptyWithoutAnError()
    {
        using var data = new DataDirectory()
            .With("runs/R1/RunInfo.xml", RunInfo("M001"))
            .With("runs/R2/Deeper/RunInfo.xml", RunInfo("M002"))
            .WithFolder("runs/R3/RunInfo.xml");

        var result = Extract(data, Run("""["runs/*"]""", ("run_id", FolderName(0)), ("instrument", InFile("run_info", "/RunInfo/Run/Instrument"))));

        // A file further down, or a folder of the file's name, is not the file.
        Assert.Empty(result.Errors);
        Assert.Equal(["M001", null, null], result.Records.Select(run => run.GetString("instrument")));
    }

    [Fact]
    public void TwoFilesMatchingOneNameLeaveItsLinesEmptyWithNoPick()
    {
        using var data = new DataDirectory()
            .With("runs/R1/RunInfo.xml", RunInfo("M001"))
            .With("runs/R1/runinfo.xml", RunInfo("M002"))
            .With("runs/R1/Reports/a_Statistics.xml", Statistics("1"))
            .With("runs/R1/Reports/b_Statistics.xml", Statistics("2"))
            .With("runs/R2/RunInfo.xml", RunInfo("M003"))
            .With("runs/R2/Reports/a_Statistics.xml", Statistics("3"));

        var result = Extract(data, Run(
            """["runs/*"]""",
            ("run_id", FolderName(0)),
            ("instrument", InFile("run_info", "/RunInfo/Run/Instrument")),
            ("lanes", InFile("statistics", "//Lanes"))));

        Assert.Empty(result.Errors);
        Assert.Equal([(null, null), ("M003", 3)], result.Records.Select(run => (run.GetString("instrument"), run.GetInteger("lanes"))));
    }

    [Theory]
    [InlineData("<RunInfo><Run>")]
    [InlineData("")]
    public void AFileThatDoesNotParseLeavesItsLinesEmptyWithoutAnError(string content)
    {
        using var data = new DataDirectory()
            .With("runs/R1/RunInfo.xml", content)
            .With("runs/R1/Reports/R1_Statistics.xml", Statistics("4"));

        var result = Extract(data, Run(
            """["runs/*"]""",
            ("run_id", FolderName(0)),
            ("instrument", InFile("run_info", "/RunInfo/Run/Instrument")),
            ("lanes", InFile("statistics", "//Lanes"))));

        // Only the lines reading the broken file lose their value.
        Assert.Empty(result.Errors);
        var run = Assert.Single(result.Records);
        Assert.Null(run.GetString("instrument"));
        Assert.Equal(4, run.GetInteger("lanes"));
    }

    [Fact]
    public void AValueFromAFileThatDoesNotDecodeFailsTheRecordNamingItsFolder()
    {
        using var data = new DataDirectory()
            .With("runs/2024/R1/Reports/R1_Statistics.xml", Statistics("four"))
            .With("runs/2024/R2/Reports/R2_Statistics.xml", Statistics("2"));

        var result = Extract(data, Run("""["runs/*/*"]""", ("run_id", FolderName(0)), ("lanes", InFile("statistics", "//Lanes"))));

        Assert.Equal(["R2"], result.Records.Select(run => run.GetString("run_id")));
        Assert.Equal(new RecordError("runs/2024/R1", "lanes", "'four' is not an integer"), Assert.Single(result.Errors));
    }

    [Fact]
    public void ANestedChildsGlobsAreReadInsideEachParentFolderWithItsParentKeyFilled()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/R1/Samples/S1")
            .WithFolder("runs/R1/samples/S2")
            .WithFolder("runs/R1/Other/S3")
            .WithFolder("runs/R2/Samples/S4")
            .WithFolder("runs/R3")
            .WithFolder("Samples/S5");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))));

        // R3 has no sample folder: it has no samples, and that is no error.
        Assert.Empty(result.Errors);
        Assert.Collection(
            result.Records,
            run => Assert.Equal([("R1", "S1"), ("R1", "S2")], Samples(run)),
            run => Assert.Equal([("R2", "S4")], Samples(run)),
            run => Assert.Empty(run.Children));
        Assert.Equal(["runs/R1/Samples/S1", "runs/R1/samples/S2", "runs/R2/Samples/S4"], result.Records.SelectMany(run => run.Children).Select(sample => sample.DataFile));
    }

    [Fact]
    public void DotIsTheParentRecordsOwnFolder()
    {
        using var data = new DataDirectory()
            .With("runs/R1/Samples/S1/Reports/S1_Statistics.xml", """<Statistics><Reference>v37</Reference></Statistics>""")
            .WithFolder("runs/R1/Samples/S2");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["."]""", ("reference", InFile("statistics", "//Reference"))));

        var analysis = Assert.Single(Assert.Single(result.Records).Children.SelectMany(sample => sample.Children));
        Assert.Equal(("R1", "S1", "v37"), (analysis.GetString("run_id"), analysis.GetString("sample_id"), analysis.GetString("reference")));
        Assert.Equal("runs/R1/Samples/S1", analysis.DataFile);
    }

    [Fact]
    public void AValueThatFailsInANestedFolderRecordFailsItsTopLevelRecordNamingTheTopLevelFolder()
    {
        using var data = new DataDirectory()
            .With("runs/R1/Samples/S1/Reports/S1_Statistics.xml", """<Statistics><Depth>deep</Depth></Statistics>""")
            .WithFolder("runs/R2/Samples/S2");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["."]""", ("reference", FolderName(0))),
            Child("metrics", """["."]""", ("depth", InFile("statistics", "//Depth"))));

        Assert.Equal(["R2"], result.Records.Select(run => run.GetString("run_id")));
        Assert.Equal(new RecordError("runs/R1", "metrics.depth", "'deep' is not a number"), Assert.Single(result.Errors));
    }

    [Fact]
    public void FileNamesListsTheFilesTheGlobsMatchInsideTheFolderByTheirPathsRelativeToIt()
    {
        using var data = new DataDirectory()
            .With("runs/R1/Samples/S1/Analysis/S1.bam", "")
            .With("runs/R1/Samples/S1/Analysis/S1.VCF", "")
            .With("runs/R1/Samples/S1/Analysis/reports/S1_Coverage.txt", "")
            .With("runs/R1/Samples/S1/Analysis/Reports/Deeper/S1_Old.txt", "")
            .With("runs/R1/Samples/S1/Analysis/Other/S1_Other.txt", "")
            .WithFolder("runs/R1/Samples/S1/Analysis/Reports/Empty");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["Analysis"]""", ("file_names", FileNames("""["*", "Reports/*", "*.vcf"]"""))));

        // Folders are not listed, nor files deeper than a glob reaches; a file two globs match is listed once.
        var analysis = Assert.Single(Assert.Single(Assert.Single(result.Records).Children).Children);
        Assert.Equal(["S1.VCF", "S1.bam", "reports/S1_Coverage.txt"], analysis.GetList("file_names"));
        Assert.Equal("runs/R1/Samples/S1/Analysis", analysis.DataFile);
    }

    [Fact]
    public void FileNamesGoThroughTheLinesHintsItemByItem()
    {
        using var data = new DataDirectory()
            .With("runs/R1/Samples/S1/Analysis/S1.bam", "")
            .With("runs/R1/Samples/S1/Analysis/S1.bai", "")
            .With("runs/R1/Samples/S1/Analysis/S1.vcf", "");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["Analysis"]""", ("file_names", """{ "decision": "mapped", "file_names": ["*"], "match": "\\.(\\w+)$", "null_values": ["S1.bai"] }""")));

        var analysis = Assert.Single(Assert.Single(Assert.Single(result.Records).Children).Children);
        Assert.Equal(["bam", "vcf"], analysis.GetList("file_names"));
    }

    [Fact]
    public void AOneToOneChildThatFoundNothingIsNoRecord()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/R1/Samples/S1/Analysis")
            .With("runs/R1/Samples/S2/Analysis/S2.bam", "")
            .With("runs/R1/Samples/S3/Analysis/Reports/S3_Statistics.xml", """<Statistics><Reference>v37</Reference></Statistics>""");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["Analysis"]""", ("reference", InFile("statistics", "//Reference")), ("file_names", FileNames("""["*"]"""))),
            Child("metrics", """["."]""", ("depth", InFile("statistics", "//Depth"))));

        // The keys the engine fills are the sample's, so S1's analysis found nothing; no analysis found a depth.
        var samples = Assert.Single(result.Records).Children;
        Assert.Equal([0, 1, 1], samples.Select(sample => sample.Children.Count));
        Assert.Equal(["S2.bam"], samples[1].Children[0].GetList("file_names"));
        Assert.Equal("v37", samples[2].Children[0].GetString("reference"));
        Assert.All(samples.SelectMany(sample => sample.Children), analysis => Assert.Empty(analysis.Children));
    }

    [Fact]
    public void AOneToOneChildWithARecordUnderItIsARecordThoughItFoundNothingItself()
    {
        using var data = new DataDirectory().With("runs/R1/Samples/S1/Analysis/Reports/S1_Statistics.xml", """<Statistics><Depth>31.5</Depth></Statistics>""");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["Analysis"]""", ("reference", InFile("run_info", "//Reference"))),
            Child("metrics", """["."]""", ("depth", InFile("statistics", "//Depth"))));

        var analysis = Assert.Single(Assert.Single(Assert.Single(result.Records).Children).Children);
        Assert.Null(analysis.GetString("reference"));
        Assert.Equal(31.5, Assert.Single(analysis.Children).GetNumber("depth"));
    }

    [Fact]
    public void AOneToManyChildThatFoundNothingIsStillARecord()
    {
        using var data = new DataDirectory().WithFolder("runs/R1/Notes/N1").WithFolder("runs/R1/Notes/N2");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("note", """["Notes/*"]""", ("text", InFile("run_info", "//Note"))));

        var notes = Assert.Single(result.Records).Children;
        Assert.Equal([("R1", null), ("R1", null)], notes.Select(note => (note.GetString("run_id"), note.GetString("text"))));
    }

    [Fact]
    public void AOneToOneChildThatIsNoRecordDoesNotCountInTheGapList()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/R1/Samples/S1/Analysis")
            .With("runs/R1/Samples/S2/Analysis/S2.bam", "")
            .WithFolder("runs/R1/Notes/N1");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Child("sample", """["Samples/*"]""", ("sample_id", FolderName(0))),
            Child("analysis", """["Analysis"]""", ("reference", InFile("statistics", "//Reference")), ("file_names", FileNames("""["*"]"""))),
            Child("metrics", """["."]""", ("depth", InFile("statistics", "//Depth"))),
            Child("note", """["Notes/*"]""", ("text", InFile("run_info", "//Note"))));

        // One analysis is a record, and no metrics is: a table that read no records lists nothing.
        Assert.Equal(
            [new EmptyColumn("analysis.reference", 1, 1), new EmptyColumn("note.text", 1, 1)],
            result.Gaps.FoundNothing);
    }

    [Fact]
    public void ATopLevelGlobThatMatchesNoFolderStopsTheExtraction()
    {
        using var data = new DataDirectory().WithFolder("runs/MiSEQ/R1").With("runs/NextSeq", "a file, not a folder");

        var result = TryExtract(data, Run("""["runs/MiSEQ/*", "runs/NextSeq/*"]""", ("run_id", FolderName(0))));

        Assert.True(result.IsError);
        Assert.Equal("Extraction.NoFolders", result.FirstError.Code);
        Assert.Equal($"tables.run.record.folders: no folder matches 'runs/NextSeq/*' in {data.Path}", result.FirstError.Description);
    }

    [Fact]
    public void AMissingDataDirectoryStopsTheExtraction()
    {
        using var data = new DataDirectory();
        var missing = Path.Join(data.Path, "missing");

        var result = Extractor.Extract(
            ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText([Run("""["runs/*"]""", ("run_id", FolderName(0)))]))),
            Schema,
            missing,
            default);

        Assert.True(result.IsError);
        Assert.Equal("Extraction.DirectoryMissing", result.FirstError.Code);
        Assert.Equal($"tables.run.record.folders: directory not found: {missing}", result.FirstError.Description);
    }

    [Fact]
    public void AKeyReadFromTwoFoldersUnderOnceIsOneErrorNamingBothAndNeitherCopyIsReturned()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/MiSEQ/research/R1")
            .WithFolder("runs/MiSEQ/diagnostics/R1")
            .WithFolder("runs/MiSEQ/diagnostics/R2");

        var result = Extract(data, Run("""["runs/MiSEQ/*/*"]""", ("run_id", FolderName(0))));

        Assert.Equal(["R2"], result.Records.Select(run => run.GetString("run_id")));
        Assert.Equal(
            new RecordError(
                "runs/MiSEQ/diagnostics/R1",
                "run_id",
                "'R1' appears in 2 records (runs/MiSEQ/diagnostics/R1, runs/MiSEQ/research/R1), and run repeats once, so none of them is read"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void FolderRecordsAndItemRecordsAreReadSideBySide()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/R1")
            .With("libraries/v1.xml", """<libraries><library name="L1"><gene>BRCA1</gene><gene>TP53</gene></library></libraries>""");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Table(
                "library",
                """{ "file": "libraries", "select": "/libraries/library" }""",
                [("name", """{ "decision": "mapped", "select": "@name" }"""), ("genes", """{ "decision": "mapped", "select": "gene" }""")]));

        Assert.Equal([("run", "runs/R1"), ("library", "libraries/v1.xml")], result.Records.Select(record => (record.Table, record.DataFile)));
        Assert.Equal(["BRCA1", "TP53"], result.Records[1].GetList("genes"));
    }

    [Fact]
    public void AByKeyChildReadFromFoldersIsReadFromTheDataDirectoryAndAttachedToItsParent()
    {
        using var data = new DataDirectory()
            .WithFolder("runs/R1")
            .WithFolder("runs/R2")
            .WithFolder("samples/R2/S1")
            .WithFolder("samples/R1/S2")
            .WithFolder("samples/R9/S3");

        var result = Extract(
            data,
            Run("""["runs/*"]""", ("run_id", FolderName(0))),
            Table("sample", """{ "join": "by_key", "folders": ["samples/*/*"] }""", [("run_id", FolderName(1)), ("sample_id", FolderName(0))]));

        Assert.Collection(
            result.Records,
            run => Assert.Equal([("R1", "S2")], Samples(run)),
            run => Assert.Equal([("R2", "S1")], Samples(run)));
        Assert.Equal(["samples/R1/S2", "samples/R2/S1"], result.Records.SelectMany(run => run.Children).Select(sample => sample.DataFile));
        Assert.Equal(new RecordError("samples/R9/S3", "sample.run_id", "'R9' matches no run record"), Assert.Single(result.Errors));
    }

    private static ExtractionResult Extract(DataDirectory data, params string[] tables)
    {
        var result = TryExtract(data, tables);
        Assert.False(result.IsError, Describe(result));
        return result.Value;
    }

    private static ErrorOr<ExtractionResult> TryExtract(DataDirectory data, params string[] tables) =>
        Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(tables))), Schema, data.Path, default);

    /// <summary>
    /// An extraction file mapping <paramref name="tables"/>, with three file kinds: <c>run_info</c> and
    /// <c>statistics</c>, read inside a folder record, and <c>libraries</c>, whose records are XML items.
    /// </summary>
    private static string ExtractionFileText(string[] tables) => $$"""
        {
          "format_version": 1,
          "source": "test-source",
          "schema": "test-api@1",
          "files": {
            "run_info": { "reader": "xml", "name": "RunInfo.xml" },
            "statistics": { "reader": "xml", "name": "Reports/*_Statistics.xml" },
            "libraries": { "reader": "xml", "name": "libraries/*.xml" }
          },
          "tables": { {{string.Join(", ", tables)}} }
        }
        """;

    /// <summary>The <c>run</c> table, whose records are the folders <paramref name="folders"/> finds.</summary>
    private static string Run(string folders, params (string Column, string Line)[] lines) =>
        Table("run", $$"""{ "folders": {{folders}} }""", lines);

    /// <summary>A nested child table, whose records are the folders <paramref name="folders"/> finds in each parent record's folder.</summary>
    private static string Child(string table, string folders, params (string Column, string Line)[] lines) =>
        Table(table, $$"""{ "join": "nested", "folders": {{folders}} }""", lines);

    private static string Table(string table, string record, (string Column, string Line)[] lines) =>
        $$"""
        "{{table}}": { "record": {{record}}, "columns": { {{string.Join(", ", lines.Select(line => $"\"{line.Column}\": {line.Line}"))}} } }
        """;

    private static string FolderName(int level) => $$"""{ "decision": "mapped", "folder_name": {{level}} }""";

    private static string FileNames(string globs) => $$"""{ "decision": "mapped", "file_names": {{globs}} }""";

    private static IEnumerable<(string?, string?)> Samples(ExtractedRecord run) =>
        run.Children.Select(sample => (sample.GetString("run_id"), sample.GetString("sample_id")));

    private static string InFile(string file, string select) => $$"""{ "decision": "mapped", "file": "{{file}}", "select": "{{select}}" }""";

    private static string RunInfo(string instrument) =>
        $"""<?xml version="1.0" encoding="utf-8"?><RunInfo><Run><Instrument>{instrument}</Instrument></Run></RunInfo>""";

    private static string Statistics(string lanes) =>
        $"""<?xml version="1.0" encoding="utf-8"?><Statistics><Lanes>{lanes}</Lanes></Statistics>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
