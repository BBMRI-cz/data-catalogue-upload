using System.Net.Http.Json;
using System.Text.Json;
using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Infrastructure.Extraction;
using BiobankApi.Infrastructure.Xml;
using BiobankApi.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// <c>BIOBANK_SOURCE</c> chooses the export source the host registers: today's XML reader by default,
/// or the extraction engine running the extraction file <c>BIOBANK_EXTRACTION_FILE</c> names - over
/// the data directory <c>BIOBANK_DATA_PATH</c> names either way.
/// </summary>
public sealed class ExportSourceSelectionTests
{
    private static readonly string ExportsPath = ExportDirectory.RecordedExports;
    private static readonly string MmciExtractionFile = ExportDirectory.MmciExtractionFile;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    [Fact]
    public void TheXmlReaderIsTheDefault()
    {
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>());

        Assert.IsType<XmlExportParser>(factory.Services.GetRequiredService<IPatientExportSource>());
    }

    [Theory]
    [InlineData("xml", typeof(XmlExportParser))]
    [InlineData("extraction", typeof(ExtractionPatientSource))]
    public void BiobankSourceRegistersItsReader(string source, Type expected)
    {
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>
        {
            ["BIOBANK_SOURCE"] = source,
            ["BIOBANK_EXTRACTION_FILE"] = MmciExtractionFile,
        });

        Assert.IsType(expected, factory.Services.GetRequiredService<IPatientExportSource>());
    }

    [Fact]
    public void TheExtractionSourceWithoutAnExtractionFileFailsAtStartup()
    {
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string> { ["BIOBANK_SOURCE"] = "extraction" });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Services);

        Assert.Contains("BIOBANK_EXTRACTION_FILE", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownSourceFailsAtStartup()
    {
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string> { ["BIOBANK_SOURCE"] = "csv" });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Services);

        Assert.Contains("BIOBANK_SOURCE", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExtractionIngestOfOneExportServesItsPatient()
    {
        using var exports = new ExportDirectory().WithRecorded("04_lts_genome_accessions.xml");
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>
        {
            ["BIOBANK_SOURCE"] = "extraction",
            ["BIOBANK_EXTRACTION_FILE"] = MmciExtractionFile,
            ["BIOBANK_DATA_PATH"] = exports.Path,
        });
        using var client = factory.CreateClientWithSchema();
        Assert.IsType<ExtractionPatientSource>(factory.Services.GetRequiredService<IPatientExportSource>());

        using var status = await AdminIngest.IngestAndWaitAsync(client);
        var patients = await client.GetFromJsonAsync<List<PatientResponse>>("/patients", JsonOptions);

        Assert.Equal(1, status.RootElement.GetProperty("last_run").GetProperty("ingested").GetInt32());
        var patient = Assert.Single(patients!);
        Assert.Equal("170096", patient.PatientId);
        Assert.Equal("MOU", patient.Biobank);
        Assert.True(patient.Consent);
        Assert.Equal("female", patient.Sex);
        Assert.Equal(1965, patient.BirthYear);
        Assert.Equal(9, patient.BirthMonth);
        Assert.Equal(["RDG2004019834"], patient.AccessionNumbers);
    }

    [Fact]
    public async Task AMissingExtractionFileFailsTheIngestWithTheReasonInTheRunLog()
    {
        var missing = Path.Join(ExportsPath, "no-such-extraction-file.json");
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>
        {
            ["BIOBANK_SOURCE"] = "extraction",
            ["BIOBANK_EXTRACTION_FILE"] = missing,
            ["BIOBANK_DATA_PATH"] = ExportsPath,
        });
        using var client = factory.CreateClientWithSchema();

        using var status = await AdminIngest.IngestAndWaitAsync(client);

        var run = status.RootElement.GetProperty("last_run");
        Assert.Equal($"extraction file not found: {missing}", run.GetProperty("failure").GetString());
        Assert.Equal(0, run.GetProperty("ingested").GetInt32());
    }

    [Fact]
    public async Task AnInvalidExtractionFileFailsTheIngestWithEveryCheckItFailedInTheRunLog()
    {
        using var directory = new ExportDirectory().With("mmci.json", ExportDirectory.InvalidMmciExtractionFile());
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>
        {
            ["BIOBANK_SOURCE"] = "extraction",
            ["BIOBANK_EXTRACTION_FILE"] = Path.Join(directory.Path, "mmci.json"),
            ["BIOBANK_DATA_PATH"] = ExportsPath,
        });
        using var client = factory.CreateClientWithSchema();

        using var status = await AdminIngest.IngestAndWaitAsync(client);

        var run = status.RootElement.GetProperty("last_run");
        Assert.Equal(
            "schema names 'biobank-api@2', but this API reads biobank-api@1; "
                + "tables.patient.columns.patient names a column table 'patient' does not have; "
                + "tables.patient.columns.patient_id is required by the target schema, so it needs a mapped line; it has none",
            run.GetProperty("failure").GetString());
        Assert.Equal(0, run.GetProperty("ingested").GetInt32());
    }
}
