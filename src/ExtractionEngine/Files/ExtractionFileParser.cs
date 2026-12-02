using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using ErrorOr;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Files;

/// <summary>
/// Reads an extraction file into the <see cref="ExtractionPlan"/> the engine runs, tied to the target
/// schema's tables and columns. It checks what the engine needs in order to read at all - the file's
/// shape, a reader it has, tables and columns the target schema has, XPaths and patterns that compile -
/// and reports every problem at once, each with the path to where it sits. Nothing here touches the disk.
/// </summary>
internal sealed class ExtractionFileParser
{
    /// <summary>The only reader built so far.</summary>
    private const string XmlReader = "xml";

    /// <summary>The only file order: by file name, compared ordinally.</summary>
    private const string FileNameOrder = "file-name";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
    };

    // How long a `match` may run on one value; a pattern that backtracks past it fails that value.
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private readonly TargetSchema _schema;
    private readonly List<Error> _errors = [];

    private ExtractionFileParser(TargetSchema schema) => _schema = schema;

    public static ErrorOr<ExtractionPlan> Parse(string json, TargetSchema schema)
    {
        FileDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<FileDocument>(json, SerializerOptions);
        }
        catch (JsonException exception)
        {
            return Error.Validation(ExtractionErrorCodes.InvalidJson, $"the extraction file is not valid: {exception.Message}");
        }

        if (document is null)
        {
            return Error.Validation(ExtractionErrorCodes.Invalid, "the extraction file is not a JSON object");
        }

        var parser = new ExtractionFileParser(schema);
        var plan = parser.ReadFile(document);
        return parser._errors.Count > 0 || plan is null ? parser._errors : plan;
    }

    private ExtractionPlan? ReadFile(FileDocument document)
    {
        const string path = "the extraction file";
        var source = Required(document.Source, "source", path);

        // The form only: holding the file to the API's own version is one of the load checks still to come.
        var schema = Required(document.Schema, "schema", path);
        if (schema is not null && !Regex.IsMatch(schema, @"^[^@\s]+@[1-9][0-9]*$"))
        {
            Invalid(path, $"names schema '{schema}'; write it as name@version, such as {_schema.Name}@{_schema.Version}");
        }

        var inputs = ReadInputs(document.Inputs, path);
        var tables = ReadTables(document.Tables, inputs, path);
        return source is null ? null : new ExtractionPlan(source, [.. inputs.Values], tables);
    }

    private Dictionary<string, InputPlan> ReadInputs(Dictionary<string, InputDocument?>? inputs, string path)
    {
        var plans = new Dictionary<string, InputPlan>(StringComparer.Ordinal);
        if (inputs is not { Count: > 0 })
        {
            Invalid(path, "needs 'inputs', naming at least one input");
            return plans;
        }

        foreach (var (name, input) in inputs)
        {
            var plan = ReadInput(name, input, $"inputs.{name}");
            if (plan is not null)
            {
                plans.Add(name, plan);
            }
        }

        return plans;
    }

    private InputPlan? ReadInput(string name, InputDocument? input, string path)
    {
        if (input is null)
        {
            Invalid(path, "is not a JSON object");
            return null;
        }

        var reader = Required(input.Reader, "reader", path);
        if (reader is not null and not XmlReader)
        {
            Fail(ExtractionErrorCodes.Unsupported, path, $"names reader '{reader}'; the only reader is '{XmlReader}'");
        }

        var order = input.Order;
        if (order is not null && order != FileNameOrder)
        {
            Fail(ExtractionErrorCodes.Unsupported, path, $"names order '{order}'; the only order is '{FileNameOrder}'");
        }

        var namespaces = new XmlNamespaceManager(new NameTable());
        foreach (var (prefix, uri) in input.Namespaces ?? [])
        {
            if (prefix.Length == 0 || string.IsNullOrEmpty(uri))
            {
                Invalid($"{path}.namespaces", "needs a non-empty prefix and namespace for each entry");
                continue;
            }

            namespaces.AddNamespace(prefix, uri);
        }

        var glob = Required(input.Files, "files", path);
        if (glob is null || reader is not XmlReader)
        {
            return null;
        }

        var segments = glob.Split('/');
        var directory = segments[..^1];
        var problem =
            Path.IsPathRooted(glob) || glob.Contains('\\', StringComparison.Ordinal) ? "must be relative to the data directory, with '/' between directories"
            : segments.Any(segment => segment is "" or "." or "..") ? "must not hold an empty, '.' or '..' segment"
            : directory.Any(segment => segment.IndexOfAny(['*', '?']) >= 0) ? "may hold wildcards only in its file name"
            : null;
        if (problem is not null)
        {
            Invalid(path, $"has files '{glob}', which {problem}");
            return null;
        }

        return new InputPlan(name, glob, string.Join('/', directory), segments[^1], namespaces);
    }

    private List<TablePlan> ReadTables(
        Dictionary<string, TableDocument?>? tables,
        IReadOnlyDictionary<string, InputPlan> inputs,
        string path)
    {
        if (tables is not { Count: > 0 })
        {
            Invalid(path, "needs 'tables', mapping at least one table");
            return [];
        }

        // Every table the file maps that the target schema has, with the table it is read under.
        var mapped = new List<MappedTable>();
        foreach (var (name, table) in tables)
        {
            var tablePath = $"tables.{name}";
            if (table is null)
            {
                Invalid(tablePath, "is not a JSON object");
                continue;
            }

            var schemaTable = _schema.Tables.FirstOrDefault(candidate => candidate.Name == name);
            if (schemaTable is null)
            {
                Fail(ExtractionErrorCodes.UnknownTable, tablePath, $"names a table the target schema {_schema.Name} does not have");
                continue;
            }

            // A foreign key to another table makes this one its child: read under that table's records.
            var parentKeys = schemaTable.ForeignKeys.Where(key => key.ReferencedTable != name).ToList();
            var parents = parentKeys.Select(key => key.ReferencedTable).Distinct(StringComparer.Ordinal).ToList();
            if (parents.Count > 1)
            {
                Fail(
                    ExtractionErrorCodes.Unsupported,
                    tablePath,
                    $"has foreign keys to {string.Join(" and ", parents)}; the engine reads a child table under one parent table");
                continue;
            }

            mapped.Add(new MappedTable(schemaTable, table, tablePath, parents.FirstOrDefault(), parentKeys));
        }

        var plans = new List<TablePlan>();
        var reached = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in mapped.Where(table => table.Parent is null))
        {
            var plan = ReadTable(table, inputs, null, mapped, reached);
            if (plan is not null)
            {
                plans.Add(plan);
            }
        }

        // A child table is read only under its parent's records, so one whose parent is never read is never read.
        foreach (var table in mapped.Where(table => !reached.Contains(table.Table.Name)))
        {
            Invalid(
                table.Path,
                tables.ContainsKey(table.Parent!)
                    ? $"is read under its parent table '{table.Parent}', which is not read from any input"
                    : $"is read under its parent table '{table.Parent}', which the extraction file does not map");
        }

        return plans;
    }

    /// <summary>
    /// Reads one table and, under it, every table the file maps as its child. A top-level table names
    /// its input; a child table is read from <paramref name="parentInput"/>, its parent's.
    /// </summary>
    private TablePlan? ReadTable(
        MappedTable table,
        IReadOnlyDictionary<string, InputPlan> inputs,
        InputPlan? parentInput,
        IReadOnlyList<MappedTable> mapped,
        HashSet<string> reached)
    {
        reached.Add(table.Table.Name);
        var path = table.Path;
        InputPlan? input = parentInput;
        string? recordPath = null;
        var record = table.Document.Record;
        if (record is null)
        {
            Invalid(path, table.Parent is null ? "needs a 'record' naming its input and path" : "needs a 'record' naming its path");
        }
        else
        {
            if (table.Parent is not null)
            {
                if (record.Input is not null)
                {
                    Invalid($"{path}.record", $"names input '{record.Input}'; a child table is read from its parent's records, so its record names only a path");
                }
            }
            else
            {
                var inputName = Required(record.Input, "input", $"{path}.record");
                if (inputName is not null && !inputs.TryGetValue(inputName, out input))
                {
                    Invalid($"{path}.record", $"names input '{inputName}', which the extraction file does not declare (or declares wrongly)");
                }
            }

            recordPath = Required(record.Path, "path", $"{path}.record");
            if (recordPath is not null && input is not null)
            {
                CheckSelector(recordPath, input, $"{path}.record.path");
            }
        }

        // The engine fills a parent key from the parent record, so a line for one is not read.
        var parentKeys = table.ParentKeys.SelectMany(key => key.Fields).ToHashSet(StringComparer.Ordinal);
        var columns = new List<ColumnPlan>();
        foreach (var (column, line) in table.Document.Columns ?? [])
        {
            if (parentKeys.Contains(column))
            {
                continue;
            }

            var plan = ReadLine(table.Table, column, line, input, $"{path}.columns.{column}");
            if (plan is not null)
            {
                columns.Add(plan);
            }
        }

        var children = new List<TablePlan>();
        foreach (var child in mapped.Where(child => child.Parent == table.Table.Name))
        {
            var plan = ReadTable(child, inputs, input, mapped, reached);
            if (plan is not null)
            {
                children.Add(plan);
            }
        }

        return input is null || recordPath is null
            ? null
            : new TablePlan(table.Table, input, recordPath, columns, table.ParentKeys, children);
    }

    private ColumnPlan? ReadLine(SchemaTable table, string column, LineDocument? line, InputPlan? input, string path)
    {
        if (line is null)
        {
            Invalid(path, "is not a JSON object");
            return null;
        }

        var field = table.Fields.FirstOrDefault(candidate => candidate.Name == column);
        if (field is null)
        {
            Fail(ExtractionErrorCodes.UnknownColumn, path, $"names a column table '{table.Name}' does not have");
            return null;
        }

        switch (line.Decision)
        {
            case "no_source":
                return null;
            case "mapped":
                break;
            default:
                Invalid(path, $"has decision '{line.Decision}'; a line is either 'mapped' or 'no_source'");
                return null;
        }

        var select = Required(line.Select, "select", path);
        if (select is not null && input is not null)
        {
            CheckSelector(select, input, $"{path}.select");
        }

        Regex? match = null;
        var pattern = line.Match;
        if (pattern is not null)
        {
            try
            {
                match = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException exception)
            {
                Fail(ExtractionErrorCodes.InvalidMatch, $"{path}.match", $"is not a regular expression: {exception.Message}");
            }
        }

        return select is null ? null : new ColumnPlan(field, select, line.NullValues ?? [], match);
    }

    // An XPath is checked by evaluating it against an empty element: that compiles it and resolves its
    // prefixes against the input's namespaces, without reading any data.
    private void CheckSelector(string xpath, InputPlan input, string path)
    {
        try
        {
            new XElement("probe").XPathEvaluate(xpath, input.Namespaces);
        }
        catch (XPathException exception)
        {
            Fail(ExtractionErrorCodes.InvalidSelector, path, $"is not an XPath the xml reader can run: {exception.Message}");
        }
    }

    private string? Required(string? value, string property, string path)
    {
        if (!string.IsNullOrEmpty(value))
        {
            return value;
        }

        Invalid(path, $"needs a non-empty '{property}'");
        return null;
    }

    private void Invalid(string path, string reason) => Fail(ExtractionErrorCodes.Invalid, path, reason);

    private void Fail(string code, string path, string reason) =>
        _errors.Add(Error.Validation(code, $"{path} {reason}"));

    // The file as JSON: `about` and anything else not named here is ignored.
    private sealed record FileDocument(
        string? Source,
        string? Schema,
        Dictionary<string, InputDocument?>? Inputs,
        Dictionary<string, TableDocument?>? Tables);

    private sealed record InputDocument(string? Reader, string? Files, string? Order, Dictionary<string, string>? Namespaces);

    private sealed record TableDocument(RecordDocument? Record, Dictionary<string, LineDocument?>? Columns);

    private sealed record RecordDocument(string? Input, string? Path);

    private sealed record LineDocument(string? Decision, string? Select, List<string>? NullValues, string? Match);

    /// <summary>A table the file maps, before it is read.</summary>
    /// <param name="Parent">The table it is read under, named by its foreign keys; null for a top-level table.</param>
    /// <param name="ParentKeys">Its foreign keys to <paramref name="Parent"/>.</param>
    private sealed record MappedTable(
        SchemaTable Table,
        TableDocument Document,
        string Path,
        string? Parent,
        IReadOnlyList<SchemaForeignKey> ParentKeys);
}
