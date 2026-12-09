namespace SequencingApi.Application.Abstractions.Extraction;

/// <summary>
/// The target schema this API publishes for extraction files: every table and column it stores but the
/// ones it computes, in Frictionless Table Schema v2. Loaded once at startup; a schema that does not load
/// stops the host before it serves.
/// </summary>
public interface IExtractionSchema
{
    /// <summary>The schema file exactly as embedded, so whoever reads it sees the very bytes the API runs on.</summary>
    string Json { get; }
}
