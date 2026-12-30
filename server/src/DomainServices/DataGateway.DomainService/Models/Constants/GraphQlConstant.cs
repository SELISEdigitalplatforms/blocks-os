using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis;

namespace DataGateway.DomainService.Models.Constants;

public static class GraphQlConstant
{
    public const string ApiServiceName = "blocks-data";
    public const string WorkerServiceName = "blocks-data-worker";
    public const string DataGatewayQueueName = "blocks_uds_import_export_listener";
    public const string StorageQueueName = "blocks_storage_listener";
    public const string MigrationCompletionTopic = "migration_topic";
    public const string DataChangeTriggerQueue = "blocks_logic_workflow_data_trigger_listener";
    public const string BlocksRootDbName = "BlocksRootDb";
    public const string MOCK_DATA_TAG = "mock-data";

    public const string HardDeleteFieldName = "isHardDelete";
    public const string FilterFieldName = "filter";
    public const string WhereFieldName = "where";
    public const string OrderFieldName = "order";
    public const string InputFieldName = "input";
    public const string PagingFieldName = "paging";
    public const string DbEntityIdFieldName = Blocks.Genesis.DataAccess.Evaluation.PolicyConstants.DbEntityIdFieldName;

    public const string OwnerPermission = "OWNER";
    public const string CheckForOwnerContextKey = "CheckForOwner";

    public const string GraphQLPath = "gateway";
    public const string BlocksKeyHeaderKey = "x-blocks-key";
    public const string UnauthorizedErrorCode = "AUTH_NOT_AUTHENTICATED";
    public const string ForbiddenErrorCode = "FORBIDDEN";
    public const string ValidationErrorErrorCode = "VALIDATION_ERROR";
    public const string TooManyRootFieldsErrorCode = "DATA_GATEWAY_TOO_MANY_ROOT_FIELDS";
    public const string IntrospectionNotAllowedErrorCode = "DATA_GATEWAY_INTROSPECTION_NOT_ALLOWED";

    /// <summary>
    /// An access rule couldn't be checked, so the request was refused (Genesis <c>AccessCheckFailedException</c>): a
    /// cross-schema rule reached evaluation unresolved, or a rule has an operator the evaluators don't know. The
    /// caller's message names the schema only; the reason is logged.
    /// </summary>
    public const string AccessCheckFailedErrorCode = "DATA_GATEWAY_ACCESS_CHECK_FAILED";

    /// <summary>
    /// Root fields (<c>get…s</c>, <c>insert…</c>, …) one query or mutation may select, aliases included.
    /// Each runs its own database calls, so this bounds how far one request can fan out.
    /// </summary>
    public const int MaxRootFieldsPerOperation = 10;

    public const string TooManyFieldsErrorCode = "DATA_GATEWAY_TOO_MANY_FIELDS";
    public const string SelectionTooDeepErrorCode = "DATA_GATEWAY_SELECTION_TOO_DEEP";

    /// <summary>
    /// Field selections one operation may make at any level: aliases, meta fields (<c>__typename</c>) and every use
    /// of a fragment count. <see cref="MaxRootFieldsPerOperation"/> bounds database calls; this bounds the work of
    /// parsing, validating and writing the response (a request repeating <c>__typename</c> under 1000 aliases).
    /// </summary>
    public const int MaxFieldsPerOperation = 500;

    /// <summary>How deeply one operation may nest selections; a root field is at depth 1.</summary>
    public const int MaxSelectionDepth = 15;

    /// <summary>
    /// Stack-safety cap on how deep a validation or pre-validation walk may recurse through nested fields,
    /// inline fragments and fragment spreads before the document is rejected. This is <b>not</b> a domain
    /// limit (that is <see cref="MaxSelectionDepth"/>); it exists only so that a pathological document is
    /// rejected rather than overflowing the thread stack. A chain of thousands of fragments, each spreading
    /// the next (<c>fragment F0 on Query {{ ...F1 }}</c>, <c>F1</c> spreading <c>F2</c>, …), is flat to the
    /// parser — so the parser's own recursion limit never fires — yet recurses once per link when any walk
    /// follows it. Set far above any legitimate document (whose walk is a few dozen frames at most) and far
    /// below the thread stack limit (overflow needs several thousand frames). See finding 1527.
    /// </summary>
    public const int MaxValidationRecursionDepth = 128;

    private const string DefaultProvider = "azure";
    private const string RabbitMqProvider = "rabbitmq";

    public const int MaxNestedLevelIterationLimit = Blocks.Genesis.DataAccess.Evaluation.PolicyConstants.MaxNestedLevelIterationLimit;

    public static string TenantId { get; private set; } = string.Empty;
    public static string TenantSlug { get; private set; } = string.Empty;

    public static void SetAsTenantId(this string tenantId)
    {
        TenantId = tenantId;
    }
    public static void SetTenantInformation(string tenantId, string tenantSlug)
    {
        TenantId = tenantId;
        TenantSlug = tenantSlug;
    }

    public static MessageConfiguration GetMessageConfiguration(string messageConnectionString)
    {
        var provider = GetProvider(messageConnectionString);

        return provider switch
        {
            RabbitMqProvider => CreateRabbitMqConfiguration(),
            _ => CreateAzureServiceBusConfiguration()
        };
    }

    private static string GetProvider(string messageConnectionString)
    {
        if (Uri.TryCreate(messageConnectionString, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("amqp", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("amqps", StringComparison.OrdinalIgnoreCase)))
        {
            return RabbitMqProvider;
        }

        return DefaultProvider;
    }

    private static MessageConfiguration CreateRabbitMqConfiguration()
    {
        return new MessageConfiguration
        {
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                ConsumerSubscriptions = [ConsumerSubscription.BindToQueue(DataGatewayQueueName),
                                         ConsumerSubscription.BindToQueue(StorageQueueName)]
            }
        };
    }

    private static MessageConfiguration CreateAzureServiceBusConfiguration()
    {
        return new MessageConfiguration
        {
            AzureServiceBusConfiguration = new AzureServiceBusConfiguration
            {
                Queues = [DataGatewayQueueName, StorageQueueName],
            }
        };
    }
}
