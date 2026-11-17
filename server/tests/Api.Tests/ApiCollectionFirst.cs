using Xunit.Abstractions;

// Genesis's ApplicationConfigurations.ConfigureServices registers a BSON serializer for object, and the MongoDB driver
// refuses that once any test has serialized an object property (the registry caches the default). So the Api host
// (ApiCollection) is built before any other test touches BSON: collections run one at a time, the Api's first.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: TestCollectionOrderer("Api.Tests.ApiCollectionFirst", "Api.Tests")]

namespace Api.Tests;

/// <summary>Runs <see cref="ApiCollection"/> first, then the other collections by name.</summary>
public sealed class ApiCollectionFirst : ITestCollectionOrderer
{
    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections
            .OrderBy(c => c.DisplayName == ApiCollection.Name ? 0 : 1)
            .ThenBy(c => c.DisplayName, StringComparer.Ordinal);
}
