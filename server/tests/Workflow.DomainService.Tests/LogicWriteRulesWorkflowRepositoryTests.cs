using System;
using System.Threading.Tasks;
using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using MongoDB.Driver;
using Moq;

namespace Workflow.DomainService.Tests;

/// <summary>Part B for Logic, the repository half: a failed validation rule stops the workflow write.</summary>
public class LogicWriteRulesWorkflowRepositoryTests
{
    private static DataValidationResult Failed(string field, string message)
    {
        var result = new DataValidationResult();
        result.AddError(field, message, "MaxLength");
        return result;
    }

    [Fact]
    public async Task TheWorkflowRepository_WritesNothing_WhenARuleFails()
    {
        var access = new Mock<IBlocksDataAccess>();
        access.Setup(a => a.InsertAllowedAsync(LogicSchemas.WorkflowEntity, It.IsAny<string>(), "t1")).ReturnsAsync(true);
        access.Setup(a => a.PrepareWriteAsync(LogicSchemas.WorkflowEntity, It.IsAny<WorkflowEntity>(), true, It.IsAny<string>(), "t1"))
            .ThrowsAsync(new DataValidationException(Failed("Name", "Name is required")));
        // Strict: an InsertOneAsync on it would throw a MockException instead of the validation error.
        var collection = new Mock<IMongoCollection<WorkflowEntity>>(MockBehavior.Strict);
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<WorkflowEntity>("t1", "Workflows")).Returns(collection.Object);
        var repository = new global::Workflow.DomainService.Repositories.WorkflowRepository(provider.Object, access.Object);

        var act = () => repository.CreateWorkflowAsync(new WorkflowEntity { ItemId = "w1", TenantId = "t1" });

        await act.Should().ThrowAsync<DataValidationException>();
    }
}
