using Xunit;

namespace PhoenixmlDb.Core.Tests;

/// <summary>
/// The xUnit collection of tests that wait for another thread with a deadline. xUnit runs a
/// collection with <c>DisableParallelization</c> on its own, after every parallel collection has
/// finished, so these tests never share the CPU with CPU-heavy tests such as the XInclude
/// fallback chain or the concurrent schema validation. On a loaded runner such a test could miss
/// its deadline for lack of CPU, not because of the code under test. The deadlines themselves are
/// unchanged.
/// </summary>
#pragma warning disable CA1515 // xUnit finds collection definitions on public types only
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DeadlineTests
#pragma warning restore CA1515
{
    public const string Name = "Deadline tests";
}
