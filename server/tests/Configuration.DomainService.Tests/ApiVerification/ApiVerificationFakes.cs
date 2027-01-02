using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.ApiVerification;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using MongoDB.Bson;

namespace Configuration.DomainService.Tests.ApiVerification;

internal sealed class FakeCatalog : IApiVerificationCatalog
{
    public List<ApiVerificationCatalogEntry> Entries { get; } = [];
    public Exception? Throws { get; set; }
    public int Reads { get; private set; }

    public Task<IReadOnlyList<ApiVerificationCatalogEntry>> GetAsync(CancellationToken cancellationToken)
    {
        Reads++;
        if (Throws is not null) throw Throws;
        return Task.FromResult<IReadOnlyList<ApiVerificationCatalogEntry>>([.. Entries]);
    }

    public FakeCatalog With(string name, bool captcha = true, bool mfa = true, bool isPublic = false, string service = "blocks-os-net-react")
    {
        Entries.Add(new ApiVerificationCatalogEntry(name, service, captcha, mfa && !isPublic, isPublic));
        return this;
    }
}

internal sealed class FakeRuleStore : IApiVerificationRuleStore
{
    public Dictionary<string, ApiVerificationRule> Rules { get; } = new(StringComparer.Ordinal);
    public List<BsonDocument> Records { get; } = [];
    public List<string> Operations { get; } = [];
    public bool FailRecord { get; set; }
    public bool FailWrite { get; set; }

    public Task<IReadOnlyList<ApiVerificationRule>> ListAsync(CancellationToken cancellationToken)
    {
        Operations.Add("list");
        return Task.FromResult<IReadOnlyList<ApiVerificationRule>>([.. Rules.Values]);
    }

    public Task<ApiVerificationRule?> FindAsync(string apiNameKey, CancellationToken cancellationToken)
    {
        Operations.Add("find");
        return Task.FromResult(Rules.GetValueOrDefault(apiNameKey));
    }

    public Task<long> CountCaptchaRulesAsync(CancellationToken cancellationToken)
    {
        Operations.Add("count");
        return Task.FromResult((long)Rules.Values.Count(r => r.RequireCaptcha));
    }

    public Task SaveAsync(ApiVerificationRule rule, CancellationToken cancellationToken)
    {
        Operations.Add("save");
        if (FailWrite) throw new InvalidOperationException("write failed");
        var created = Rules.TryGetValue(rule.ApiNameKey, out var old) ? old : null;
        rule.CreatedDate = created?.CreatedDate ?? rule.LastUpdatedDate;
        rule.CreatedBy = created?.CreatedBy ?? rule.LastUpdatedBy;
        Rules[rule.ApiNameKey] = rule;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string apiNameKey, CancellationToken cancellationToken)
    {
        Operations.Add("delete");
        if (FailWrite) throw new InvalidOperationException("write failed");
        Rules.Remove(apiNameKey);
        return Task.CompletedTask;
    }

    public Task<string> AddChangeRecordAsync(BsonDocument record, CancellationToken cancellationToken)
    {
        Operations.Add("record");
        if (FailRecord) throw new InvalidOperationException("record failed");
        Records.Add(record);
        return Task.FromResult(record["_id"].AsString);
    }

    public Task RemoveChangeRecordAsync(string recordId, CancellationToken cancellationToken)
    {
        Operations.Add("unrecord");
        Records.RemoveAll(r => r["_id"].AsString == recordId);
        return Task.CompletedTask;
    }

    public FakeRuleStore With(string name, bool captcha = false, bool mfa = false, bool userless = false, bool background = false, string service = "blocks-os-net-react")
    {
        Rules[ApiVerificationRule.KeyOf(name)] = new ApiVerificationRule
        {
            ItemId = Guid.NewGuid().ToString(),
            ApiName = name,
            ApiNameKey = ApiVerificationRule.KeyOf(name),
            Service = service,
            RequireCaptcha = captcha,
            RequireMfa = mfa,
            AllowUserless = userless,
            AllowBackground = background,
            CreatedBy = "first-admin",
            CreatedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        return this;
    }
}

internal sealed class FakeCaptchaUsability : ICaptchaUsability
{
    public bool Usable { get; set; } = true;
    public int Reads { get; private set; }

    public Task<IReadOnlyList<CaptchaCandidate>> ReadRecordsAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<CaptchaCandidate>>([]);
    }

    public Task<bool> IsUsableAsync(IReadOnlyList<CaptchaCandidate> records, CancellationToken cancellationToken) =>
        Task.FromResult(Usable);

    public Task<CaptchaV3Rows> ReadV3Async(CancellationToken cancellationToken) => Task.FromResult(CaptchaV3Rows.None);

    public Task<bool> IsV3UsableAsync(CaptchaV3Settings? settings, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>"Captcha is configured", counted as one read like the records read it replaced.</summary>
    public Task<bool> IsConfiguredAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Usable);
    }
}

internal sealed class FakeMfaAvailability : IMfaAvailability
{
    public bool Enabled { get; set; } = true;
    public int Reads { get; private set; }

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Enabled);
    }
}
