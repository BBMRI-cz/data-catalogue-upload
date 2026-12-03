using System.Security.Cryptography;
using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Domain;
using BiobankApi.Domain.Patients;
using BiobankApi.Infrastructure.Extraction;
using BiobankApi.Infrastructure.Xml;
using ExtractionEngine;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// The engine-backed <see cref="IPatientExportSource"/>: MMCI's extraction file, run by the extraction
/// engine against biobank_api's target schema over recorded exports, bound into patients the way
/// <see cref="XmlExportParser"/> binds them. It reads the patient header so far; samples and specimens
/// come with the child tables.
/// </summary>
public sealed class ExtractionPatientSourceTests
{
    private static readonly string ExportsPath = ExportDirectory.RecordedExports;
    private static readonly string MmciExtractionFile = ExportDirectory.MmciExtractionFile;

    [Fact]
    public void ReadsThePatientHeaderOfARecordedExport()
    {
        using var exports = new ExportDirectory().WithRecorded("06_lts_no_sts.xml");

        var result = Parse(exports);

        var patient = Assert.Single(result.Patients);
        Assert.Equal("173254", patient.Id.Value);
        Assert.Equal("MOU", patient.Biobank);
        Assert.True(patient.Consent);
        Assert.Equal(Sex.Female, patient.Sex);
        Assert.Equal(1945, patient.BirthYear);
        Assert.Equal(9, patient.BirthMonth);
        Assert.Equal(["RDG2005041156", "RDG2019048259"], patient.AccessionNumbers);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("01_consent_false_stub.xml")]
    [InlineData("02_sts_only.xml")]
    [InlineData("03_lts_serum.xml")]
    [InlineData("04_lts_genome_accessions.xml")]
    [InlineData("05_lts_full.xml")]
    [InlineData("06_lts_no_sts.xml")]
    public void GivesTheHeaderTodaysXmlReaderGives(string export)
    {
        using var exports = new ExportDirectory().WithRecorded(export);

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Patients);
        var actual = Assert.Single(Parse(exports).Patients);

        Assert.Equal(Header(expected), Header(actual));
    }

    [Fact]
    public void AMalformedExportIsReportedAgainstItsFileAsTodaysReaderReportsIt()
    {
        using var exports = new ExportDirectory().WithRecorded("08_malformed.xml");

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Errors);
        var actual = Parse(exports);

        Assert.Empty(actual.Patients);
        var error = Assert.Single(actual.Errors);
        Assert.Equal(expected.Reference, error.Reference);
        Assert.Equal(expected.Reason, error.Reason);
    }

    [Fact]
    public void ABadValueFailsItsPatientNamingTheFileAndTheColumn()
    {
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001", sex: "X"))
            .With("BBM230301230001-000002.XML", Patient("900002"));

        var result = Parse(exports);

        Assert.Equal("900002", Assert.Single(result.Patients).Id.Value);
        var error = Assert.Single(result.Errors);
        Assert.StartsWith("extraction:", error.Source, StringComparison.Ordinal);
        Assert.Equal("BBM230301230001-000001.XML", error.Reference);
        Assert.Equal("sex: 'X' is not one of male, female", error.Reason);
    }

    [Theory]
    [InlineData("--07")]
    [InlineData("7")]
    [InlineData("--7")]
    [InlineData("+7")]
    [InlineData("--007")]
    [InlineData("--13")]
    [InlineData("-7")]
    [InlineData("--")]
    public void ReadsABirthMonthAsTodaysXmlReaderReadsIt(string month)
    {
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", month: month));

        var expected = new XmlExportParser(exports.Path).ParsePatients().Value;
        var actual = Parse(exports);

        Assert.Equal(expected.Patients.Select(patient => patient.BirthMonth), actual.Patients.Select(patient => patient.BirthMonth));
        Assert.Equal(expected.Errors.Select(error => error.Reference), actual.Errors.Select(error => error.Reference));
    }

    [Fact]
    public void ABirthMonthThatIsNotAGMonthFailsItsPatient()
    {
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", month: "July"));

        var result = Parse(exports);

        Assert.Empty(result.Patients);
        var error = Assert.Single(result.Errors);
        Assert.StartsWith("birth_month: 'July' does not match", error.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void APatientTheDomainRefusesIsReportedAgainstItsFileWithTheDomainsReason()
    {
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", year: "1697"));

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Errors);
        var result = Parse(exports);

        Assert.Empty(result.Patients);
        var error = Assert.Single(result.Errors);
        Assert.Equal("BBM230301230001-000001.XML", error.Reference);
        Assert.Equal(expected.Reason, error.Reason);
    }

    [Fact]
    public void ReportsTheExtractionFileItRanAndTheGapsItLeft()
    {
        using var exports = new ExportDirectory().WithRecorded("02_sts_only.xml");

        var report = Parse(exports).Extraction;

        Assert.NotNull(report);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(MmciExtractionFile))), report.FileHash);
        Assert.Equal("mmci", report.Source);

        // Every patient column has a line; no sample or specimen column has one yet, bar the key the engine fills.
        Assert.Contains("tissue_sample.material_type", report.Gaps.Undecided);
        Assert.Contains("diagnostic_specimen.taking_date", report.Gaps.Undecided);
        Assert.DoesNotContain(report.Gaps.Undecided, column => column.StartsWith("patient.", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Gaps.Undecided, column => column.EndsWith(".patient_id", StringComparison.Ordinal));

        // This export's patient lists no accession numbers.
        Assert.Equal([new ExtractionEmptyColumn("patient.accession_numbers", Records: 1, Empty: 1)], report.Gaps.FoundNothing);
    }

    [Fact]
    public void AMissingExtractionFileFailsBeforeAnythingIsRead()
    {
        var missing = Path.Join(ExportsPath, "no-such-extraction-file.json");

        var result = Source(missing, ExportsPath).ParsePatients();

        Assert.True(result.IsError);
        Assert.Equal("ExtractionFile.Missing", result.FirstError.Code);
        Assert.Contains(missing, result.FirstError.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingExportDirectoryFailsTheIngest()
    {
        var result = Source(MmciExtractionFile, Path.Join(ExportsPath, "does-not-exist")).ParsePatients();

        Assert.True(result.IsError);
        Assert.Equal("Extraction.InputDirectoryMissing", result.FirstError.Code);
    }

    private static ExportParseResult Parse(ExportDirectory exports)
    {
        var result = Source(MmciExtractionFile, exports.Path).ParsePatients();
        Assert.False(result.IsError, result.IsError ? result.FirstError.Description : null);
        return result.Value;
    }

    private static ExtractionPatientSource Source(string extractionFile, string exportPath) =>
        new(new ExtractionFileOnDisk(extractionFile), BiobankExtractionSchema.LoadEmbedded().Schema, exportPath);

    private static object Header(PatientAggregate patient) => new
    {
        Id = patient.Id.Value,
        patient.Biobank,
        patient.Consent,
        patient.Sex,
        patient.BirthYear,
        patient.BirthMonth,
        AccessionNumbers = string.Join("|", patient.AccessionNumbers),
    };

    private static string Patient(string id, string sex = "female", string year = "1960", string month = "--05") =>
        $"""
        <patient biobank="MOU" consent="true" id="{id}" month="{month}" sex="{sex}" year="{year}"
          xmlns="http://www.bbmri.cz/schemas/biobank/data"/>
        """;
}
