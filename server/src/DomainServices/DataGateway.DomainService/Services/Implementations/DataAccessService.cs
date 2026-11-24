using Blocks.Notifications;
using System;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Notifications;
using Blocks.Genesis;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Validators;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;
using Microsoft.Extensions.Options;
using Blocks.Genesis.DataAccess.Rules;
using DataGateway.DomainService.Schemas;
using FluentValidation.Results;

namespace DataGateway.DomainService.Services;

public class DataAccessService : IDataAccessService
{
    private readonly IDbRepository _dbRepository;
    private readonly IRequestValidator _requestValidator;
    private readonly ISchemaChangeLogService _schemaChangeLogService;
    private readonly IBuiltInNotificationSender? _notifier;
    private readonly IOptionsMonitor<CrossSchemaAccessOptions>? _crossSchemaAccess;

    public DataAccessService(IDbRepository dbRepository, IRequestValidator requestValidator, ISchemaChangeLogService schemaChangeLogService, IBuiltInNotificationSender? notifier = null,
        IOptionsMonitor<CrossSchemaAccessOptions>? crossSchemaAccess = null)
    {
        _dbRepository = dbRepository;
        _requestValidator = requestValidator;
        _schemaChangeLogService = schemaChangeLogService;
        _notifier = notifier;
        _crossSchemaAccess = crossSchemaAccess;
    }

    /// <summary>
    /// Tells the acting user that a data access policy changed. Best effort: the sender never throws.
    /// Recipient limit: the acting user only (no project-people lookup exists here).
    /// </summary>
    private async Task NotifyPolicyChangedAsync(string action, string policyId, string schemaId)
    {
        if (_notifier is null) return;
        var context = BlocksContext.GetContext();
        await _notifier.SendAsync(new BuiltInPayloadNotification(
            context?.TenantId ?? string.Empty,
            "data-access-policy-changed",
            BuiltInNotificationSender.Recipients(context?.UserId),
            new
            {
                @event = "data-access-policy-changed",
                title = "Data access policy changed",
                description = $"A data access policy was {action}.",
                isSuccess = true,
                policyId,
                schemaId,
                action,
                occurredAt = DateTime.UtcNow
            },
            OrganizationId: context?.OrganizationId));
    }

