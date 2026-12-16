using System.Text.Json.Nodes;
using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Mail.Template.Validators;
using Configuration.DomainService.Organizations;
using Configuration.DomainService.Shared.Services;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Mail.Template.Transfer;

/// <summary>
/// The mail templates of the caller's organization (story #258, build order 3). Found by name and language (exact, as
/// the service keeps them unique), in any project; ticked rows are created or updated. The mail configuration travels
/// by name and must be here before the import.
/// </summary>
public sealed class MailTemplateTransferArea : TransferArea
{
    public const string Name = "mail-template";

    public override string Area => Name;

    public override string Format => "blocks.os.mail-template";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Mail";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="MailTemplateTransferArea"/>: one template, its mail configuration by name.</summary>
public sealed class MailTemplateTransferItems(IMailTemplateService templates, IConfigurationRepository configurations) : TransferItems
{
    private const int _pageSize = 500;
    private const char _keySeparator = '\u001F';

    private Dictionary<string, string>? _configurationIds;
    private Dictionary<string, string>? _configurationNames;

    public override string Area => MailTemplateTransferArea.Name;

    /// <summary>Name and language are kept exactly as stored, so they compare exactly.</summary>
    public override StringComparer KeyComparer => StringComparer.Ordinal;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync().ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "name") is { } name ? Key(name, Text(item, "language")) : null;
    }

    public override string? NameOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var name = Text(item, "name");
        return Text(item, "language") is { } language && name is not null ? $"{name} ({language})" : name;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync().ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>The mail configuration a template names must be here.</summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var ids = await ConfigurationIdsAsync().ConfigureAwait(false);
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            if (Text(review.Item, "mailConfiguration") is { } name && !ids.ContainsKey(name))
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = "mailConfiguration", ["name"] = name });
            }
        }
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var answer = await SaveAsync(item, null).ConfigureAwait(false);
        return answer.ItemId ?? string.Empty;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return SaveAsync(item, existing.Id);
    }

    private async Task<Blocks.Genesis.BaseMutationResponse> SaveAsync(JsonObject item, string? id)
    {
        var configurationId = string.Empty;
        if (Text(item, "mailConfiguration") is { } name)
        {
            var ids = await ConfigurationIdsAsync().ConfigureAwait(false);
            if (!ids.TryGetValue(name, out configurationId)) throw Missing("mailConfiguration", name);
        }

        // Every field is sent: empty text clears what the file does not have (an empty configuration is the
        // organization default), so the template matches the file. The organization is the caller's.
        var answer = await templates.SaveTemplateAsync(new SaveMailTemplateRequest
        {
            ItemId = id,
            Name = Text(item, "name"),
            Language = Text(item, "language"),
            TemplateSubject = Text(item, "templateSubject") ?? string.Empty,
            TemplateBody = Text(item, "templateBody") ?? string.Empty,
            JsonContent = Text(item, "jsonContent") ?? string.Empty,
            ImageUrl = Text(item, "imageUrl") ?? string.Empty,
            MailConfigurationId = configurationId,
        }).ConfigureAwait(false);
        if (!answer.IsSuccess) throw Invalid(FieldOf(answer.Errors));
        return answer;
    }

    /// <summary>Every template of the caller's organization, as the file carries it.</summary>
    private async Task<List<TransferExisting>> HereAsync()
    {
        await ConfigurationIdsAsync().ConfigureAwait(false);
        var here = new List<TransferExisting>();
        var request = new GetAllMailTemplatesRequest { PageNumber = 1, PageSize = _pageSize, SortProperty = nameof(EmailTemplate.Name) };
        while (true)
        {
            var page = await templates.GetAllTemplatesAsync(request).ConfigureAwait(false);
            var found = page.Templates ?? [];
            here.AddRange(found.Where(t => !string.IsNullOrWhiteSpace(t.ItemId) && !string.IsNullOrWhiteSpace(t.Name))
                .Select(t => new TransferExisting(t.ItemId, Key(t.Name!, Blank(t.Language)), ItemOf(t))));
            if (found.Count < request.PageSize || request.PageNumber * request.PageSize >= page.TotalCount) return here;
            request.PageNumber++;
        }
    }

    private JsonObject ItemOf(EmailTemplate template)
    {
        var item = new JsonObject { ["name"] = template.Name };
        Put(item, "language", template.Language);
        Put(item, "templateSubject", template.TemplateSubject);
        Put(item, "templateBody", template.TemplateBody);
        Put(item, "jsonContent", template.JsonContent);
        Put(item, "imageUrl", template.ImageUrl);
        if (!string.IsNullOrWhiteSpace(template.MailConfigurationId) && _configurationNames!.TryGetValue(template.MailConfigurationId, out var name))
        {
            item["mailConfiguration"] = name;
        }

        return item;
    }

    /// <summary>Outbound mail configuration name → id of the caller's organization and the Default one, and id → name; read once per job.</summary>
    private async Task<Dictionary<string, string>> ConfigurationIdsAsync()
    {
        if (_configurationIds is not null) return _configurationIds;
        var organizationId = OrganizationIds.Normalize(CallerOrganization.Confined());
        var here = (await configurations.GetAllMailConfigurationsAsync(organizationId).ConfigureAwait(false))
            .Where(c => !c.IsInbound && !string.IsNullOrWhiteSpace(c.ItemId) && !string.IsNullOrWhiteSpace(c.Name))
            // The organization's own first, so its name wins over a Default one with the same name.
            .OrderBy(c => OrganizationIds.Normalize(c.OrganizationId) == organizationId ? 0 : 1)
            .ToList();
        _configurationNames = here.GroupBy(c => c.ItemId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name.Trim(), StringComparer.Ordinal);
        _configurationIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var configuration in here) _configurationIds.TryAdd(configuration.Name.Trim(), configuration.ItemId);
        return _configurationIds;
    }

    private static string Key(string name, string? language) => $"{name}{_keySeparator}{language}";

    private static string FieldOf(IDictionary<string, string>? errors) =>
        errors?.Keys.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k)) is { } field && field != "Template" ? Camel(field) : "name";

    private static void Put(JsonObject item, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Text as the file has it (not trimmed: names, subjects and bodies are kept exactly); null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public static class MailTemplateTransferServiceCollectionExtensions
{
    /// <summary>
    /// The mail template transfer area (Api and the os worker part). The template service and what it needs are added
    /// only when not there yet: the Api has them from <c>AddConfigurationServices</c>, the worker gets them here.
    /// </summary>
    public static IServiceCollection AddMailTemplateTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBlocksDataAccessOnce();
        services.TryAddSingleton<IConfigurationRepository, ConfigurationRepository>();
        services.TryAddSingleton<IMailTemplateRepository, MailTemplateRepository>();
        services.TryAddSingleton<IMailTemplateHtmlChecker, MailTemplateHtmlChecker>();
        services.TryAddSingleton<IOrganizationReader, OrganizationReader>();
        services.TryAddSingleton<IValidator<SaveMailTemplateRequest>, MailTemplateValidator>();
        services.TryAddSingleton<IMailTemplateService, MailTemplateService>();
        return services.AddNameKeyTransfer<MailTemplateTransferArea, MailTemplateTransferItems>();
    }
}
