using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Configuration.DomainService.Organizations;
using Microsoft.AspNetCore.Http;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Repositories;

namespace Scheduler.DomainService.Transfer
{
    /// <inheritdoc />
    public sealed class ScheduleTransferService : IScheduleTransferService
    {
        private const int _organizationOptionsPage = 100;

        private static readonly EnvelopeReadOptions _readOptions = new()
        {
            ExpectedFormat = ScheduleTransferRules.Format,
            CurrentVersion = ScheduleTransferRules.CurrentVersion,
        };

        private readonly IScheduleRepository _schedules;
        private readonly IDataTransferHelper _helper;
        private readonly IDataTransferJobService _jobs;
        private readonly IOrganizationReader _organizations;

        public ScheduleTransferService(IScheduleRepository schedules, IDataTransferHelper helper, IDataTransferJobService jobs, IOrganizationReader organizations)
        {
            _schedules = schedules;
            _helper = helper;
            _jobs = jobs;
            _organizations = organizations;
        }

        public async Task<DataTransferJobStarted> StartExportAsync(StartScheduleExportRequestDto? request, CancellationToken ct)
        {
            var max = _helper.Limits.MaxImportItems;
            var all = request?.All == true;
            var ids = request?.ItemIds;
            if (all == (ids is not null)
                || (ids is not null && (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)))
            {
                throw new DataTransferException(ScheduleTransferCodes.ExportSelectionInvalid, StatusCodes.Status400BadRequest);
            }

            if (ids is not null && ids.Count > max) throw TooMany(ids.Count, max);

            var read = await _schedules.GetApplicationForExportAsync(all ? null : ids, max).ConfigureAwait(false);
            int count;
            if (all)
            {
                count = read.Stored.Count;
                if (count == 0) throw new DataTransferException(DataTransferCodes.ExportNoItems, StatusCodes.Status400BadRequest);
                if (count > max) throw TooMany(count, max);
            }
            else
            {
                count = ids!.Count;
                var missing = Missing(ids, read);
                if (missing.Count > 0) throw NotFound(missing);
            }

            var parameters = new ScheduleExportParameters { All = all, ItemIds = all ? null : ids };
            return await _jobs.StartExportAsync(new StartExportJob(TransferAreas.Scheduler, parameters.ToJson(), count), ct).ConfigureAwait(false);
        }

        public async Task<UnwrappedEnvelope> ReadAsync(IFormFile? file, CancellationToken ct)
        {
            var bytes = await _helper.ReadUploadAsync(file, ct).ConfigureAwait(false);
            return _helper.Unwrap(bytes, _readOptions);
        }

        public async Task<ImportPreview> PreviewAsync(IReadOnlyList<JsonObject> items, IReadOnlyList<MaskedValue> maskedValues, CancellationToken ct)
        {
            items ??= [];
            maskedValues ??= [];
            _helper.EnsureItemCount(items.Count);
            var rows = ScheduleTransferRules.Rows(items);

            // One read of each kind, for all items together.
            var names = items.Select(i => ScheduleTransferRules.Text(i?["name"])?.Trim()).OfType<string>().Where(n => n.Length > 0)
                .Distinct(StringComparer.Ordinal).ToList();
            var sameNames = names.Count > 0 ? await _schedules.GetApplicationNamesAsync(names).ConfigureAwait(false) : new HashSet<string>();

            var secretNames = items.Select(i => i is null ? [] : ScheduleTransferRules.SecretNames(i)).ToList();
            var allSecretNames = secretNames.SelectMany(n => n).Distinct(StringComparer.Ordinal).ToList();
            var secrets = allSecretNames.Count > 0 ? await _helper.CheckSecretNamesAsync(allSecretNames, ct).ConfigureAwait(false) : new SecretNameCheck();

            var organizationIds = items.Select(i => Organization(i)).Where(o => o != ScheduleTransferRules.DefaultOrganization)
                .Distinct(StringComparer.Ordinal).ToList();
            var enabled = organizationIds.Count > 0
                ? await _organizations.GetEnabledAmongAsync(organizationIds, ct).ConfigureAwait(false)
                : new HashSet<string>();
            List<PreviewOption> options = [];
            if (rows.Any(r => r.Status == PreviewRow.StatusNew))
            {
                var page = await _organizations.GetEnabledPageAsync(null, _organizationOptionsPage, ct).ConfigureAwait(false);
                options = [new PreviewOption { Value = ScheduleTransferRules.DefaultOrganization, Label = ScheduleTransferRules.DefaultOrganization },
                    .. page.Select(o => new PreviewOption { Value = o.ItemId, Label = o.Name })];
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var item = items[i];
                if (item is null) continue;
                var row = rows[i];
                var organization = Organization(item);
                var organizationMissing = organization != ScheduleTransferRules.DefaultOrganization && !enabled.Contains(organization);
                row.Warnings = Warnings(item, row.Key, maskedValues, sameNames, secretNames[i], secrets, organizationMissing);
                row.Requires = secretNames[i]
                    .Select(n => new PreviewRequirement { Kind = PreviewRequirement.KindSecret, Name = n, Exists = secrets.Unavailable ? null : !secrets.Missing.Contains(n, StringComparer.Ordinal) })
                    .ToList();
                foreach (var field in row.Fields)
                {
                    field.Warning = row.Warnings.FirstOrDefault(w => w.Field is { } path
                        && (path == field.Field || path.StartsWith(field.Field + ".", StringComparison.Ordinal)));
                    field.TargetValue = organizationMissing && field.Field == "organizationId" ? null : field.FileValue?.DeepClone();
                    if (field.Field == "organizationId") field.Options = options;
                }
            }

            // Revision 6.9: rows that match a schedule of this project become changed or same.
            await new ScheduleImportMatcher(_schedules, _helper).MatchAsync(items, rows).ConfigureAwait(false);
            return new ImportPreview { Rows = rows, Secrets = secrets, Mode = ScheduleImportMatcher.Mode };
        }

