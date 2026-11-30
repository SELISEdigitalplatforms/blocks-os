using MongoDB.Bson;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Utils
{
    /// <summary>
    /// The one place a workflow, version, execution or node list passes through to be cleaned, formatted and
    /// stripped. Services call <c>Sanitize</c> before every write and before building every response; a new
    /// rule (validation, formatting, clean-up) is added here once and every caller gets it.
    /// <para>Rules today:</para>
    /// <list type="bullet">
    /// <item>Remove the legacy client-credential keys older editors saved on a node
    /// (<c>clientSecret</c> and the <c>clientCredential_composite</c> <c>id:::secret</c>). Nodes store only
    /// <c>clientId</c> and the secret is read from IAM.</item>
    /// <item>A Manual Trigger node (<c>Type == "manual"</c>, any <c>Category</c>) never keeps parameters: they
    /// become <c>{}</c>, also when they were <c>null</c>. Without an <c>authType</c> the webhook endpoints refuse
    /// its id. Its <c>Settings</c> and <c>PinData</c> are not touched.</item>
    /// </list>
    /// <para>Sanitize changes only the object passed in; on a read it never writes to storage.</para>
    /// </summary>
    public static class WorkflowProcessor
    {
        private const string ClientIdKey = "clientId";
        private const string ClientSecretKey = "clientSecret";
        private const string ClientCredentialCompositeKey = "clientCredential_composite";
        private const string CompositeSeparator = ":::";

        // ---------------------------------------------------------------- entry points

        public static void Sanitize(WorkflowEntity? workflow) => Sanitize(workflow?.Nodes);

        public static void Sanitize(WorkflowVersionEntity? version) => Sanitize(version?.Snapshot);

        public static void Sanitize(WorkflowExecutionEntity? execution) => Sanitize(execution?.WorkflowSnapshot);

        public static void Sanitize(IEnumerable<NodeEntity>? nodes)
        {
            if (nodes is null)
            {
                return;
            }

            foreach (var node in nodes)
            {
                if (node is null)
                {
                    continue;
                }

                if (string.Equals(node.Type, LogicConstants.ManualTriggerNodeType, StringComparison.Ordinal))
                {
                    node.Parameters = new BsonDocument();
                }
                else if (node.Parameters is not null)
                {
                    StripClientSecret(node.Parameters);
                }
            }
        }

        /// <summary>
        /// Run output items carry a copy of their node's parameters in <c>Data.Parameters</c>; typed nodes write
        /// it from their parameters class, so the key may be PascalCase (<c>ClientSecret</c>).
        /// </summary>
        public static void Sanitize(IEnumerable<WorkflowItemExecutionEntity>? items)
        {
            if (items is null)
            {
                return;
            }

            foreach (var item in items.Where(i => i?.Data?.Parameters is { IsBsonDocument: true }))
            {
                StripClientSecret(item.Data.Parameters.AsBsonDocument);
            }
        }

        // ---------------------------------------------------------------- rules

        /// <summary>
        /// Removes the legacy <c>clientSecret</c> and <c>clientCredential_composite</c> keys. When <c>clientId</c>
        /// is missing or blank, it is taken from the composite first (the part before <c>:::</c>), as the
        /// editor's upgrade does, so the node keeps its client.
        /// </summary>
        private static void StripClientSecret(BsonDocument parameters)
        {
            var clientIdFromComposite = ClientIdFromComposite(parameters);
            if (!string.IsNullOrEmpty(clientIdFromComposite) && !HasClientId(parameters))
            {
                parameters[ClientIdKey] = clientIdFromComposite;
            }

            StripParameterKeys(parameters, [ClientSecretKey, ClientCredentialCompositeKey]);
        }

        /// <summary>Removes the given top-level keys from <paramref name="parameters"/>, in any letter case.</summary>
        private static void StripParameterKeys(BsonDocument parameters, IReadOnlyCollection<string> keys)
        {
            var names = parameters.Names
                .Where(name => keys.Any(key => string.Equals(name, key, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            foreach (var name in names)
            {
                parameters.Remove(name);
            }
        }

        private static bool HasClientId(BsonDocument parameters) =>
            parameters.Elements.Any(e =>
                string.Equals(e.Name, ClientIdKey, StringComparison.OrdinalIgnoreCase)
                && e.Value.IsString
                && !string.IsNullOrWhiteSpace(e.Value.AsString));

        private static string ClientIdFromComposite(BsonDocument parameters)
        {
            var compositeName = parameters.Names
                .FirstOrDefault(name => string.Equals(name, ClientCredentialCompositeKey, StringComparison.OrdinalIgnoreCase));
            if (compositeName is null || !parameters[compositeName].IsString)
            {
                return string.Empty;
            }

            var composite = parameters[compositeName].AsString;
            var separator = composite.IndexOf(CompositeSeparator, StringComparison.Ordinal);
            return (separator < 0 ? composite : composite[..separator]).Trim();
        }
    }
}
