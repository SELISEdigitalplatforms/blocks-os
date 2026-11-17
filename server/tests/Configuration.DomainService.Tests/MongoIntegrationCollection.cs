namespace Configuration.DomainService.Tests;

/// <summary>
/// Shared xUnit collection so every MongoDB integration test class reuses one
/// fixture (one throwaway database) and runs serially, avoiding cross-test
/// interference on shared collections. Declared per test project: xUnit only
/// honours collection definitions found in the assembly it runs.
/// </summary>
[CollectionDefinition(Name)]
public sealed class MongoIntegrationCollection :
    ICollectionFixture<Blocks.TestSupport.MongoIntegrationFixture>
{
    public const string Name = "mongo-integration";
}
