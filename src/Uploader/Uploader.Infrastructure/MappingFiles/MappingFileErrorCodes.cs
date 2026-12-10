namespace Uploader.Infrastructure.MappingFiles;

/// <summary>
/// The codes of the errors a mapping file fails to load with - each one a reason the sync cannot
/// resolve terms at all, so it ends before its first patient.
/// </summary>
internal static class MappingFileErrorCodes
{
    public const string Missing = "MappingFile.Missing";
    public const string Unreadable = "MappingFile.Unreadable";
    public const string InvalidJson = "MappingFile.InvalidJson";
    public const string FormatVersion = "MappingFile.FormatVersion";
    public const string Invalid = "MappingFile.Invalid";
    public const string DuplicateValue = "MappingFile.DuplicateValue";
}
