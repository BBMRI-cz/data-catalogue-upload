using SequencingApi.Infrastructure.DataSource.Mmci;
using Xunit;

namespace SequencingApi.UnitTests;

/// <summary>
/// Sample-sheet parsing. The sheet is an INI-style CSV whose sections mean different things, and whose
/// <c>[Data]</c> columns differ by instrument — NextSeq adds a DNA/RNA column that MiSeq has no
/// concept of — so the sample id is read by column name.
/// </summary>
public sealed class MmciSampleSheetReaderTests
{
    private const string MiSeqSheet = """
        [Header]
        IEMFileVersion,4
        Experiment Name,HyperCap-EP-240103
        Workflow,GenerateFASTQ
        Application,FASTQ Only
        Assay,KAPA HyperPlus
        Chemistry,Amplicon

        [Reads]
        151
        151

        [Settings]
        Adapter,CTGTCTCTTATACACATCT

        [Data]
        Sample_ID,Sample_Name,I7_Index_ID,index
        mmci_predictive_0001,S1,N701,TAAGGCGA
        mmci_predictive_0002,S2,N702,CGTACTAG
        """;

    private const string NextSeqSheet = """
        [Header]
        Experiment Name,TSO500_Run2024_9

        [Data]
        Sample_ID,Sample_Type,Pair_ID,index
        mmci_predictive_0001,DNA,P1,TAAGGCGA
        mmci_predictive_0009,RNA,P1,CGTACTAG
        """;

    [Fact]
    public void ReadsTheExperimentNameTheLibraryIsMatchedBy()
    {
        Assert.Equal("HyperCap-EP-240103", MmciSampleSheetReader.Read(MiSeqSheet).ExperimentName);
        Assert.Equal("TSO500_Run2024_9", MmciSampleSheetReader.Read(NextSeqSheet).ExperimentName);
    }

    [Fact]
    public void ReadsTheDataRowsInOrder()
    {
        var sheet = MmciSampleSheetReader.Read(MiSeqSheet);

        Assert.Equal(["mmci_predictive_0001", "mmci_predictive_0002"], sheet.Rows.Select(row => row.SampleId));
    }

    [Fact]
    public void TheSampleIdIsFoundByNameNotByPosition()
    {
        // NextSeq puts other columns ahead of it: reading by index would take the index sequence.
        var reordered = MmciSampleSheetReader.Read("""
            [Data]
            index,Sample_Type,Sample_ID
            TAAGGCGA,RNA,mmci_predictive_0042
            """);

        Assert.Equal("mmci_predictive_0042", Assert.Single(reordered.Rows).SampleId);
    }

    [Fact]
    public void QuotedCellsKeepTheirCommas()
    {
        var sheet = MmciSampleSheetReader.Read("""
            [Header]
            Experiment Name,"HyperCap, second attempt"
            """);

        Assert.Equal("HyperCap, second attempt", sheet.ExperimentName);
    }

    [Fact]
    public void UnknownSectionsAreSkippedRatherThanFailingTheParse()
    {
        var sheet = MmciSampleSheetReader.Read("""
            [SomethingNew]
            whatever,1

            [Data]
            Sample_ID
            mmci_predictive_0001
            """);

        Assert.Single(sheet.Rows);
    }

    [Fact]
    public void AnEmptyOrHeaderlessSheetYieldsNoRowsRatherThanThrowing()
    {
        Assert.Empty(MmciSampleSheetReader.Read(string.Empty).Rows);
        Assert.Empty(MmciSampleSheetReader.Read("[Data]").Rows);
        Assert.Null(MmciSampleSheetReader.Read(string.Empty).ExperimentName);
    }

    [Fact]
    public void ToleratesMixedLineEndings()
    {
        var sheet = MmciSampleSheetReader.Read("[Data]\r\nSample_ID\rmmci_predictive_0001\nmmci_predictive_0002");

        Assert.Equal(2, sheet.Rows.Count);
    }
}
