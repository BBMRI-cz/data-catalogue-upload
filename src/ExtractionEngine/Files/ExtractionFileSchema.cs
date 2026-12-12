using System.Globalization;
using System.Text;
using System.Text.Json;
using ErrorOr;
using Json.Pointer;
using Json.Schema;

namespace ExtractionEngine.Files;

/// <summary>
/// The extraction file's own JSON Schema, <c>extraction-file.schema.json</c>, embedded in this assembly:
/// the shape every extraction file has, whatever API it is written for. It is the first check a file
/// passes, before anything is read against the target schema, so what comes after can rely on the shape.
/// </summary>
internal static class ExtractionFileSchema
{
    /// <summary>The embedded file's logical name (see the project file).</summary>
    public const string ResourceName = "extraction-file.schema.json";

    // Kept whole, beside the schema built from it: a failure's reason quotes the keyword that failed -
    // an enum's values, a pattern - which the evaluation results do not carry.
    private static readonly JsonDocument SchemaDocument = LoadDocument();
    private static readonly JsonSchema Schema = JsonSchema.Build(SchemaDocument.RootElement);

    // Only the keywords that fail say why: an applicator (properties, $ref, then) failing because one of
    // them did would repeat the same problem one level up. Messages are English whatever the host's culture.
    private static readonly EvaluationOptions Options = new()
    {
        OutputFormat = OutputFormat.List,
        IncludeApplicatorErrors = false,
        Culture = CultureInfo.InvariantCulture,
    };

    /// <summary>
    /// Every way <paramref name="file"/> does not fit the JSON Schema, each naming the path to where it
    /// sits and what is wrong there; none when it fits.
    /// </summary>
    public static List<Error> Check(JsonElement file)
    {
        var results = Schema.Evaluate(file, Options);
        if (results.IsValid)
        {
            return [];
        }

        // A failing `if` only means its `then` does not apply: that is not a problem with the file. A name
        // that fails `propertyNames` is reported once, by the object holding it, rather than again by the name.
        var details = (results.Details ?? [])
            .Where(detail => detail.Errors is not null)
            .Select(detail => (Detail: detail, EvaluationPath: Segments(detail.EvaluationPath)))
            .Where(detail => !detail.EvaluationPath.Contains("if") && !detail.EvaluationPath.Contains("propertyNames"))
            .ToList();

        // An `anyOf` holds when one of its alternatives does, so an alternative that failed is a problem only
        // when every one did - and then the problem is one, said once, where its first alternative failed.
        var anyOfs = details
            .Select(detail => AnyOf(detail.Detail, detail.EvaluationPath))
            .OfType<AnyOfFailure>()
            .GroupBy(failure => failure.Key)
            .ToDictionary(failures => failures.Key, failures => failures.Select(failure => failure.Alternative).Distinct().Count());

        var errors = new List<Error>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (detail, evaluationPath) in details)
        {
            var (path, value) = Locate(file, Segments(detail.InstanceLocation));
            var what = path is null ? "the extraction file does not fit its JSON Schema" : $"{path} does not fit the extraction file's JSON Schema";
            if (AnyOf(detail, evaluationPath) is { } anyOf)
            {
                var alternatives = Subschema(anyOf.Path);
                if (anyOfs[anyOf.Key] == alternatives.GetArrayLength() && reported.Add(anyOf.Key))
                {
                    errors.Add(Error.Validation(ExtractionErrorCodes.Invalid, $"{what}: {NeedsOneOf(alternatives)}"));
                }

                continue;
            }

            // A property that fails `dependentSchemas` is reported by the property that cannot go with it, so the
            // keyword's own summary would only say it again.
            var subschema = Subschema(evaluationPath);
            foreach (var (keyword, message) in detail.Errors!.Where(error => error.Key != "dependentSchemas"))
            {
                errors.Add(Error.Validation(ExtractionErrorCodes.Invalid, $"{what}: {Reason(keyword, message, value, subschema, evaluationPath)}"));
            }
        }