    public async Task<ServiceResponse<ActionResponse>> ConfigureSecurityAsync(ConfigureSchemaSecurityRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);
        }

        var schema = await _dbRepository.GetItemAsync<SchemaDefinition>(request.SchemaId);

        var (isValid, errorMessage) = ValidateFieldNames(request.PolicyType, request.FieldNames, schema);
        if (!isValid)
        {
            return new ServiceResponse<ActionResponse>().SetErrorMessage(errorMessage)
                .SetHttpStatusCode(400);
        }
        if (request.PolicyType == PolicyType.RLS)
        {
            ConfigureSchemaAccess(schema, request.Operation, request.AccessLevel);
        }
        else if (request.PolicyType == PolicyType.CLS)
        {
            ConfigureFieldAccess(schema, request.FieldNames, request.Operation, request.AccessLevel);
        }

        await _dbRepository.UpdateAsync(schema);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaAccessLevelUpdate);
        return new ServiceResponse<ActionResponse>().SetSuccessMessage("CONFIGURATION_SAVED");
    }

    public async Task<ServiceResponse<ActionResponse>> CreateDataAccessPolicyAsync(CreateDataAccessPolicyRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);
        }

        var schema = await _dbRepository.GetItemAsync<SchemaDefinition>(request.SchemaId);

        var (isValid, errorMessage) = ValidateFieldNames(request.PolicyType, request.FieldNames, schema);
        if (!isValid)
        {
            return new ServiceResponse<ActionResponse>().SetErrorMessage(errorMessage)
                .SetHttpStatusCode(400);
        }
        var response = new ServiceResponse<ActionResponse>();
        var policy = new DataAccessPolicy
        {
            PolicyName = request.PolicyName,
            PolicyDescription = request.PolicyDescription,
            PolicyType = request.PolicyType,
            Operation = request.Operation,
            SchemaName = schema.SchemaName,
            SchemaId = request.SchemaId,
            FieldNames = request.FieldNames,
            RuleGroup = request.RuleGroup,
            Priority = request.Priority,
            IsAllowPolicy = request.IsAllowPolicy
        };
        var crossSchemaProblems = await CrossSchemaRuleProblemsAsync(policy, schema);
        if (crossSchemaProblems.Count > 0)
        {
            return response.SetErrors(CrossSchemaFailures(crossSchemaProblems));
        }
        policy.InjectDefaultValue();
        await _dbRepository.InsertAsync(policy);
        await ChangeSchemaFieldAccessLevelWhenCustomPolicyAppliedAsync(schema, policy);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaPolicyCreate);
        await NotifyPolicyChangedAsync("created", policy.ItemId, schema.ItemId);
        return response.SetSuccess(new ActionResponse
        {
            ItemId = policy.ItemId,
            Acknowledged = true,
            TotalImpactedData = 1
        }).SetSuccessMessage("Data_Access_Policy_Saved_Successfully");
    }

    public async Task<ServiceResponse<ActionResponse>> UpdateDataAccessPolicyAsync(UpdateDataAccessPolicyRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);
        }

        var response = new ServiceResponse<ActionResponse>();
        var filter = Builders<DataAccessPolicy>.Filter.Eq(x => x.ItemId, request.ItemId);
        var policy = await _dbRepository.GetItemAsync<DataAccessPolicy>(filter);
        if (policy is null)
        {
            return response.SetErrorMessage("Data_Access_Policy_Not_Found")
                .SetHttpStatusCode(400);
        }
        var schema = await _dbRepository.GetItemAsync<SchemaDefinition>(policy.SchemaId);
        var (isValid, errorMessage) = ValidateFieldNames(policy.PolicyType, request.FieldNames, schema);
        if (!isValid)
        {
            return response.SetErrorMessage(errorMessage)
                .SetHttpStatusCode(400);
        }
        // The policy as it would be saved, checked before anything changes.
        var changed = new DataAccessPolicy
        {
            PolicyType = policy.PolicyType,
            Operation = policy.Operation,
            SchemaName = policy.SchemaName,
            SchemaId = policy.SchemaId,
            FieldNames = request.FieldNames ?? policy.FieldNames,
            RuleGroup = request.RuleGroup ?? policy.RuleGroup,
            Priority = request.Priority ?? policy.Priority,
            IsAllowPolicy = request.IsAllowPolicy ?? policy.IsAllowPolicy
        };
        var crossSchemaProblems = await CrossSchemaRuleProblemsAsync(changed, schema!);
        if (crossSchemaProblems.Count > 0)
        {
            return response.SetErrors(CrossSchemaFailures(crossSchemaProblems));
        }
        policy.PolicyName = request.PolicyName ?? policy.PolicyName;
        policy.PolicyDescription = request.PolicyDescription ?? policy.PolicyDescription;
        policy.FieldNames = request.FieldNames ?? policy.FieldNames;
        policy.RuleGroup = request.RuleGroup ?? policy.RuleGroup;
        policy.Priority = request.Priority ?? policy.Priority;
        policy.IsAllowPolicy = request.IsAllowPolicy ?? policy.IsAllowPolicy;
        policy.ReferencePolicyId = string.Empty;
        await _dbRepository.UpdateAsync(filter, policy);
        await ChangeSchemaFieldAccessLevelWhenCustomPolicyAppliedAsync(schema, policy);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(policy.SchemaId, SchemaChangeType.SchemaPolicyUpdate);
        await NotifyPolicyChangedAsync("updated", policy.ItemId, policy.SchemaId);
        return response.SetSuccess(new ActionResponse
        {
            ItemId = policy.ItemId,
            Acknowledged = true,
            TotalImpactedData = 1
        }).SetSuccessMessage("Data_Access_Policy_Updated_Successfully");
    }
    public async Task<ServiceResponse<ActionResponse>> DeleteDataAccessPolicyAsync(string itemId)
    {
        var response = new ServiceResponse<ActionResponse>();
        var filter = Builders<DataAccessPolicy>.Filter.Eq(x => x.ItemId, itemId);
        var policy = await _dbRepository.GetItemAsync<DataAccessPolicy>(filter);
        if (policy is null)
        {
            return response.SetErrorMessage("Data_Access_Policy_Not_Found")
                .SetHttpStatusCode(404);
        }
        await _dbRepository.DeleteAsync(filter);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(policy.SchemaId, SchemaChangeType.SchemaPolicyDelete);
        await NotifyPolicyChangedAsync("deleted", policy.ItemId, policy.SchemaId);
        return response.SetSuccess(new ActionResponse
        {
            ItemId = policy.ItemId,
            Acknowledged = true,
            TotalImpactedData = 1
        }).SetSuccessMessage("Data_Access_Policy_Deleted_Successfully");
    }
    public async Task<ServiceResponse<List<DataAccessPolicyResponse>>> GetEntityDataAccessPolicyAsync(string entityName)
    {
        var response = new ServiceResponse<List<DataAccessPolicyResponse>>();
        var filter = Builders<DataAccessPolicy>.Filter.Eq(x => x.SchemaName, entityName);
        var policies = await _dbRepository.GetItemsAsync<DataAccessPolicy, DataAccessPolicyResponse>(filter);
        return response.SetSuccess(policies);
    }


    /// <summary>
    /// Why <paramref name="policy"/>, to be saved on <paramref name="schema"/>, can't be because of its cross-schema
    /// rules (EXISTS_IN / NOT_EXISTS_IN): their shape, the switch (<see cref="CrossSchemaAccessOptions"/>) and their
    /// targets, every message. A policy without such rules gets none and reads nothing from the database.
    /// </summary>
    private async Task<IReadOnlyList<string>> CrossSchemaRuleProblemsAsync(DataAccessPolicy policy, SchemaDefinition schema)
    {
        var shape = PolicyLookupRuleCheck.Shape(policy);
        if (shape.Count > 0 || !CrossSchemaPolicyChecks.UsesLookups(policy.RuleGroup))
            return shape;

        // The targets as validation lookups find them: the tenant's own schema of that name first, then a system entity
        // holding only what a lookup may see. A system schema's policy sees only system entities, and only a tenant
        // Entity takes a system entity's place (as the schema build does), so then the system entity is read too.
        var definitions = new List<SchemaDefinition> { schema };
        foreach (var name in EntityViewBuilder.PolicyLookupTargetNames([policy]))
        {
            if (string.Equals(name, schema.SchemaName, StringComparison.OrdinalIgnoreCase))
                continue;   // the policy's own schema answers for it
            var target = await DataValidationRequestValidatorMessages.FindTargetAsync(_dbRepository, name);
            if (target is not null)
                definitions.Add(target);
            if (target is { IsSystemEntity: false } && (schema.IsSystemEntity || target.SchemaType != SchemaType.Entity)
                && SystemLookupTargets.Restrict(await _dbRepository.GetItemAsync(
                    Builders<SchemaDefinition>.Filter.Eq(x => x.SchemaName, name)
                    & Builders<SchemaDefinition>.Filter.Eq(x => x.IsDeleted, false)
                    & Builders<SchemaDefinition>.Filter.Eq(x => x.IsSystemEntity, true))) is { } system)
                definitions.Add(system);
        }

        var assembled = CrossSchemaPolicyChecks.Assemble(definitions);
        return CrossSchemaPolicyChecks.Problems(policy, assembled[0], assembled, CrossSchemaPolicyChecks.LevelOf(_crossSchemaAccess));
    }

    private static List<ValidationFailure> CrossSchemaFailures(IEnumerable<string> problems) =>
        problems.Select(problem => new ValidationFailure(nameof(DataAccessPolicy.RuleGroup), problem)).ToList();

    private static void ConfigureSchemaAccess(SchemaDefinition schema, PolicyOperation operation, SchemaAccessLevel accessLevel)
    {
        if (operation == PolicyOperation.READ)
        {
            schema.ReadAccessLevel = accessLevel;
        }
        else if (operation == PolicyOperation.WRITE)
        {
            schema.WriteAccessLevel = accessLevel;
        }
        else if (operation == PolicyOperation.EDIT)
        {
            schema.EditAccessLevel = accessLevel;
        }
        else if (operation == PolicyOperation.DELETE)
        {
            schema.DeleteAccessLevel = accessLevel;
        }
    }

    private static void ConfigureFieldAccess(SchemaDefinition schema, string[] fieldNames, PolicyOperation operation, SchemaAccessLevel accessLevel)
    {
        foreach (var fieldName in fieldNames)
        {
            var field = schema.Fields.FirstOrDefault(f => f.Name == fieldName);

            if (field is null)
            {
                continue;
            }

            if (operation == PolicyOperation.READ)
            {
                field.ReadAccessLevel = accessLevel;
            }
            else if (operation == PolicyOperation.WRITE)
            {
                field.WriteAccessLevel = accessLevel;
            }
            else if (operation == PolicyOperation.EDIT)
            {
                field.EditAccessLevel = accessLevel;
            }
            else if (operation == PolicyOperation.DELETE)
            {
                field.DeleteAccessLevel = accessLevel;
            }
        }
    }

    private async Task ChangeSchemaFieldAccessLevelWhenCustomPolicyAppliedAsync(SchemaDefinition schema, DataAccessPolicy policy)
    {
        if (policy.PolicyType == PolicyType.RLS)
            return;
        foreach (var field in schema.Fields)
        {
            if (policy.FieldNames.Contains(field.Name))
            {
                field.ReadAccessLevel = policy.Operation == PolicyOperation.READ ? SchemaAccessLevel.Custom : field.ReadAccessLevel;
                field.WriteAccessLevel = policy.Operation == PolicyOperation.WRITE ? SchemaAccessLevel.Custom : field.WriteAccessLevel;
                field.EditAccessLevel = policy.Operation == PolicyOperation.EDIT ? SchemaAccessLevel.Custom : field.EditAccessLevel;
                field.DeleteAccessLevel = policy.Operation == PolicyOperation.DELETE ? SchemaAccessLevel.Custom : field.DeleteAccessLevel;
            }
        }
        await _dbRepository.UpdateAsync(schema);
    }

    private static (bool isValid, string errorMessage) ValidateFieldNames(PolicyType policyType, string[]? fieldNames = null, SchemaDefinition? schema = null)
    {
        if (schema is null)
        {
            return (false, "INVALID_SCHEMA_ID");
        }
        if (policyType == PolicyType.RLS && fieldNames is not null && fieldNames.Length > 0)
        {
            return (false, "FIELD_NAMES_ARE_NOT_ALLOWED_FOR_ROW_LEVEL_SECURITY");
        }
        else if (policyType == PolicyType.CLS && fieldNames is null)
        {
            return (false, "FIELD_NAMES_ARE_REQUIRED_FOR_COLUMN_LEVEL_SECURITY");
        }
        else if (policyType == PolicyType.CLS && fieldNames.Any(f => !schema.Fields.Any(s => s.Name == f)))
        {
            return (false, "INVALID_FIELD_NAMES");
        }
        return (true, string.Empty);
    }
}