using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// The engine is shared by every source API, so it stays a library without a domain: ErrorOr, JsonSchema.Net
/// for checking an extraction file against its JSON Schema (with JsonPointer.Net, the pointer type its
/// results are written in), and the runtime - never EF Core, ASP.NET, Mediator or a service. A reference to
/// anything else fails here.
/// </summary>
public sealed class EngineDependencyTests
{
    [Fact]
    public void DependsOnNothingButErrorOrJsonSchemaNetAndTheRuntime()
    {
        var references = typeof(TargetSchema).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)
            .Where(name => !name.StartsWith("System.", StringComparison.Ordinal) && name != "System")
            .Order(StringComparer.Ordinal);

        Assert.Equal(["ErrorOr", "JsonPointer.Net", "JsonSchema.Net"], references);
    }
}
