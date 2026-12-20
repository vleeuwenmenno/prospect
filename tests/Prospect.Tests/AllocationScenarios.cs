using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The collection of allocation tests whose scenarios measure so many steps that, beside the classes that run side by
/// side, some step of every run is paused by another thread's garbage collection, and <see cref="AllocationProbe"/>
/// cannot tell what the code took. Its tests run one at a time, after every collection that runs side by side.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationScenarios
{
    /// <summary>The collection's name, for <see cref="CollectionAttribute"/>.</summary>
    public const string Name = "Allocation scenarios";
}
