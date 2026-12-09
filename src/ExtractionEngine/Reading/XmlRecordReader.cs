using System.Collections;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using ErrorOr;
using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>
/// The <c>xml</c> reader. A record is each element the table's record XPath matches in a data file; a
/// column's value is what its line's XPath, relative to that element, selects - every matching node,
/// as text, for the decoder to take the first of or, for a list, all of. Prefixes resolve against the
/// namespaces the file kind declares.
/// </summary>
internal static class XmlRecordReader
{
    /// <summary>
    /// Each record of <paramref name="table"/> in the file at <paramref name="path"/>, as the raw text every
    /// mapped column selected, with the records read under it; an error when the file is not well-formed XML.
    /// </summary>
    public static ErrorOr<IReadOnlyList<RawRecord>> Read(string path, TablePlan table)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(path);
        }
        catch (XmlException exception)
        {
            return Error.Validation(description: exception.Message);
        }

        return Records(document, table);
    }

    /// <summary>
    /// Each element <paramref name="table"/>'s record XPath matches with <paramref name="context"/> as
    /// its context node, with the records of its nested child tables read relative to it. A by-key child
    /// is read on its own, from its own data files.
    /// </summary>
    private static List<RawRecord> Records(XNode context, TablePlan table)
    {
        var namespaces = table.FileKind.Namespaces;
        var records = new List<RawRecord>();
        foreach (var element in Nodes(context.XPathEvaluate(table.Select, namespaces)).OfType<XElement>())
        {
            var values = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var column in table.Columns)
            {
                values[column.Field.Name] = Text(element.XPathEvaluate(column.Select, namespaces));
            }

            var nested = table.Children.Where(child => child.Join is JoinKind.Nested);
            records.Add(new RawRecord(table, values, [.. nested.SelectMany(child => Records(element, child))]));
        }

        return records;
    }

    private static IEnumerable<object> Nodes(object result) =>
        result is IEnumerable nodes and not string ? nodes.Cast<object>() : [];

    // An XPath yields a node set, or a string, number or boolean from a function such as concat().
    private static List<string> Text(object result) => result switch
    {
        string text => [text],
        double number => [number.ToString(CultureInfo.InvariantCulture)],
        bool flag => [flag ? "true" : "false"],
        _ => [.. Nodes(result).Select(NodeText)],
    };

    private static string NodeText(object node) => node switch
    {
        XAttribute attribute => attribute.Value,
        XElement element => element.Value,
        XText text => text.Value,
        XComment comment => comment.Value,
        XProcessingInstruction instruction => instruction.Data,
        XDocument document => document.Root?.Value ?? string.Empty,
        _ => node.ToString() ?? string.Empty,
    };
}

/// <summary>
/// A record as a reader read it: every node each mapped column selected, as text, by column name, and
/// the records of its nested child tables, table by table.
/// </summary>
internal sealed record RawRecord(
    TablePlan Table,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Values,
    IReadOnlyList<RawRecord> Children);
