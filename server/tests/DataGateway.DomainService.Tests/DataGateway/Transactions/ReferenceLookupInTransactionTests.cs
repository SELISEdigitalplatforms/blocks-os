using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using static DataGateway.DomainService.Tests.TestSupport;
using static DataGateway.DomainService.Tests.Transactions.TransactionTestBed;

namespace DataGateway.DomainService.Tests.Transactions;

/// <summary>
/// A reference rule whose filter MongoDB refuses (a pattern .NET reads but PCRE does not): outside a transaction the
/// value is refused as "not checked"; inside a batch transaction the server has already aborted the transaction, so the
/// error ends the attempt as it is instead of being turned into a later, misleading timeout.
/// </summary>
[Collection("MongoReplicaSet")]
public class ReferenceLookupInTransactionTests
{
    private readonly TransactionTestBed _bed;
    private readonly EntityModel _invoice;

    public ReferenceLookupInTransactionTests(MongoReplicaSetFixture fixture)
    {
        _bed = new TransactionTestBed(fixture.CreateDatabase());
        var rule = new ValidationRule
        {
            Type = ValidationType.NotExistsIn, Value = "Blocklist", SecondaryValue = "Email",
            TargetFilter = new PolicyRuleGroup
            {
                Rules = [new() { LeftOperand = "Email", Operator = PolicyOperator.REGEX, RightSource = ConditionSource.STATIC_VALUE, StaticValue = "(?<a>x)(?<-a>)" }],
            },
        };
        var email = Field("Email");
        email.ValidationRule = new DataValidation { FieldName = email.Name, Validations = [rule] };
        var invoice = Entity("Invoice", "Invoices", Field("ItemId"), email);
        var references = ReferenceTargets.Build([invoice, Entity("Blocklist", "Blocklists", Field("Email"))], strict: true, NullLogger.Instance);
        _invoice = new EntityModel(invoice, references);
    }

    private static SchemaDefinitionExtended Entity(string name, string collection, params FieldDefinitionResponse[] fields)
    {
        var schema = Schema(schemaName: name, collectionName: collection, fields: fields.ToList());
        schema.ItemId = $"{name.ToLowerInvariant()}-id";
        return schema;
    }

    private static InsertCommand InsertInvoice() =>
        new("insertInvoice", new Lazy<Dictionary<string, object?>>(() => new() { ["Email"] = "spam@x.io" }));

    [Fact]
    public async Task OutsideATransaction_TheValueIsRefusedAsNotChecked()
    {
        var act = () => _bed.Engine().InsertAsync(_invoice, InsertInvoice());

        (await act.Should().ThrowAsync<GatewayException>()).Which.FieldErrors!
            .Should().ContainSingle().Which.Message.Should().Be(DataValidationHelper.ConditionNotChecked);
    }

    [Fact]
    public async Task InATransaction_TheServerErrorEndsTheAttemptUnchanged_NothingWritten()
    {
        await _bed.Coll("Blocklists").InsertOneAsync(new BsonDocument { { "_id", "b1" }, { "Email", "x" } });
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("before"));
            return await _bed.Engine().InsertAsync(_invoice, InsertInvoice());
        }, CancellationToken.None);

        await act.Should().ThrowAsync<MongoCommandException>();
        calls.Should().Be(1, "not a conflict: no retry");
        _bed.Count().Should().Be(0);
        _bed.Count("Invoices").Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
    }
}
