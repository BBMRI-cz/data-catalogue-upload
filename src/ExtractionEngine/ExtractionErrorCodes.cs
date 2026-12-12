namespace ExtractionEngine;

/// <summary>
/// The codes of the errors <see cref="Extractor.Extract"/> and the file port return - each one a reason
/// the extraction cannot run at all - which docs/extraction.md publishes. A record that fails is not one
/// of these: it is a <see cref="RecordError"/> in the result.
/// </summary>
internal static class ExtractionErrorCodes
{
    public const string FileMissing = "ExtractionFile.Missing";
    public const string FileUnreadable = "ExtractionFile.Unreadable";
    public const string InvalidJson = "ExtractionFile.InvalidJson";
    public const string FormatVersion = "ExtractionFile.FormatVersion";
    public const string Invalid = "ExtractionFile.Invalid";
    public const string Unsupported = "ExtractionFile.Unsupported";
    public const string SchemaVersion = "ExtractionFile.SchemaVersion";
    public const string UnknownTable = "ExtractionFile.UnknownTable";
    public const string UnknownColumn = "ExtractionFile.UnknownColumn";
    public const string RequiredColumnNotMapped = "ExtractionFile.RequiredColumnNotMapped";
    public const string EngineFilledColumn = "ExtractionFile.EngineFilledColumn";
    public const string HintDoesNotFit = "ExtractionFile.HintDoesNotFit";
    public const string InvalidSelector = "ExtractionFile.InvalidSelector";
    public const string InvalidMatch = "ExtractionFile.InvalidMatch";
    public const string DirectoryMissing = "Extraction.DirectoryMissing";
    public const string NoDataFiles = "Extraction.NoDataFiles";
    public const string NoFolders = "Extraction.NoFolders";
}
