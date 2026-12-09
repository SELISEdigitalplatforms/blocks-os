namespace Localization.DomainService.Tests.Shared
{
    /// <summary>
    /// Tests that measure process-wide memory (<c>GC.GetTotalMemory</c>); other tests allocating in parallel would be
    /// counted too, so xUnit runs this collection after the others, alone.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
#pragma warning disable CA1515 // xUnit finds collection definitions on public types only
    public sealed class MemorySensitiveTests
    {
        public const string Name = "Memory sensitive tests";
    }
#pragma warning restore CA1515
}
