using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using MongoDB.Bson;
using Workflow.DomainService.Import;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Transfer
{
    /// <summary>The rows of 6.5 for a list of items, and what the apply job needs again (the alert targets found).</summary>
    public sealed class WorkflowImportCheck
    {
        public IReadOnlyList<PreviewRow> Rows { get; init; } = [];

        public SecretNameCheck Secrets { get; init; } = new();

        /// <summary>The alert targets of the items that are visible target workflows with an Error Trigger.</summary>
        public IReadOnlySet<string> AlertTargets { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// The field rules of spec #284 6.5 and 6.6, applied in the preview and again in the apply job: one row per item with
    /// its status, warnings, requirements and Keep + Check fields. Reads the target through
    /// <see cref="IWorkflowImportTargetReader"/> (one batched call per kind) and S1's secret check; never writes. Rows and
    /// warnings carry codes, field paths and reference names only, never a stored value.
    /// </summary>
    public sealed class WorkflowImportFieldRules
    {
        // What a field is checked against. The first group must exist (REFERENCE_MISSING), the second should
        // (VALUE_DOES_NOT_FIT, a warning the user may keep); "none" is shown without a target check.
        private const string _checkFunction = "function";
        private const string _checkFunctionRoute = "functionRoute";
        private const string _checkProxy = "proxy";
        private const string _checkProxySlug = "proxySlug";
        private const string _checkAction = "action";
        private const string _checkCollection = "collection";
        private const string _checkSchema = "schema";
        private const string _checkOrganization = "organization";
        private const string _checkRole = "role";
        private const string _checkPermission = "permission";
        private const string _checkUser = "user";
        private const string _checkClientCredential = "clientCredential";
        private const string _checkMailTemplate = "mailTemplate";
        private const string _checkNotificationConfig = "notificationConfig";
        private const string _checkFile = "file";
        private const string _checkNone = "none";

        // Not a field: the items' alert targets, looked up among the visible workflows with an Error Trigger.
        private const string _alertTargetKey = "alertTarget";

        private const string _defaultOrganization = "default";

        private static readonly HashSet<string> _mustExist = new(StringComparer.Ordinal)
        {
            _checkFunction, _checkFunctionRoute, _checkProxy, _checkProxySlug, _checkAction, _checkCollection, _checkSchema,
        };

        /// <summary>Header and query maps whose sensitive keys hold credentials (S1 Secrets).</summary>
        internal static readonly HashSet<string> MapKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "headers", "queryParameters", "queryParams", "restQueryParams", "pathParams", "pathParameters",
        };

        /// <summary>Free text: never rewritten, only flagged.</summary>
        private static readonly HashSet<string> _freeTextKeys = new(StringComparer.OrdinalIgnoreCase) { "script", "body", "payload", "restBody" };

        private readonly IWorkflowImportTargetReader _reader;
        private readonly IDataTransferHelper _helper;

        public WorkflowImportFieldRules(IWorkflowImportTargetReader reader, IDataTransferHelper helper)
        {
            _reader = reader;
            _helper = helper;
        }

        public async Task<WorkflowImportCheck> CheckAsync(IReadOnlyList<JsonObject> items, IReadOnlyList<MaskedValue> maskedValues, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(items);
            var parsed = items.Select((item, index) => ParsedItem.Of(item, index)).ToList();
            var open = parsed.Where(p => !p.Blocked).ToList();
            var fields = open.ToDictionary(p => p.Index, Fields);
            var lookups = await LookUpAsync(open, fields.Values.SelectMany(f => f).ToList(), ct).ConfigureAwait(false);

            var rows = parsed.Select(p => p.Blocked
                ? new PreviewRow { Key = p.Key, Name = p.Name, Status = PreviewRow.StatusBlocked, ReasonCode = WorkflowTransferCodes.InvalidItem }
                : Row(p, fields[p.Index], parsed, lookups, maskedValues ?? [])).ToList();

            return new WorkflowImportCheck { Rows = rows, Secrets = lookups.Secrets, AlertTargets = lookups.Existing(_alertTargetKey) };
        }

        /// <summary>True when the item has an Error Trigger node (an alert may point at it).</summary>
        public static bool HasErrorTrigger(JsonObject item) =>
            Nodes(item).Any(n => n.Type == LogicConstants.ErrorTriggerNodeType && WorkflowTransferPaths.Text(n.Node["category"]) == LogicConstants.TriggerCategory);

        /// <summary>The item's <c>settings.alert.workflowId</c>, or null.</summary>
        public static string? AlertWorkflowId(JsonObject item) =>
            item?["settings"] is JsonObject settings && settings["alert"] is JsonObject alert ? NonEmpty(WorkflowTransferPaths.Text(alert["workflowId"])) : null;

        /// <summary>The nodes and edges as the import maps them (new ids), or null when the item cannot be mapped.</summary>
        public static RemappedWorkflow? Remap(JsonObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item["nodes"] is not JsonArray || item["edges"] is not JsonArray) return null;
            try
            {
                return WorkflowImportMapper.RemapAndSanitise(JsonSerializer.SerializeToElement(item));
            }
            catch (Exception ex) when (ex is FormatException or BsonException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                return null;
            }
        }

        /// <summary>Puts the user's value of a Keep + Check field (a path of <see cref="CheckAsync"/>'s rows) into the item.</summary>
        public static void SetField(JsonObject item, string path, JsonNode? value)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(path);
            const string nodePrefix = WorkflowTransferPaths.Nodes + "[";
            const string parameterInfix = "]." + WorkflowTransferPaths.Parameters + ".";
            var infix = path.IndexOf(parameterInfix, StringComparison.Ordinal);
            if (!path.StartsWith(nodePrefix, StringComparison.Ordinal) || infix < 0)
            {
                item[path] = value?.DeepClone();
                return;
            }

            var nodeId = path[nodePrefix.Length..infix];
            var key = path[(infix + parameterInfix.Length)..];
            var node = Nodes(item).FirstOrDefault(n => n.Id == nodeId)?.Node;
            if (node is null) return;
            if (node["parameters"] is not JsonObject parameters)
            {
                parameters = [];
                node["parameters"] = parameters;
            }

            WorkflowTransferPaths.TryGet(parameters, key, out var actualKey, out _);
            parameters[actualKey] = value?.DeepClone();
        }

        // ---------------------------------------------------------------- rows

        private PreviewRow Row(ParsedItem item, IReadOnlyList<FieldRef> fields, IReadOnlyList<ParsedItem> all, Lookups lookups, IReadOnlyList<MaskedValue> maskedValues)
        {
            var warnings = new List<PreviewWarning>();
            var requires = new List<PreviewRequirement>();

            foreach (var masked in maskedValues.Where(m => m.ItemKey == item.Key))
            {
                warnings.Add(Warning(masked.Kind == MaskedValue.KindCleared ? DataTransferCodes.ValueCleared : DataTransferCodes.ValueMasked, masked.Field));
            }

            if (item.NodesDropped > 0) warnings.Add(Warning(WorkflowTransferCodes.NodesDropped, null, ("count", item.NodesDropped)));
            if (item.EdgesDropped > 0) warnings.Add(Warning(WorkflowTransferCodes.EdgesDropped, null, ("count", item.EdgesDropped)));
            if (lookups.NameCounts.TryGetValue(item.Name ?? string.Empty, out var sameName) && sameName > 0)
            {
                warnings.Add(Warning(DataTransferCodes.SameNameExists, "name", ("count", sameName)));
            }

            if (AlertWorkflowId(item.Item) is { } alertTarget
                && !all.Any(o => !o.Blocked && o.SourceId == alertTarget && HasErrorTrigger(o.Item))
                && !lookups.Existing(_alertTargetKey).Contains(alertTarget))
            {
                warnings.Add(Warning(WorkflowTransferCodes.AlertTargetCleared, "settings.alert.workflowId"));
            }

            var literals = new List<string>();
            foreach (var node in Nodes(item.Item))
            {
                warnings.AddRange(ClearedValues(node));
                literals.AddRange(LiteralCredentials(node));
            }

            warnings.AddRange(literals.Select(path => Warning(DataTransferCodes.LiteralCredential, path)));

            foreach (var name in SecretNames(item.Item))
            {
                var missing = lookups.Secrets.Missing.Contains(name, StringComparer.Ordinal);
                requires.Add(new PreviewRequirement { Kind = PreviewRequirement.KindSecret, Name = name, Exists = lookups.Secrets.Unavailable ? null : !missing });
                if (missing) warnings.Add(Warning(DataTransferCodes.SecretMissing, null, ("name", name)));
            }

            var previewFields = new List<PreviewField>();
            foreach (var field in fields)
            {
                previewFields.Add(Field(field, lookups, literals, warnings, requires));
            }

            return new PreviewRow
            {
                Key = item.Key,
                Name = item.Name,
                Status = PreviewRow.StatusNew,
                Warnings = warnings,
                Requires = requires,
                Fields = previewFields,
            };
        }

        private static PreviewField Field(FieldRef field, Lookups lookups, List<string> literals, List<PreviewWarning> warnings, List<PreviewRequirement> requires)
        {
            PreviewWarning? warning = null;
            var missing = field.Values.Where(v => !lookups.Exists(field.Check, v, field.Scope)).ToList();
            if (_mustExist.Contains(field.Check))
            {
                var kind = field.Check == _checkProxySlug ? _checkProxy : field.Check;
                foreach (var value in field.Values)
                {
                    if (!requires.Any(r => r.Kind == kind && r.Name == value))
                    {
                        requires.Add(new PreviewRequirement { Kind = kind, Name = value, Exists = !missing.Contains(value) });
                    }
                }

                if (missing.Count > 0) warning = Warning(DataTransferCodes.ReferenceMissing, field.Path, ("kind", kind), ("name", missing[0]));
            }
            else if (missing.Count > 0)
            {
                warning = Warning(DataTransferCodes.ValueDoesNotFit, field.Path, ("name", missing[0]));
            }
            else if (literals.Any(path => path == field.Path || path.StartsWith(field.Path + ".", StringComparison.Ordinal) || path.StartsWith(field.Path + "[", StringComparison.Ordinal)))
            {
                warning = Warning(DataTransferCodes.LiteralCredential, field.Path);
            }

            if (warning is not null && warning.Code != DataTransferCodes.LiteralCredential) warnings.Add(warning);

            return new PreviewField
            {
                Field = field.Path,
                FileValue = field.FileValue?.DeepClone(),
                TargetValue = field.Check != _checkNone && missing.Count == 0 ? field.FileValue?.DeepClone() : null,
                Options = lookups.Options(field.Check, field.Scope),
                Warning = warning,
            };
        }

        /// <summary>MAILBOX_CLEARED and AGENT_CLEARED: values the import always clears.</summary>
        private static IEnumerable<PreviewWarning> ClearedValues(NodeView node)
        {
            var (code, keys) = ClearedKeys(node.Type);
            if (code is null) yield break;
            foreach (var key in keys)
            {
                if (WorkflowTransferPaths.TryGet(node.Parameters, key, out var actualKey, out var value) && !IsBlank(value))
                {
                    yield return Warning(code, WorkflowTransferPaths.Parameter(node.Id, actualKey));
                }
            }
        }

        /// <summary>The node values the import clears (6.6): the email trigger's mailbox and the agent.</summary>
        internal static (string? Code, string[] Keys) ClearedKeys(string type) => type switch
        {
            "email" => (WorkflowTransferCodes.MailboxCleared, ["mailServerConfigurationId", "mailbox_composite"]),
            "agent" => (WorkflowTransferCodes.AgentCleared, ["agent", "AgentId", "WidgetId"]),
            _ => (null, []),
        };

        /// <summary>The paths of literal credentials (S1): sensitive map keys, JSON bodies, URL credentials, free text.</summary>
        private List<string> LiteralCredentials(NodeView node)
        {
            var paths = new List<string>();
            foreach (var (key, value) in node.Parameters)
            {
                var path = WorkflowTransferPaths.Parameter(node.Id, key);
                switch (value)
                {
                    case JsonObject map when MapKeys.Contains(key):
                        foreach (var (entryKey, entryValue) in map)
                        {
                            if (_helper.LooksLikeLiteralCredential(entryKey, WorkflowTransferPaths.Text(entryValue))) paths.Add(WorkflowTransferPaths.Child(path, entryKey));
                        }

                        break;
                    case JsonObject or JsonArray when string.Equals(key, "body", StringComparison.OrdinalIgnoreCase):
                        BodyCredentials(path, null, value, paths);
                        break;
                    case JsonValue when string.Equals(key, "url", StringComparison.OrdinalIgnoreCase):
                        _helper.MaskUrlCredentials(WorkflowTransferPaths.Text(value), out var masked);
                        if (masked) paths.Add(path);
                        break;
                    case JsonValue when _freeTextKeys.Contains(key):
                        var text = WorkflowTransferPaths.Text(value);
                        if (!string.IsNullOrEmpty(text) && !string.Equals(_helper.RedactText(text), text, StringComparison.Ordinal)) paths.Add(path);
                        break;
                }
            }

            return paths;
        }

        internal const string FormValueKey = "value";

        /// <summary>
        /// The field name of a form or multipart body row (<c>{"key": "name", "value": "…", "type": "…"}</c>), or null
        /// when <paramref name="entry"/> is not one. The name is not a credential; the value is judged by the name.
        /// </summary>
        internal static string? FormFieldName(JsonObject entry) =>
            entry.TryGetPropertyValue("key", out var name) && WorkflowTransferPaths.Text(name) is { } text
            && entry.ContainsKey(FormValueKey) && entry.All(p => p.Key is "key" or FormValueKey or "type")
                ? text
                : null;

        private void BodyCredentials(string path, string? key, JsonNode? node, List<string> paths)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (childKey, child) in obj) BodyCredentials(WorkflowTransferPaths.Child(path, childKey), childKey, child, paths);
                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        // A form or multipart row: the key is the field name, only the value can be a credential.
                        if (array[i] is JsonObject row && FormFieldName(row) is { } fieldName)
                        {
                            BodyCredentials(WorkflowTransferPaths.Child($"{path}[{i}]", FormValueKey), fieldName, row[FormValueKey], paths);
                        }
                        else
                        {
                            BodyCredentials($"{path}[{i}]", key, array[i], paths);
                        }
                    }

                    break;
                case JsonValue value when _helper.LooksLikeLiteralCredential(key, WorkflowTransferPaths.Text(value)):
                    paths.Add(path);
                    break;
            }
        }

        private List<string> SecretNames(JsonObject item)
        {
            var names = new List<string>();
            foreach (var node in Nodes(item))
            {
                foreach (var name in _helper.FindSecretNames(node.Parameters))
                {
                    if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
                }
            }

            return names;
        }

        // ---------------------------------------------------------------- fields

        /// <summary>The Keep + Check fields of one item (6.6), item properties first, then nodes in file order.</summary>
        private static List<FieldRef> Fields(ParsedItem item)
        {
            var fields = new List<FieldRef>();
            if (item.Item.TryGetPropertyValue("organizationId", out var organization))
            {
                fields.Add(FieldRef.Of("organizationId", organization, _checkOrganization));
            }

            if (item.Item.TryGetPropertyValue("tags", out var tags)) fields.Add(new FieldRef("tags", tags, _checkNone, [], null));
            if (item.Item.TryGetPropertyValue("language", out var language)) fields.Add(new FieldRef("language", language, _checkNone, [], null));

            foreach (var node in Nodes(item.Item))
            {
                foreach (var (key, check) in NodeFields(node.Type))
                {
                    if (!WorkflowTransferPaths.TryGet(node.Parameters, key, out var actualKey, out var value)) continue;
                    var path = WorkflowTransferPaths.Parameter(node.Id, actualKey);
                    var scope = check == _checkFunctionRoute && WorkflowTransferPaths.TryGet(node.Parameters, "functionId", out _, out var functionId)
                        ? WorkflowTransferPaths.Text(functionId)
                        : null;
                    fields.Add(check is _checkRole or _checkPermission
                        ? new FieldRef(path, value, check, Literals((value as JsonObject)?["values"]), null)
                        : FieldRef.Of(path, value, check, scope));
                }
            }

            return fields;
        }

        /// <summary>The Keep + Check parameters of a node type and what each is checked against.</summary>
        private static (string Key, string Check)[] NodeFields(string type) => type switch
        {
            LogicConstants.WebhookTriggerNodeType => [("organizationId", _checkOrganization), ("roles", _checkRole), ("permissions", _checkPermission)],
            "httpRequest" => [("clientId", _checkClientCredential), ("url", _checkNone), ("headers", _checkNone), ("body", _checkNone)],
            "dataAction" => [("clientId", _checkClientCredential), ("collectionName", _checkCollection), ("schemaName", _checkSchema)],
            "dataGateway" => [("collectionName", _checkCollection), ("schemaName", _checkSchema)],
            "iamUser" => [("clientId", _checkClientCredential)],
            "sendMail" => [("Template", _checkMailTemplate), ("Attachments", _checkFile)],
            "notification" => [("ConfigurationName", _checkNotificationConfig), ("OrganizationId", _checkOrganization), ("UserIds", _checkUser)],
            "function" => [("clientId", _checkClientCredential), ("functionId", _checkFunction), ("route", _checkFunctionRoute)],
            "proxy" => [("proxyId", _checkProxy), ("slug", _checkProxySlug)],
            LogicConstants.ActionTriggerNodeType => [("eventName", _checkAction)],
            "code" => [("script", _checkNone)],
            _ => [],
        };

        /// <summary>The literal values to check: strings that are not blank and hold no <c>{{…}}</c> expression.</summary>
        private static List<string> Literals(JsonNode? value) => value switch
        {
            JsonArray array => array.Select(WorkflowTransferPaths.Text).Where(IsLiteral).Select(v => v!).Distinct(StringComparer.Ordinal).ToList(),
            _ => IsLiteral(WorkflowTransferPaths.Text(value)) ? [WorkflowTransferPaths.Text(value)!] : [],
        };

        private static bool IsLiteral(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Contains("{{", StringComparison.Ordinal);

        // ---------------------------------------------------------------- lookups

        private async Task<Lookups> LookUpAsync(IReadOnlyList<ParsedItem> items, IReadOnlyList<FieldRef> fields, CancellationToken ct)
        {
            var lookups = new Lookups();
            IReadOnlyList<string> Values(string check) => fields.Where(f => f.Check == check).SelectMany(f => f.Values).Distinct(StringComparer.Ordinal).ToList();

            async Task Ask(string check, Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlySet<string>>> read)
            {
                var values = check == _alertTargetKey
                    ? items.Select(i => AlertWorkflowId(i.Item)).OfType<string>().Distinct(StringComparer.Ordinal).ToList()
                    : Values(check);
                if (values.Count > 0) lookups.Found[check] = await read(values, ct).ConfigureAwait(false);
            }

            await Ask(_checkProxy, _reader.ExistingProxiesAsync).ConfigureAwait(false);
            await Ask(_checkProxySlug, _reader.ExistingProxySlugsAsync).ConfigureAwait(false);
            await Ask(_checkAction, _reader.ExistingActionsAsync).ConfigureAwait(false);
            await Ask(_checkCollection, _reader.ExistingCollectionsAsync).ConfigureAwait(false);
            await Ask(_checkSchema, _reader.ExistingSchemasAsync).ConfigureAwait(false);
            await Ask(_checkRole, _reader.ExistingRolesAsync).ConfigureAwait(false);
            await Ask(_checkPermission, _reader.ExistingPermissionsAsync).ConfigureAwait(false);
            await Ask(_checkUser, _reader.ExistingUsersAsync).ConfigureAwait(false);
            await Ask(_checkClientCredential, _reader.ExistingClientCredentialsAsync).ConfigureAwait(false);
            await Ask(_checkMailTemplate, _reader.ExistingMailTemplatesAsync).ConfigureAwait(false);
            await Ask(_checkNotificationConfig, _reader.ExistingNotificationConfigsAsync).ConfigureAwait(false);
            await Ask(_checkFile, _reader.ExistingFilesAsync).ConfigureAwait(false);
            await Ask(_alertTargetKey, _reader.ExistingAlertTargetsAsync).ConfigureAwait(false);

            var organizations = Values(_checkOrganization).Where(o => !IsDefaultOrganization(o)).ToList();
            if (organizations.Count > 0) lookups.Found[_checkOrganization] = await _reader.ExistingOrganizationsAsync(organizations, ct).ConfigureAwait(false);
            if (fields.Any(f => f.Check == _checkOrganization)) lookups.Organizations = await _reader.EnabledOrganizationsAsync(ct).ConfigureAwait(false);
            if (fields.Any(f => f.Check is _checkFunction or _checkFunctionRoute)) lookups.Functions = await _reader.FunctionRoutesAsync(ct).ConfigureAwait(false);

            var names = items.Select(i => i.Name).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > 0) lookups.NameCounts = await _reader.WorkflowNamesCountAsync(names, ct).ConfigureAwait(false);

            var secretNames = items.SelectMany(i => SecretNames(i.Item)).Distinct(StringComparer.Ordinal).ToList();
            if (secretNames.Count > 0) lookups.Secrets = await _helper.CheckSecretNamesAsync(secretNames, ct).ConfigureAwait(false);
            return lookups;
        }

        private static bool IsDefaultOrganization(string value) => string.Equals(value, _defaultOrganization, StringComparison.OrdinalIgnoreCase);

        private sealed class Lookups
        {
            public Dictionary<string, IReadOnlySet<string>> Found { get; } = new(StringComparer.Ordinal);

            public IReadOnlyDictionary<string, IReadOnlyList<string>> Functions { get; set; } = new Dictionary<string, IReadOnlyList<string>>();

            public IReadOnlyList<PreviewOption> Organizations { get; set; } = [];

            public IReadOnlyDictionary<string, int> NameCounts { get; set; } = new Dictionary<string, int>();

            public SecretNameCheck Secrets { get; set; } = new();

            public IReadOnlySet<string> Existing(string check) =>
                Found.TryGetValue(check, out var found) ? found : new HashSet<string>(StringComparer.Ordinal);

            public bool Exists(string check, string value, string? scope) => check switch
            {
                _checkNone => true,
                _checkOrganization => IsDefaultOrganization(value) || Existing(check).Contains(value),
                _checkFunction => Functions.ContainsKey(value),
                _checkFunctionRoute => scope is not null && Functions.TryGetValue(scope, out var routes)
                    && routes.Any(r => string.Equals(NormalizeRoute(r), NormalizeRoute(value), StringComparison.Ordinal)),
                _ => Existing(check).Contains(value),
            };

            public List<PreviewOption>? Options(string check, string? scope) => check switch
            {
                _checkOrganization => [new PreviewOption { Value = _defaultOrganization, Label = _defaultOrganization }, .. Organizations],
                _checkFunction => Functions.Keys.Order(StringComparer.Ordinal).Select(id => new PreviewOption { Value = id, Label = id }).ToList(),
                _checkFunctionRoute => scope is not null && Functions.TryGetValue(scope, out var routes)
                    ? routes.Select(r => new PreviewOption { Value = r, Label = r }).ToList()
                    : [],
                _ => null,
            };

            /// <summary>A route as <c>"METHOD path"</c>, the method upper case, single-spaced.</summary>
            private static string NormalizeRoute(string route)
            {
                var parts = route.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return parts.Length == 2 ? parts[0].ToUpperInvariant() + " " + parts[1] : route.Trim();
            }
        }

        // ---------------------------------------------------------------- items

        private static PreviewWarning Warning(string code, string? field, params (string Key, JsonNode? Value)[] values) => new()
        {
            Code = code,
            Field = field,
            Values = values.Length == 0 ? null : values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal),
        };

        private static bool IsBlank(JsonNode? value) => value is null || WorkflowTransferPaths.Text(value) is { Length: 0 };

        private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

        internal static IEnumerable<NodeView> Nodes(JsonObject item)
        {
            if (item?["nodes"] is not JsonArray nodes) yield break;
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not JsonObject node) continue;
                var id = WorkflowTransferPaths.Text(node["id"]);
                yield return new NodeView(
                    string.IsNullOrEmpty(id) ? i.ToString(CultureInfo.InvariantCulture) : id,
                    WorkflowTransferPaths.Text(node["type"]) ?? string.Empty,
                    node["parameters"] as JsonObject ?? [],
                    node);
            }
        }

        internal sealed record NodeView(string Id, string Type, JsonObject Parameters, JsonObject Node);

        private sealed record FieldRef(string Path, JsonNode? FileValue, string Check, IReadOnlyList<string> Values, string? Scope)
        {
            public static FieldRef Of(string path, JsonNode? value, string check, string? scope = null) =>
                new(path, value, check, check == _checkNone ? [] : Literals(value), scope);
        }

        private sealed record ParsedItem(int Index, string Key, JsonObject Item, string? Name, string? SourceId, bool Blocked, int NodesDropped, int EdgesDropped)
        {
            public static ParsedItem Of(JsonObject item, int index)
            {
                var key = index.ToString(CultureInfo.InvariantCulture);
                var name = item is null ? null : WorkflowTransferPaths.Text(item["name"]);
                if (item is null || string.IsNullOrWhiteSpace(name) || item["settings"] is not JsonObject
                    || item["nodes"] is not JsonArray nodes || item["edges"] is not JsonArray edges
                    || Remap(item) is not { } remapped
                    // An empty workflow imports as empty; a file whose steps are all invalid is refused.
                    || (nodes.Count > 0 && remapped.Nodes.Count == 0))
                {
                    return new ParsedItem(index, key, item ?? [], name, null, true, 0, 0);
                }

                return new ParsedItem(index, key, item, name, NonEmpty(WorkflowTransferPaths.Text(item["sourceId"])), false,
                    nodes.Count - remapped.Nodes.Count, edges.Count - remapped.Edges.Count);
            }
        }
    }
}
