using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>
    /// Puts the defaults into a <c>FunctionAppTenants</c> record after every write, so each field is in the database and can be
    /// edited by hand (a record made by a partial upsert holds only the fields that upsert set). Only fields that are missing
    /// are filled; a value that exists is never changed. The values come from the code defaults of
    /// <see cref="FunctionAppTenantEntity"/> and <see cref="FunctionAppPlan.Default"/>, the same ones reading a record uses.
    /// </summary>
    internal static class FunctionAppTenantDefaults
    {
        private static readonly string[] Fields =
        [
            nameof(FunctionAppTenantEntity.Namespace), nameof(FunctionAppTenantEntity.Config), nameof(FunctionAppTenantEntity.SecretNames),
            nameof(FunctionAppTenantEntity.PausedFunctions), nameof(FunctionAppTenantEntity.WebSocketsEnabled), nameof(FunctionAppTenantEntity.WorkflowStepEnabled),
        ];

        /// <summary>A separate pipeline update (never part of the write itself, so no path is set twice).</summary>
        internal static UpdateDefinition<FunctionAppTenantEntity> FillMissing(string tenantId)
        {
            var defaults = new FunctionAppTenantEntity { Namespace = FunctionAppConstants.NamespaceOf(tenantId) }.ToBsonDocument();
            var set = new BsonDocument();
            foreach (var field in Fields) set[field] = IfNull(field, defaults[field]);
            set[nameof(FunctionAppTenantEntity.Plan)] = PlanFill();
            var stages = new[] { new BsonDocument("$set", set) };
            return Builders<FunctionAppTenantEntity>.Update.Pipeline(new BsonDocumentStagePipelineDefinition<FunctionAppTenantEntity, FunctionAppTenantEntity>(stages));
        }

        private static BsonDocument IfNull(string field, BsonValue fallback)
            => new("$ifNull", new BsonArray { "$" + field, new BsonDocument("$literal", fallback) });

        /// <summary>No plan = the whole default plan; a plan that is a document = its missing Plan, MaxPods and Size; anything else stays.</summary>
        private static BsonDocument PlanFill()
        {
            const string plan = nameof(FunctionAppTenantEntity.Plan);
            var wholeDefault = FunctionAppPlan.Default().ToBsonDocument();
            var maxPods = new BsonDocument("$cond", new BsonArray
            {
                new BsonDocument("$eq", new BsonArray { $"${plan}.{nameof(FunctionAppPlan.Plan)}", FunctionAppPlanService.Subscribed }),
                FunctionAppPlan.DefaultSubscribedMaxPods,
                wholeDefault[nameof(FunctionAppPlan.MaxPods)],
            });
            var missingParts = new BsonDocument
            {
                { nameof(FunctionAppPlan.Plan), IfNull($"{plan}.{nameof(FunctionAppPlan.Plan)}", wholeDefault[nameof(FunctionAppPlan.Plan)]) },
                { nameof(FunctionAppPlan.MaxPods), new BsonDocument("$ifNull", new BsonArray { $"${plan}.{nameof(FunctionAppPlan.MaxPods)}", maxPods }) },
                { nameof(FunctionAppPlan.Size), IfNull($"{plan}.{nameof(FunctionAppPlan.Size)}", wholeDefault[nameof(FunctionAppPlan.Size)]) },
            };
            return new BsonDocument("$switch", new BsonDocument
            {
                { "branches", new BsonArray
                    {
                        new BsonDocument { { "case", new BsonDocument("$in", new BsonArray { new BsonDocument("$type", "$" + plan), new BsonArray { "missing", "null" } }) }, { "then", new BsonDocument("$literal", wholeDefault) } },
                        new BsonDocument { { "case", new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", "$" + plan), "object" }) }, { "then", new BsonDocument("$mergeObjects", new BsonArray { "$" + plan, missingParts }) } },
                    }
                },
                { "default", "$" + plan },
            });
        }
    }
}
