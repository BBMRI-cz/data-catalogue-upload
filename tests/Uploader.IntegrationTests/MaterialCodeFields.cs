using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;

namespace Uploader.IntegrationTests;

/// <summary>
/// The four fields a biobank material code fills. <c>CatalogueSampleMapper</c> looks each of them up with
/// the code's sample type (<see cref="TermContext.Material"/>), and the mapping file's JSON Schema requires a
/// <c>sample_type</c> on their entries and refuses one anywhere else. No production code needs them as a
/// list, so the tests keep it.
/// </summary>
internal static class MaterialCodeFields
{
    public static readonly IReadOnlyList<OntologyField> All =
    [
        OntologyFields.MaterialType,
        OntologyFields.PathologicalState,
        OntologyFields.BiospecimenForm,
        OntologyFields.StorageConditions,
    ];
}
