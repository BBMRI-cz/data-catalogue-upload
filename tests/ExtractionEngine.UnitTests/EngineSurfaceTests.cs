using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// The engine is used through one entry point, <see cref="Extractor.Extract"/>: what it takes, what it
/// returns, the file port that supplies its extraction file, and the target schema parser
/// (<see cref="Schema.TargetSchema.Parse"/>). Everything else - the extraction file parser, the readers,
/// decoding - is internal, so an API cannot come to depend on it. A type made public by accident fails here.
/// </summary>
public sealed class EngineSurfaceTests
{
    [Fact]
    public void PublishesOnlyTheEntryPointItsInputsAndResultsAndTheTargetSchema()
    {
        var exported = typeof(Extractor).Assembly.GetExportedTypes()
            .Select(type => type.FullName!)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "ExtractionEngine.EmptyColumn",
                "ExtractionEngine.ExtractedRecord",
                "ExtractionEngine.ExtractionFile",
                "ExtractionEngine.ExtractionFileOnDisk",
                "ExtractionEngine.ExtractionResult",
                "ExtractionEngine.Extractor",
                "ExtractionEngine.GapList",
                "ExtractionEngine.IExtractionFileProvider",
                "ExtractionEngine.RecordError",
                "ExtractionEngine.RepeatStrategy",
                "ExtractionEngine.Schema.FieldType",
                "ExtractionEngine.Schema.SchemaField",
                "ExtractionEngine.Schema.SchemaForeignKey",
                "ExtractionEngine.Schema.SchemaTable",
                "ExtractionEngine.Schema.TargetSchema",
            ],
            exported);
    }
}
