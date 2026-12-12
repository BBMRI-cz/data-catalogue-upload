using System.Collections;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using ErrorOr;
using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>
/// The <c>xml</c> reader. An item record is each element the table's record XPath matches in a data file; a
/// column's value is what its line's XPath, relative to that element - or, read inside a folder record, in
/// the file - selects: every matching node, as text, for the decoder to take the first of or, for a list,
/// all of. Prefixes resolve against the namespaces the file kind declares.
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

    /// <summary>The XML file at <paramref name="path"/>; null when it is not well-formed or cannot be opened.</summary>
    public static XDocument? TryLoad(string path)
    {
        try
        {
            return XDocument.Load(path);
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The text of every node <paramref name="xpath"/> selects with <paramref name="context"/> as its context node.</summary>
    public static List<string> Select(XNode context, string xpath, IXmlNamespaceResolver namespaces) =>
        Text(context.XPathEvaluate(xpath, namespaces));

    /// <summary>
    /// Each element <paramref name="table"/>'s record XPath matches with <paramref name="context"/> as
    /// its context node, with the records of its nested child tables read relative to it. A by-key child
    /// is read on its own, from its own data files.
    /// </summary>
    private static List<RawRecord> Records(XNode context, TablePlan table)
    {
        var items = (ItemRecords)table.Records;
        var namespaces = items.FileKind.Namespaces;
        var records = new List<RawRecord>();
        foreach (var element in Nodes(context.XPathEvaluate(items.Select, namespaces)).OfType<XElement>())
        {
            var values = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var column in table.Columns)
            {
                var select = column.Source as SelectInItem
                    ?? throw new InvalidOperationException($"The load checks let through a line of item record {table.Table.Name} that reads it as a folder.");
                values[column.Field.Name] = Select(element, select.Select, namespaces);
            }

            var nested = table.Children.Where(child => child.Join is JoinKind.Nested);
            records.Add(new RawRecord(table, values, [.. nested.SelectMany(child => Records(element, child))], Folder: null));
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
/// A record as a reader read it: the text each mapped column found, by column name, and the records of its
/// nested child tables, table by table.
/// </summary>
/// <param name="Folder">A folder record's folder; null for an item record, which is in its data file.</param>
internal sealed record RawRecord(
    TablePlan Table,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Values,
    IReadOnlyList<RawRecord> Children,
    Folder? Folder);
