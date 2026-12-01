using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// The engine is shared by every source API, so it stays a library without a domain: ErrorOr and the
/// runtime, never EF Core, ASP.NET, Mediator or a service. A reference to any of them fails here.
/// </summary>
public sealed class EngineDependencyTests
{
    [Fact]
    public void DependsOnNothingButErrorOrAndTheRuntime()
    {
        var references = typeof(TargetSchema).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)
            .Where(name => !name.StartsWith("System.", StringComparison.Ordinal) && name != "System")
            .Order(StringComparer.Ordinal);

        Assert.Equal(["ErrorOr"], references);
    }
}
