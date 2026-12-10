using Uploader.Application.Abstractions;

namespace Uploader.Application.Mapping;

/// <summary>
/// What an unmapped value is listed under: its field, the value exactly as the source served it, and
/// the context it was looked up in - a mapping-file entry's whole key, so this is what an entry would
/// have to be keyed on to fill it. Two misses with one key are one value on the unmapped list.
/// </summary>
public sealed record UnmappedKey(OntologyField Field, string Value, TermContext Context);
