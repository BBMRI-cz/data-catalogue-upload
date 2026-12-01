using BiobankApi.Domain;
using BiobankApi.Domain.Patients;
using ErrorOr;
using ExtractionEngine;

namespace BiobankApi.Infrastructure.Extraction;

/// <summary>
/// Binds a <c>patient</c> record the extraction engine read into a <see cref="PatientAggregate"/>,
/// through <see cref="PatientAggregate.Create"/> exactly as <c>XmlPatientReader</c> calls it, so a
/// patient the domain refuses fails here with the same reason. Pure: the engine has already decoded
/// every value against the target schema, so nothing is parsed here.
/// </summary>
internal static class PatientRecordBinder
{
    /// <summary>The target schema table a patient is read from.</summary>
    public const string Table = "patient";

    public static ErrorOr<PatientAggregate> Bind(ExtractedRecord patient)
    {
        var sex = patient.GetString("sex");
        return PatientAggregate.Create(
            patient.GetString("patient_id") ?? string.Empty,
            patient.GetString("biobank"),
            patient.GetBoolean("consent"),
            // The target schema's categories are the enum's names, spelled as it lists them (ExtractionSchemaPinTests).
            sex is not null ? Enum.Parse<Sex>(sex, ignoreCase: true) : null,
            patient.GetInteger("birth_year"),
            patient.GetInteger("birth_month"),
            patient.GetList("accession_numbers"));
    }
}
