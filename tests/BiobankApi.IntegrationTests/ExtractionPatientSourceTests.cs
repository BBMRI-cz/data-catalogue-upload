using System.Security.Cryptography;
using System.Text.Json;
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
/// <see cref="XmlExportParser"/> binds them: the patient header, and the samples and specimens read
/// under it.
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

    [Fact]
    public void ReadsTheSamplesAndSpecimensOfARecordedExport()
    {
        using var exports = new ExportDirectory().WithRecorded("05_lts_full.xml");

        var result = Parse(exports);

        var patient = Assert.Single(result.Patients);
        Assert.Empty(result.Errors);
        Assert.Collection(
            patient.Samples,
            sample =>
            {
                var tissue = Assert.IsType<TissueSample>(sample);
                Assert.Equal("BBM:2023:181:1", tissue.Id.Value);
                Assert.Equal("1", tissue.MaterialType);
                Assert.Equal(181, tissue.EventNumber);
                Assert.Equal(2023, tissue.CollectionYear);
                Assert.Equal("2023/2872-1", tissue.Biopsy);
                Assert.Equal("2023/1052", tissue.PredictiveNumber);
                Assert.Equal(3, tissue.SamplesNo);
                Assert.Equal(3, tissue.AvailableSamplesNo);
                Assert.Empty(tissue.AccessionNumbers);
                Assert.Equal("C56", tissue.Diagnosis);
                Assert.Equal("T1N0M", tissue.PTnm);
                Assert.Equal("8380/31", tissue.Morphology);
                Assert.Equal(new DateTime(2023, 3, 24, 11, 15, 0), tissue.CutTime);
                Assert.Equal(new DateTime(2023, 3, 24, 11, 20, 0), tissue.FreezeTime);
                Assert.Equal(Retrieved.Operational, tissue.Retrieved);
            },
            sample =>
            {
                var serum = Assert.IsType<SerumSample>(sample);
                Assert.Equal("BBMs:2023:524:K", serum.Id.Value);
                Assert.Equal("K", serum.MaterialType);
                Assert.Equal("C56", serum.Diagnosis);
                Assert.Equal(new DateTime(2023, 3, 24), serum.TakingDate);
                Assert.Null(serum.Retrieved);
            },
            sample =>
            {
                var genome = Assert.IsType<GenomeSample>(sample);
                Assert.Equal("BBMd:2023:249:PK", genome.Id.Value);
                Assert.Equal("PK", genome.MaterialType);
                Assert.Null(genome.Biopsy);
                Assert.Null(genome.PredictiveNumber);
                Assert.Equal(new DateTime(2023, 3, 24), genome.TakingDate);
                Assert.Equal(Retrieved.Unknown, genome.Retrieved);
            });
        var specimen = Assert.Single(patient.DiagnosticSpecimens);
        Assert.Equal("&:2023:40063", specimen.Id.Value);
        Assert.Equal(40063, specimen.SpecimenNumber);
        Assert.Equal(2023, specimen.Year);
        Assert.Equal("S", specimen.MaterialType);
        Assert.Equal("D391", specimen.Diagnosis);
        Assert.Equal(new DateTime(2023, 3, 22, 12, 16, 0), specimen.TakingDate);
        Assert.Equal(Retrieved.Unknown, specimen.Retrieved);
    }

    [Fact]
    public void ReadsADiagnosticSpecimenWhereverItSitsUnderThePatient()
    {
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", children: """
            <LTS><diagnosisMaterial sampleId="&amp;:2023:1" number="1" year="2023"/></LTS>
            <STS><diagnosisMaterial sampleId="&amp;:2023:2" number="2" year="2023"/></STS>
            """));

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Patients);
        var actual = Assert.Single(Parse(exports).Patients);

        Assert.Equal(["&:2023:1", "&:2023:2"], actual.DiagnosticSpecimens.Select(specimen => specimen.Id.Value));
        Assert.Equal(Describe(expected), Describe(actual));
    }

    [Fact]
    public void ASampleTheDomainRefusesFailsItsPatientWithTheReasonTodaysXmlReaderGives()
    {
        using var exports = new ExportDirectory().WithRecorded("07_invalid_record.xml");

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Errors);
        var result = Parse(exports);

        Assert.Empty(result.Patients);
        var error = Assert.Single(result.Errors);
        Assert.Equal("07_invalid_record.xml", error.Reference);
        Assert.Equal("freeze_time cannot precede cut_time", error.Reason);
        Assert.Equal(expected.Reason, error.Reason);
    }

    [Fact]
    public void ABadValueInASampleFailsItsPatientNamingTheSamplesTableAndColumn()
    {
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001", children: """
                <LTS><tissue sampleId="BBM:2023:1:1"><materialType>1</materialType><cutTime>yesterday</cutTime></tissue></LTS>
                """))
            .With("BBM230301230001-000002.XML", Patient("900002"));

        var result = Parse(exports);

        Assert.Equal("900002", Assert.Single(result.Patients).Id.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("BBM230301230001-000001.XML", error.Reference);
        Assert.Equal("tissue_sample.cut_time: 'yesterday' is not a date and time", error.Reason);
    }

    [Theory]
    [InlineData("01_consent_false_stub.xml")]
    [InlineData("02_sts_only.xml")]
    [InlineData("03_lts_serum.xml")]
    [InlineData("04_lts_genome_accessions.xml")]
    [InlineData("05_lts_full.xml")]
    [InlineData("06_lts_no_sts.xml")]
    public void GivesThePatientTodaysXmlReaderGivesWithItsSamplesAndSpecimens(string export)
    {
        using var exports = new ExportDirectory().WithRecorded(export);

        var expected = Assert.Single(new XmlExportParser(exports.Path).ParsePatients().Value.Patients);
        var actual = Assert.Single(Parse(exports).Patients);

        Assert.Equal(Describe(expected), Describe(actual));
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
    public void KeepsSamplesThatAgeOutOfAPatientsLaterFilesAndTakesTheHeaderFromTheNewest()
    {
        // Each weekly export lists only the last ~60 days: the newer file no longer names the serum.
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001", sex: "male", year: "1960", children:
                Accessions("A1") + Lts(Serum("BBMs:2023:900:K", "-", "2023/9001")) + Sts(Specimen("&:2023:9001"))))
            .With("BBM230601230001-000001.XML", Patient("900001", sex: "female", year: "1961", children:
                Accessions("A1", "A2") + "<LTS/>" + Sts(Specimen("&:2023:9002"))));

        var result = Parse(exports);

        var patient = Assert.Single(result.Patients);
        Assert.Equal(Sex.Female, patient.Sex);
        Assert.Equal(1961, patient.BirthYear);
        Assert.Equal(["A1", "A2"], patient.AccessionNumbers);
        Assert.Equal("2023/9001", Assert.Single(patient.Samples).PredictiveNumber);
        Assert.Equal(["&:2023:9001", "&:2023:9002"], patient.DiagnosticSpecimens.Select(specimen => specimen.Id.Value));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void APatientWhoseNewestExportWithdrawsConsentKeepsNoClinicalData()
    {
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001", children:
                Accessions("A1") + Lts(Serum("BBMs:2023:900:K", "-", "2023/9001")) + Sts(Specimen("&:2023:9001"))))
            .With("BBM230601230001-000001.XML", Patient("900001", consent: "false"));

        var result = Parse(exports);

        var patient = Assert.Single(result.Patients);
        Assert.False(patient.Consent);
        Assert.Empty(patient.AccessionNumbers);
        Assert.Empty(patient.Samples);
        Assert.Empty(patient.DiagnosticSpecimens);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void AnExportThatWithdrawsConsentButStillListsSamplesFailsAsTodaysXmlReaderFailsIt()
    {
        // Each file is bound on its own before the fold, as the XML reader binds it: this one fails as a
        // record instead of withdrawing the patient, and the fold keeps the older file. The parity run
        // over the real archive (#139) will show whether MMCI ever writes such a file.
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001", children: Lts(Serum("BBMs:2023:900:K", "-", "2023/9001"))))
            .With("BBM230601230001-000001.XML", Patient("900001", consent: "false", children: Lts(Serum("BBMs:2023:900:K", "-", "2023/9001"))));

        var expected = new XmlExportParser(exports.Path).ParsePatients().Value;
        var actual = Parse(exports);

        var patient = Assert.Single(actual.Patients);
        Assert.True(patient.Consent);
        Assert.Single(patient.Samples);
        var error = Assert.Single(actual.Errors);
        Assert.Equal("BBM230601230001-000001.XML", error.Reference);
        Assert.Equal("a patient without consent must not carry clinical data", error.Reason);
        Assert.Equal(expected.Patients.Select(Describe), actual.Patients.Select(Describe));
        Assert.Equal(expected.Errors.Select(error => (error.Reference, error.Reason)), actual.Errors.Select(error => (error.Reference, error.Reason)));
    }

    [Fact]
    public void FoldsEachPatientsExportsAsTodaysXmlReaderFoldsThem()
    {
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900002", children: Lts(Serum("BBMs:2023:900:K", "-", "-"))))
            .With("BBM230301230001-000002.XML", Patient("900001", children: Accessions("A1") + Lts(Serum("BBMs:2023:901:K", "-", "2023/9001"))))
            // A sample's biopsy is filled in later, one row per biopsy: the newer rows replace the older one.
            .With("BBM230308230001-000001.XML", Patient("900002", children: Lts(
                Serum("BBMs:2023:900:K", "2023/90-1", "2023/9001") + Serum("BBMs:2023:900:K", "2023/90-2", "2023/9001"))))
            .With("BBM230308230001-000002.XML", Patient("900003"))
            // A newer file the domain refuses is reported and left out: the patient keeps their last good header.
            .With("BBM230601230001-000001.XML", Patient("900002", year: "1697"));

        var expected = new XmlExportParser(exports.Path).ParsePatients().Value;
        var actual = Parse(exports);

        // In the order the patients were first seen.
        Assert.Equal(["900002", "900001", "900003"], actual.Patients.Select(patient => patient.Id.Value));
        Assert.Equal(["2023/90-1", "2023/90-2"], actual.Patients[0].Samples.Select(sample => sample.Biopsy));
        Assert.Equal(1960, actual.Patients[0].BirthYear);
        Assert.Equal("BBM230601230001-000001.XML", Assert.Single(actual.Errors).Reference);
        Assert.Equal(expected.Patients.Select(Describe), actual.Patients.Select(Describe));
        Assert.Equal(expected.Errors.Select(error => (error.Reference, error.Reason)), actual.Errors.Select(error => (error.Reference, error.Reason)));
    }

    [Fact]
    public void ReadingPatientsOnceRefusesAPatientIdThatRecursAcrossExports()
    {
        using var exports = new ExportDirectory()
            .With("BBM230301230001-000001.XML", Patient("900001"))
            .With("BBM230301230001-000002.XML", Patient("900002"))
            .With("BBM230601230001-000001.XML", Patient("900001"));

        var result = ParseOnce(exports);

        Assert.Equal("900002", Assert.Single(result.Patients).Id.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("BBM230301230001-000001.XML", error.Reference);
        Assert.Equal(
            "patient_id: '900001' appears in 2 records (BBM230301230001-000001.XML, BBM230601230001-000001.XML), and patient repeats once, so none of them is read",
            error.Reason);
    }

    [Fact]
    public void ReadingPatientsOnceAPatientWithoutConsentKeepsNoClinicalData()
    {
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", consent: "false", children:
            Accessions("A1") + Lts(Serum("BBMs:2023:900:K", "-", "2023/9001")) + Sts(Specimen("&:2023:9001"))));

        var result = ParseOnce(exports);

        var patient = Assert.Single(result.Patients);
        Assert.False(patient.Consent);
        Assert.Equal(Sex.Female, patient.Sex);
        Assert.Empty(patient.AccessionNumbers);
        Assert.Empty(patient.Samples);
        Assert.Empty(patient.DiagnosticSpecimens);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ReadingPatientsOnceASampleTheDomainWouldRefuseCannotKeepAPatientWithoutConsentFromBeingWithdrawn()
    {
        // The patient fails, and is not saved, only if one of their values does not decode: the engine knows
        // nothing of consent. Their clinical data is never bound, so nothing the domain refuses in it counts.
        using var exports = new ExportDirectory().With("BBM230301230001-000001.XML", Patient("900001", consent: "false", children: """
            <LTS><tissue sampleId="BBM:2023:1:1" number="1" year="2023"><materialType>1</materialType>
              <cutTime>2023-03-24T11:20:00</cutTime><freezeTime>2023-03-24T11:15:00</freezeTime></tissue></LTS>
            """));

        var result = ParseOnce(exports);

        var patient = Assert.Single(result.Patients);
        Assert.False(patient.Consent);
        Assert.Empty(patient.Samples);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ReportsTheExtractionFileItRanAndTheGapsItLeft()
    {
        using var exports = new ExportDirectory().WithRecorded("02_sts_only.xml");

        var report = Parse(exports).Extraction;

        Assert.NotNull(report);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(MmciExtractionFile))), report.FileHash);
        Assert.Equal("mmci", report.Source);

        // MMCI's extraction file has a line for every column of every table, bar the keys the engine fills.
        Assert.Empty(report.Gaps.Undecided);

        // This export's patient lists no accession numbers; its one specimen fills every mapped column.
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
    public void AnInvalidExtractionFileFailsBeforeAnythingIsRead()
    {
        // Written for another target schema version, and naming patient_id wrongly. The export directory
        // does not exist either: only the extraction file's problems come back, so nothing was looked at.
        using var directory = new ExportDirectory().With("mmci.json", ExportDirectory.InvalidMmciExtractionFile());

        var result = Source(Path.Join(directory.Path, "mmci.json"), Path.Join(directory.Path, "does-not-exist")).ParsePatients();

        Assert.True(result.IsError);
        Assert.Equal(
            [
                "ExtractionFile.SchemaVersion: schema names 'biobank-api@2', but this API reads biobank-api@1",
                "ExtractionFile.UnknownColumn: tables.patient.columns.patient names a column table 'patient' does not have",
                "ExtractionFile.RequiredColumnNotMapped: tables.patient.columns.patient_id is required by the target schema, so it needs a mapped line; it has none",
            ],
            result.Errors.Select(error => $"{error.Code}: {error.Description}"));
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

    /// <summary>Reads <paramref name="exports"/> with MMCI's extraction file, its patients read <c>once</c>.</summary>
    private static ExportParseResult ParseOnce(ExportDirectory exports)
    {
        using var extractionFiles = new ExportDirectory().With("mmci-once.json", ExportDirectory.MmciExtractionFileReadingPatientsOnce());
        var result = Source(Path.Join(extractionFiles.Path, "mmci-once.json"), exports.Path).ParsePatients();
        Assert.False(result.IsError, result.IsError ? result.FirstError.Description : null);
        return result.Value;
    }

    private static ExtractionPatientSource Source(string extractionFile, string exportPath) =>
        new(new ExtractionFileOnDisk(extractionFile), BiobankExtractionSchema.LoadEmbedded().Schema, exportPath);

    /// <summary>
    /// Every value of a patient, its samples (each with its type) and its specimens, as JSON: two patients
    /// read the same way describe the same, and a difference shows where it is.
    /// </summary>
    private static string Describe(PatientAggregate patient) => JsonSerializer.Serialize(
        new
        {
            patient.Id,
            patient.Biobank,
            patient.Consent,
            patient.Sex,
            patient.BirthYear,
            patient.BirthMonth,
            patient.AccessionNumbers,
            Samples = patient.Samples.Select(sample => new { Type = sample.GetType().Name, Sample = (object)sample }),
            patient.DiagnosticSpecimens,
        },
        DescribeOptions);

    private static readonly JsonSerializerOptions DescribeOptions = new() { WriteIndented = true };

    private static string Patient(
        string id,
        string sex = "female",
        string year = "1960",
        string month = "--05",
        string children = "",
        string consent = "true") =>
        $"""
        <patient biobank="MOU" consent="{consent}" id="{id}" month="{month}" sex="{sex}" year="{year}"
          xmlns="http://www.bbmri.cz/schemas/biobank/data">{children}</patient>
        """;

    private static string Accessions(params string[] numbers) =>
        $"<AccessionNumbers>{string.Concat(numbers.Select(number => $"<Number>{number}</Number>"))}</AccessionNumbers>";

    private static string Lts(string samples) => $"<LTS>{samples}</LTS>";

    private static string Sts(string specimens) => $"<STS>{specimens}</STS>";

    private static string Serum(string sampleId, string biopsy, string predictiveNumber) =>
        $"""
        <serum biopsy="{biopsy}" number="900" predictive_number="{predictiveNumber}" sampleId="{sampleId}" year="2023">
          <samplesNo>1</samplesNo><availableSamplesNo>1</availableSamplesNo><materialType>K</materialType>
        </serum>
        """;

    private static string Specimen(string sampleId) =>
        $"""
        <diagnosisMaterial number="{sampleId[^4..]}" sampleId="{sampleId.Replace("&", "&amp;", StringComparison.Ordinal)}" year="2023">
          <materialType>S</materialType>
        </diagnosisMaterial>
        """;
}
