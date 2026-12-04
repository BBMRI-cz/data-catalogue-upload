using BiobankApi.Domain;
using BiobankApi.Domain.Patients;
using ErrorOr;
using ExtractionEngine;

namespace BiobankApi.Infrastructure.Extraction;

/// <summary>
/// Binds a <c>patient</c> record the extraction engine read, with the sample and specimen records read
/// under it, into a <see cref="PatientAggregate"/> through the domain's <c>Create(...)</c> factories, so a
/// patient the domain refuses fails here with the domain's reasons. The arguments and their order are the
/// ones the XML reader this replaced used, as the parity run over MMCI's archive (#139) confirmed. Pure:
/// the engine has already decoded every value against the target schema, so nothing is parsed here.
/// </summary>
internal static class PatientRecordBinder
{
    /// <summary>The target schema table a patient is read from.</summary>
    public const string Table = "patient";

    /// <summary>
    /// Binds a patient record read under <paramref name="repeats"/>. Under
    /// <see cref="RepeatStrategy.Once"/> the record is the whole patient, so the consent rule is applied
    /// here, before the final <c>Create(...)</c>: a patient whose consent is false keeps no samples,
    /// specimens or accession numbers - which are not bound at all, so nothing the domain would refuse in
    /// them can keep the patient from being withdrawn. Under <see cref="RepeatStrategy.Accumulate"/> it is
    /// one data file's copy, bound on its own - so a copy that withdraws consent but still lists samples
    /// fails as a record, which MMCI's archive never has (#139) - and <c>PatientExportHistory</c> applies the
    /// rule to the folded patient.
    /// </summary>
    public static ErrorOr<PatientAggregate> Bind(ExtractedRecord patient, RepeatStrategy repeats)
    {
        if (repeats is RepeatStrategy.Once && patient.GetBoolean("consent") is false)
        {
            return Create(patient, [], [], []);
        }

        // Every child is bound and every refusal kept, tissue, serum and genome samples then specimens: one
        // refused sample fails the patient, naming each refusal.
        var errors = new List<Error>();
        var samples = new List<Sample>();
        foreach (var tissue in patient.Children.Where(child => child.Table == "tissue_sample").Select(BindTissue))
        {
            if (tissue.IsError)
            {
                errors.AddRange(tissue.Errors);
            }
            else
            {
                samples.Add(tissue.Value);
            }
        }

        foreach (var serum in patient.Children.Where(child => child.Table == "serum_sample").Select(BindSerum))
        {
            if (serum.IsError)
            {
                errors.AddRange(serum.Errors);
            }
            else
            {
                samples.Add(serum.Value);
            }
        }

        foreach (var genome in patient.Children.Where(child => child.Table == "genome_sample").Select(BindGenome))
        {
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
        foreach (var specimen in patient.Children.Where(child => child.Table == "diagnostic_specimen").Select(BindSpecimen))
        {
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

        return Create(patient, patient.GetList("accession_numbers"), samples, specimens);
    }

    private static ErrorOr<PatientAggregate> Create(
        ExtractedRecord patient,
        IReadOnlyList<string> accessionNumbers,
        IReadOnlyList<Sample> samples,
        IReadOnlyList<DiagnosticSpecimen> specimens) => PatientAggregate.Create(
            patient.GetString("patient_id") ?? string.Empty,
            patient.GetString("biobank"),
            patient.GetBoolean("consent"),
            Category<Sex>(patient, "sex"),
            patient.GetInteger("birth_year"),
            patient.GetInteger("birth_month"),
            accessionNumbers,
            samples,
            specimens);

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