        public async Task<DataTransferJobStarted> StartApplyAsync(ImportApplyRequest<JsonObject>? request, CancellationToken ct)
        {
            request ??= new ImportApplyRequest<JsonObject>();
            var items = request.Items ?? [];
            _helper.EnsureItemCount(items.Count);
            // Only an unknown or repeated row key is a request error; any other refusal fails its row in the job.
            _helper.ValidateChoices(request, ScheduleTransferRules.Rows(items));
            return await _jobs.StartImportAsync(
                new StartImportJob(TransferAreas.Scheduler, ScheduleTransferRules.Format, items, request.MaskedValues ?? [], request.SourceVersion, request.Rows ?? []),
                ct).ConfigureAwait(false);
        }

        private List<PreviewWarning> Warnings(JsonObject item, string key, IReadOnlyList<MaskedValue> maskedValues, IReadOnlySet<string> sameNames,
            IReadOnlyList<string> secretNames, SecretNameCheck secrets, bool organizationMissing)
        {
            var warnings = new List<PreviewWarning>();
            var masked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in maskedValues.Where(m => m.ItemKey == key))
            {
                var cleared = value.Kind == MaskedValue.KindCleared;
                if (!cleared) masked.Add(value.Field);
                warnings.Add(Warning(cleared ? DataTransferCodes.ValueCleared : DataTransferCodes.ValueMasked, value.Field));
            }

            var literals = new List<string>();
            foreach (var (header, value) in ScheduleTransferRules.Headers(item))
            {
                Inspect($"webhook.headers.{header}", header, value);
            }

            if (ScheduleTransferRules.Text((item["webhook"] as JsonObject)?["url"]) is { } url)
            {
                _helper.MaskUrlCredentials(url, out var hasCredential);
                if (hasCredential) literals.Add("webhook.url");
            }

            foreach (var (_, payloadKey, text, path) in ScheduleTransferRules.PayloadStrings(ScheduleTransferRules.ParsePayload(ScheduleTransferRules.Text(item["payload"]))))
            {
                Inspect(path, payloadKey, text);
            }

            warnings.AddRange(literals.Select(path => Warning(DataTransferCodes.LiteralCredential, path)));

            if (ScheduleTransferRules.Text(item["name"])?.Trim() is { Length: > 0 } name && sameNames.Contains(name))
            {
                warnings.Add(Warning(DataTransferCodes.SameNameExists, "name"));
            }

            if (secretNames.Count > 0 && secrets.Unavailable) warnings.Add(Warning(DataTransferCodes.SecretCheckUnavailable, null));
            foreach (var secret in secretNames)
            {
                if (secrets.Missing.Contains(secret, StringComparer.Ordinal)) warnings.Add(Warning(DataTransferCodes.SecretMissing, null, secret));
                if (secrets.Duplicates.Contains(secret, StringComparer.Ordinal)) warnings.Add(Warning(DataTransferCodes.SecretDuplicate, null, secret));
            }

            if (organizationMissing) warnings.Add(Warning(ScheduleTransferCodes.OrganizationNotFound, "organizationId"));
            return warnings;

            void Inspect(string path, string valueKey, string value)
            {
                if (_helper.IsMasked(value))
                {
                    if (masked.Add(path)) warnings.Add(Warning(DataTransferCodes.ValueMasked, path));
                }
                else if (_helper.LooksLikeLiteralCredential(valueKey, value))
                {
                    literals.Add(path);
                }
            }
        }

        private static PreviewWarning Warning(string code, string? field, string? secretName = null) => new()
        {
            Code = code,
            Field = field,
            Values = secretName is null ? null : new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["name"] = secretName },
        };

        /// <summary>The item's organization as Create stores it: missing or blank is <c>default</c>.</summary>
        internal static string Organization(JsonObject? item) =>
            OrganizationIds.Normalize(ScheduleTransferRules.Text(item?["organizationId"])).Trim();

        internal static List<string> Missing(IReadOnlyList<string> ids, ScheduleExportRead read)
        {
            var found = read.Stored.Select(s => s.ItemId).ToHashSet(StringComparer.Ordinal);
            return ids.Where(id => !found.Contains(id)).ToList();
        }

        internal static DataTransferException TooMany(int count, int max) => new(
            DataTransferCodes.ExportTooManyItems,
            StatusCodes.Status400BadRequest,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = count, ["max"] = max });

        internal static DataTransferException NotFound(IReadOnlyList<string> ids) => new(
            ScheduleTransferCodes.ScheduleNotFound,
            StatusCodes.Status400BadRequest,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["itemIds"] = ids });
    }
}
