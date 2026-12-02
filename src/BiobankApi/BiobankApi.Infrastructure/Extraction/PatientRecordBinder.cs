using BiobankApi.Domain;
using BiobankApi.Domain.Patients;
using ErrorOr;
using ExtractionEngine;

namespace BiobankApi.Infrastructure.Extraction;

/// <summary>
/// Binds a <c>patient</c> record the extraction engine read, with the sample and specimen records read
/// under it, into a <see cref="PatientAggregate"/> - through the same <c>Create(...)</c> factories, with
/// the same arguments and in the same order as <c>XmlPatientReader</c>, so a patient the domain refuses
/// fails here with the same reasons. Pure: the engine has already decoded every value against the target
/// schema, so nothing is parsed here.
/// </summary>
internal static class PatientRecordBinder
{
    /// <summary>The target schema table a patient is read from.</summary>
    public const string Table = "patient";

    public static ErrorOr<PatientAggregate> Bind(ExtractedRecord patient)
    {
        // Every child is bound and every refusal kept, tissue, serum and genome samples then specimens, as
        // the XML reader keeps them: one refused sample fails the patient, naming each refusal.
        var errors = new List<Error>();
        var samples = new List<Sample>();
        foreach (var record in patient.Children.Where(child => child.Table == "tissue_sample"))
        {
            var tissue = BindTissue(record);
            if (tissue.IsError)
            {
                errors.AddRange(tissue.Errors);
            }
            else
            {
                samples.Add(tissue.Value);
            }
        }

        foreach (var record in patient.Children.Where(child => child.Table == "serum_sample"))
        {
            var serum = BindSerum(record);
            if (serum.IsError)
            {
                errors.AddRange(serum.Errors);
            }
            else
            {
                samples.Add(serum.Value);
            }
        }

        foreach (var record in patient.Children.Where(child => child.Table == "genome_sample"))
        {
            var genome = BindGenome(record);
            if (genome.IsError)
            {
                errors.AddRange(genome.Errors);
            }
            else
            {
                samples.Add(genome.Value);
            }
        }

        var specimens = new List<DiagnosticSpecimen>();
        foreach (var record in patient.Children.Where(child => child.Table == "diagnostic_specimen"))
        {
            var specimen = BindSpecimen(record);
            if (specimen.IsError)
            {
                errors.AddRange(specimen.Errors);
            }
            else
            {
                specimens.Add(specimen.Value);
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        return PatientAggregate.Create(
            patient.GetString("patient_id") ?? string.Empty,
            patient.GetString("biobank"),
            patient.GetBoolean("consent"),
            Category<Sex>(patient, "sex"),
            patient.GetInteger("birth_year"),
            patient.GetInteger("birth_month"),
            patient.GetList("accession_numbers"),
            samples,
            specimens);
    }

    private static ErrorOr<TissueSample> BindTissue(ExtractedRecord tissue) => TissueSample.Create(
        tissue.GetString("sample_id") ?? string.Empty,
        tissue.GetString("material_type") ?? string.Empty,
        tissue.GetInteger("event_number"),
        tissue.GetInteger("collection_year"),
        tissue.GetString("biopsy"),
        tissue.GetString("predictive_number"),
        tissue.GetInteger("samples_no"),
        tissue.GetInteger("available_samples_no"),
        tissue.GetList("accession_numbers"),
        tissue.GetString("diagnosis"),
        tissue.GetString("p_tnm"),
        tissue.GetString("morphology"),
        tissue.GetDateTime("cut_time"),
        tissue.GetDateTime("freeze_time"),
        Category<Retrieved>(tissue, "retrieved"));

    private static ErrorOr<SerumSample> BindSerum(ExtractedRecord serum) => SerumSample.Create(
        serum.GetString("sample_id") ?? string.Empty,
        serum.GetString("material_type") ?? string.Empty,
        serum.GetInteger("event_number"),
        serum.GetInteger("collection_year"),
        serum.GetString("biopsy"),
        serum.GetString("predictive_number"),
        serum.GetInteger("samples_no"),
        serum.GetInteger("available_samples_no"),
        serum.GetList("accession_numbers"),
        serum.GetString("diagnosis"),
        serum.GetDateTime("taking_date"),
        Category<Retrieved>(serum, "retrieved"));

    private static ErrorOr<GenomeSample> BindGenome(ExtractedRecord genome) => GenomeSample.Create(
        genome.GetString("sample_id") ?? string.Empty,
        genome.GetString("material_type") ?? string.Empty,
        genome.GetInteger("event_number"),
        genome.GetInteger("collection_year"),
        genome.GetString("biopsy"),
        genome.GetString("predictive_number"),
        genome.GetInteger("samples_no"),
        genome.GetInteger("available_samples_no"),
        genome.GetList("accession_numbers"),
        genome.GetDateTime("taking_date"),
        Category<Retrieved>(genome, "retrieved"));

    private static ErrorOr<DiagnosticSpecimen> BindSpecimen(ExtractedRecord specimen) => DiagnosticSpecimen.Create(
        specimen.GetString("sample_id") ?? string.Empty,
        specimen.GetInteger("specimen_number"),
        specimen.GetInteger("year"),
        specimen.GetString("material_type"),
        specimen.GetString("diagnosis"),
        specimen.GetDateTime("taking_date"),
        Category<Retrieved>(specimen, "retrieved"));

    // The target schema's categories are the enum's names, spelled as it lists them (ExtractionSchemaPinTests).
    private static TEnum? Category<TEnum>(ExtractedRecord record, string column)
        where TEnum : struct, Enum
    {
        var value = record.GetString(column);
        return value is not null ? Enum.Parse<TEnum>(value, ignoreCase: true) : null;
    }
}
