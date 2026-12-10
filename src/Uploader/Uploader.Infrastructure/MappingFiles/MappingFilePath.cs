using System.Text;
using System.Text.RegularExpressions;

namespace Uploader.Infrastructure.MappingFiles;

/// <summary>
/// The path to a place in a mapping file, as a problem names it: <c>source</c>, <c>fields.Personal.genderAtBirth[0].values[1]</c>.
/// A field name holds a dot of its own, so the path keeps it whole after <c>fields.</c> rather than
/// quoting it, which is how the unmapped list writes it too.
/// </summary>
internal static partial class MappingFilePath
{
    /// <summary>The path through <paramref name="segments"/>: property names and array indexes, outermost first.</summary>
    public static string Of(IEnumerable<string> segments)
    {
        var path = new StringBuilder();
        foreach (var segment in segments)
        {
            // Appended as written, never parsed: a property may be named with digits too, and one too long
            // for an int would otherwise throw where the file's problems are being reported.
            if (Index().IsMatch(segment))
            {
                path.Append('[').Append(segment).Append(']');
            }
            else
            {
                path.Append(path.Length > 0 ? "." : "").Append(segment);
            }
        }

        return path.ToString();
    }

    /// <summary>The path to entry <paramref name="entry"/> of <paramref name="field"/>.</summary>
    public static string Entry(string field, int entry) => $"fields.{field}[{entry}]";

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex Index();
}