        return errors;
    }

    /// <summary>
    /// Where a failure sits under an <c>anyOf</c>: the <c>anyOf</c> - keyed by the instance it was checked
    /// against and its own path - and which of its alternatives failed; null when it sits under none.
    /// </summary>
    private static AnyOfFailure? AnyOf(EvaluationResults detail, List<string> evaluationPath)
    {
        var index = evaluationPath.IndexOf("anyOf");
        if (index < 0 || index + 1 >= evaluationPath.Count)
        {
            return null;
        }

        var path = evaluationPath[..(index + 1)];
        return new AnyOfFailure($"{detail.InstanceLocation}#{string.Join('/', path)}", path, evaluationPath[index + 1]);
    }

    // Every alternative of an `anyOf` failed: each requires properties, so the value needs those of one of them.
    private static string NeedsOneOf(JsonElement alternatives)
    {
        var options = alternatives.EnumerateArray()
            .Select(alternative => Has(alternative, "required", out var required)
                ? string.Join(" and ", required.EnumerateArray().Select(name => $"'{name.GetString()}'"))
                : null)
            .OfType<string>();
        return $"it needs one of {string.Join(", ", options)}";
    }

    // Why a keyword failed, said with the value that failed it. A keyword not named here keeps the
    // library's own message.
    private static string Reason(
        string keyword,
        string message,
        JsonElement value,
        JsonElement subschema,
        List<string> evaluationPath)
    {
        switch (keyword)
        {
            case "enum" when Has(subschema, "enum", out var allowed):
                return $"{Show(value)} is not one of {string.Join(", ", allowed.EnumerateArray().Select(Show))}";

            case "pattern" when Has(subschema, "pattern", out var pattern):
                return $"{Show(value)} does not match {pattern.GetString()}";

            case "required" when Has(subschema, "required", out var required) && value.ValueKind == JsonValueKind.Object:
                var missing = required.EnumerateArray().Select(name => name.GetString()!).Where(name => !value.TryGetProperty(name, out _));
                return $"it needs {string.Join(", ", missing.Select(name => $"'{name}'"))}";

            case "type" when Has(subschema, "type", out var type):
                return $"{Show(value)} is not {(type.GetString() is "array" or "object" ? "an" : "a")} {type.GetString()}";

            case "minLength" or "minProperties" or "minItems":
                return "it is empty";

            case "uniqueItems":
                return "it lists the same value more than once";

            // The schema's only rule for names is that none is empty.
            case "propertyNames":
                return "it has an empty name";

            // A false schema: a property the file may not have - one the format does not have at all; under a
            // `then`, a hint on a no_source line, which maps nothing; or, under `dependentSchemas`, one that
            // cannot go with a property the object has, such as a second way for a line to find its value.
            case "":
                var dependency = evaluationPath.IndexOf("dependentSchemas");
                return dependency >= 0 && dependency + 1 < evaluationPath.Count ? $"it cannot go with '{evaluationPath[dependency + 1]}'"
                    : evaluationPath.Contains("then") ? "only a mapped line takes it"
                    : "the format has no such property here";

            default:
                return message;
        }
    }

    private static bool Has(JsonElement subschema, string keyword, out JsonElement value)
    {
        value = default;
        return subschema.ValueKind == JsonValueKind.Object && subschema.TryGetProperty(keyword, out value);
    }

    /// <summary>A failing value as a message quotes it: a string in single quotes, anything else as its JSON.</summary>
    private static string Show(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? $"'{value.GetString()}'" : value.GetRawText();

    /// <summary>
    /// The value at an instance location, and its path as the engine's other checks write one -
    /// <c>tables.patient.columns.sex</c>, <c>null_values[1]</c> - or null for the file itself.
    /// </summary>
    private static (string? Path, JsonElement Value) Locate(JsonElement file, IReadOnlyList<string> segments)
    {
        var path = new StringBuilder();
        var value = file;
        foreach (var segment in segments)
        {
            if (value.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                path.Append('[').Append(index).Append(']');
                value = index < value.GetArrayLength() ? value[index] : default;
                continue;
            }

            path.Append(path.Length > 0 ? "." : "").Append(segment);
            value = value.ValueKind == JsonValueKind.Object && value.TryGetProperty(segment, out var child) ? child : default;
        }

        return (path.Length > 0 ? path.ToString() : null, value);
    }

    /// <summary>
    /// The subschema an evaluation path ends at, following each <c>$ref</c> it passes through - all of them
    /// local - or an undefined element when the path leads nowhere.
    /// </summary>
    private static JsonElement Subschema(IReadOnlyList<string> evaluationPath)
    {
        var root = SchemaDocument.RootElement;
        var subschema = root;
        for (var index = 0; index < evaluationPath.Count; index++)
        {
            var segment = evaluationPath[index];

            // JsonSchema.Net writes an `items` failure's path with `items` twice (.../null_values/items/items).
            if (segment == "items" && index > 0 && evaluationPath[index - 1] == "items")
            {
                continue;
            }

            subschema = segment == "$ref" && Has(subschema, "$ref", out var reference) ? Resolve(root, reference.GetString()!)
                : subschema.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var item) && item < subschema.GetArrayLength() ? subschema[item]
                : Has(subschema, segment, out var child) ? child
                : default;
        }

        return subschema;
    }

    // A local reference, "#/$defs/line", as the schema element it names.
    private static JsonElement Resolve(JsonElement root, string reference)
    {
        var target = root;
        foreach (var segment in Segments(JsonPointer.Parse(reference.TrimStart('#'))))
        {
            target = Has(target, segment, out var child) ? child : default;
        }

        return target;
    }

    private static List<string> Segments(JsonPointer pointer) =>
        [.. Enumerable.Range(0, pointer.SegmentCount).Select(index => pointer.GetSegment(index).ToString())];

    /// <summary>A failure under an <c>anyOf</c>: which <c>anyOf</c> (<see cref="Key"/>, at <see cref="Path"/>), and which alternative.</summary>
    private sealed record AnyOfFailure(string Key, List<string> Path, string Alternative);

    private static JsonDocument LoadDocument()
    {
        using var stream = typeof(ExtractionFileSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The extraction file's JSON Schema '{ResourceName}' is not embedded.");
        return JsonDocument.Parse(stream);
    }
}
