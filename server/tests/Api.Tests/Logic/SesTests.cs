using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Mail.DomainService.Ses;
using MongoDB.Driver;

namespace Api.Tests.Logic;

/// <summary>
/// SES events through the merged Api (design §7.1): <c>POST /logic/SesEvents/Receive</c>, anonymous and outside
/// <c>/api</c>, as Amazon SNS posts them (no tenant, no token, a <c>text/plain</c> body). A validly signed SNS message
/// is processed; a tampered one, one whose certificate is not on <c>sns.&lt;region&gt;.amazonaws.com</c>, and a
/// subscription confirmation whose <c>SubscribeURL</c> host is not under <c>.amazonaws.com</c> answer 400 and make no
/// outbound call. The SNS signing certificate is generated per run and served (to the Api's certificate client only)
/// by <see cref="RecordingHandler"/>, which never reaches the network.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SesTests : IDisposable
{
    private const string ReceivePath = "/logic/SesEvents/Receive";
    private const string CertUrl = "https://sns.eu-west-1.amazonaws.com/SimpleNotificationService-0000000000000000000000.pem";

    // One signing key for the run: the Api keeps a fetched SNS certificate per URL for the life of the process.
    private static readonly RSA _key = RSA.Create(2048);
    private static readonly string _certificatePem = CreateCertificatePem();

    private readonly ApiFactory _api;

    public SesTests(ApiFactory api)
    {
        _api = api;
        RecordingHandler.Instance.Reset();
        RecordingHandler.Instance.Responder = message => message.RequestUri!.AbsoluteUri switch
        {
            CertUrl => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_certificatePem) },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<ConfirmSubscriptionResponse/>") },
        };
    }

    public void Dispose() => RecordingHandler.Instance.Reset();

    private static string CreateCertificatePem()
    {
        var request = new CertificateRequest("CN=sns.amazonaws.com", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return certificate.ExportCertificatePem();
    }

    /// <summary>
    /// Posts one genuine message, so the Api has SNS's certificate (it fetches it once per URL, from amazonaws.com
    /// only), then forgets the requests: what follows must make no outbound call at all.
    /// </summary>
    private async Task WarmAsync()
    {
        using var response = await PostAsync(Signed(Notification("ses-warm-" + Guid.NewGuid().ToString("N"))));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        RecordingHandler.Instance.ClearRequests();
    }

    private static JsonObject Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logic", "Fixtures", name + ".json")))!.AsObject();

    /// <summary>Signs the message the way SNS does (SignatureVersion 2: SHA256withRSA over the canonical string).</summary>
    private JsonObject Signed(JsonObject message, string version = "2")
    {
        message["SignatureVersion"] = version;
        message["SigningCertURL"] = CertUrl;
        var envelope = message.Deserialize<SnsEnvelope>()!;
        var canonical = SnsMessageValidator.CanonicalString(envelope)!;
        var algorithm = version == "1" ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256;
        message["Signature"] = Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(canonical), algorithm, RSASignaturePadding.Pkcs1));
        return message;
    }

    private JsonObject Notification(string messageId)
    {
        var message = Fixture("sns-notification");
        message["MessageId"] = messageId;
        var ses = JsonNode.Parse(message["Message"]!.GetValue<string>())!.AsObject();
        ses["mail"]!["messageId"] = messageId;
        ses["mail"]!["headers"]!.AsArray().Add(new JsonObject { ["name"] = "X-Tenant-Id", ["value"] = _api.TenantId });
        message["Message"] = ses.ToJsonString();
        return message;
    }

    private async Task<HttpResponseMessage> PostAsync(JsonObject message)
    {
        // As SNS posts: no tenant header, no token, text/plain.
        using var client = _api.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://logic-mailbox.test") });
        return await client.PostAsync(ReceivePath, new StringContent(message.ToJsonString(), Encoding.UTF8, "text/plain"));
    }

    private async Task<List<MailBoxEntity>> RowsAsync(string messageId) =>
        await _api.RootDatabase.GetCollection<MailBoxEntity>("MailBoxEntitys")
            .Find(Builders<MailBoxEntity>.Filter.Eq(m => m.MessageId, messageId)).ToListAsync();

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public async Task A_validly_signed_notification_is_processed(string version)
    {
        var messageId = "ses-ok-" + Guid.NewGuid().ToString("N");

        using var response = await PostAsync(Signed(Notification(messageId), version));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = await RowsAsync(messageId);
        rows.Should().ContainSingle("one outgoing status row per recipient");
        rows[0].IsInbound.Should().BeFalse();
        rows[0].Status.Should().Be(MailStatus.Delivered);
        rows[0].To.Should().Be("recipient@example.test");
        RecordingHandler.Instance.Requests.Should().OnlyContain(u => u == new Uri(CertUrl), "at most the signing certificate is fetched");
    }

    [Fact]
    public async Task A_tampered_notification_answers_400_and_makes_no_outbound_call_and_writes_nothing()
    {
        await WarmAsync();
        var messageId = "ses-tampered-" + Guid.NewGuid().ToString("N");
        var message = Signed(Notification(messageId));
        // Changed after signing: the recipient of the SES event.
        message["Message"] = message["Message"]!.GetValue<string>().Replace("recipient@example.test", "attacker@example.test", StringComparison.Ordinal);

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await RowsAsync(messageId)).Should().BeEmpty();
        RecordingHandler.Instance.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_tampered_subscription_confirmation_answers_400_and_its_SubscribeURL_is_not_fetched()
    {
        await WarmAsync();
        var message = Signed(Fixture("sns-subscription-confirmation"));
        message["Token"] = "another-token";

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        RecordingHandler.Instance.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_message_whose_certificate_is_not_on_an_sns_host_answers_400_and_makes_no_outbound_call()
    {
        var messageId = "ses-cert-" + Guid.NewGuid().ToString("N");
        var message = Signed(Notification(messageId));
        message["SigningCertURL"] = "https://attacker.example.test/SimpleNotificationService.pem";

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        RecordingHandler.Instance.Requests.Should().BeEmpty();
        (await RowsAsync(messageId)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_unsigned_subscription_confirmation_answers_400_and_its_SubscribeURL_is_not_fetched()
    {
        await WarmAsync();
        var message = Fixture("sns-subscription-confirmation");

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        RecordingHandler.Instance.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_validly_signed_subscription_confirmation_fetches_its_amazonaws_SubscribeURL()
    {
        await WarmAsync();
        var message = Signed(Fixture("sns-subscription-confirmation"));

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        RecordingHandler.Instance.Requests.Should().Equal(new Uri(message["SubscribeURL"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://sns.eu-west-1.amazonaws.com.attacker.test/confirm")]
    [InlineData("http://sns.eu-west-1.amazonaws.com/?Action=ConfirmSubscription")]
    [InlineData("https://internal-service.svc.cluster.local/admin")]
    public async Task A_signed_subscription_confirmation_whose_SubscribeURL_is_not_under_amazonaws_com_is_refused(string subscribeUrl)
    {
        var message = Fixture("sns-subscription-confirmation");
        message["SubscribeURL"] = subscribeUrl;
        // Correctly signed over the bad URL: the signature alone must not make the URL acceptable.
        message = Signed(message);

        using var response = await PostAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        RecordingHandler.Instance.Requests.Should().NotContain(u => u.AbsoluteUri.StartsWith(subscribeUrl, StringComparison.Ordinal));
        RecordingHandler.Instance.Requests.Should().BeEmpty("the URL is refused before the certificate is even fetched");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"Type\":\"Unknown\"}")]
    public async Task What_the_old_receiver_answered_200_for_without_doing_anything_still_answers_200(string body)
    {
        using var client = _api.CreateClient();
        using var response = await client.PostAsync(ReceivePath, new StringContent(body, Encoding.UTF8, "text/plain"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        RecordingHandler.Instance.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://sns.us-east-1.amazonaws.com/SimpleNotificationService-abc.pem", true)]
    [InlineData("https://sns.cn-north-1.amazonaws.com.cn/SimpleNotificationService-abc.pem", true)]
    [InlineData("http://sns.us-east-1.amazonaws.com/SimpleNotificationService-abc.pem", false)]
    [InlineData("https://sns.us-east-1.amazonaws.com:8443/SimpleNotificationService-abc.pem", false)]
    [InlineData("https://sns.us-east-1.amazonaws.com/SimpleNotificationService-abc.txt", false)]
    [InlineData("https://evil.amazonaws.com/SimpleNotificationService-abc.pem", false)]
    [InlineData("https://sns.us-east-1.amazonaws.com.evil.test/x.pem", false)]
    [InlineData("https://user@sns.us-east-1.amazonaws.com/x.pem", false)]
    public void The_signing_certificate_must_be_an_https_pem_on_sns_region_amazonaws_com(string url, bool accepted) =>
        SnsMessageValidator.IsSigningCertUrl(url, out _).Should().Be(accepted);

    [Theory]
    [InlineData("https://sns.us-east-1.amazonaws.com/?Action=ConfirmSubscription&Token=t", true)]
    [InlineData("https://amazonaws.com.evil.test/", false)]
    [InlineData("https://evilamazonaws.com/", false)]
    [InlineData("http://sns.us-east-1.amazonaws.com/", false)]
    [InlineData("not a url", false)]
    public void The_SubscribeURL_must_be_https_under_amazonaws_com(string url, bool accepted) =>
        SnsMessageValidator.IsSubscribeUrl(url).Should().Be(accepted);

    [Fact]
    public void The_canonical_string_is_the_one_SNS_signs()
    {
        var notification = new SnsEnvelope
        {
            Type = "Notification", MessageId = "m", TopicArn = "arn", Message = "body", Timestamp = "2026-11-17T00:00:00.000Z",
        };
        SnsMessageValidator.CanonicalString(notification).Should()
            .Be("Message\nbody\nMessageId\nm\nTimestamp\n2026-11-17T00:00:00.000Z\nTopicArn\narn\nType\nNotification\n");

        notification.Subject = "s";
        SnsMessageValidator.CanonicalString(notification).Should()
            .Be("Message\nbody\nMessageId\nm\nSubject\ns\nTimestamp\n2026-11-17T00:00:00.000Z\nTopicArn\narn\nType\nNotification\n");

        var confirmation = new SnsEnvelope
        {
            Type = "SubscriptionConfirmation", MessageId = "m", Token = "t", TopicArn = "arn", Message = "body",
            SubscribeURL = "https://sns.x.amazonaws.com/", Timestamp = "ts",
        };
        SnsMessageValidator.CanonicalString(confirmation).Should()
            .Be("Message\nbody\nMessageId\nm\nSubscribeURL\nhttps://sns.x.amazonaws.com/\nTimestamp\nts\nToken\nt\nTopicArn\narn\nType\nSubscriptionConfirmation\n");
    }

    // ---- story #373 Phase 2: the SES row joins its mail (X-Blocks-Mail-Id) and keeps its event's own time ----

    private const string AcceptedAt = "2026-11-16T10:00:00.000Z";

    /// <summary>
    /// A signed notification of <paramref name="eventType"/> whose <c>mail.headers</c> carry <paramref name="mailIdHeader"/>
    /// (when not null) and whose event object is <paramref name="eventBody"/> (as SES sends it, under the event's name).
    /// </summary>
    private JsonObject SesEvent(string messageId, string eventType, JsonObject? eventBody, string? mailIdHeader)
    {
        var message = Notification(messageId);
        var ses = JsonNode.Parse(message["Message"]!.GetValue<string>())!.AsObject();
        ses["eventType"] = eventType;
        ses.Remove("delivery");
        if (eventBody is not null)
        {
            ses[eventType.ToLowerInvariant()] = eventBody;
        }

        if (mailIdHeader is not null)
        {
            ses["mail"]!["headers"]!.AsArray().Add(new JsonObject { ["name"] = "x-blocks-mail-id", ["value"] = mailIdHeader });
        }

        message["Message"] = ses.ToJsonString();
        return Signed(message);
    }

    private async Task<MailBoxEntity> RecordedAsync(JsonObject message, string messageId)
    {
        using var response = await PostAsync(message);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await RowsAsync(messageId)).Should().ContainSingle().Subject;
    }

    [Fact]
    public async Task The_mail_id_header_is_stored_in_the_rows_MailId()
    {
        // H7 (case-insensitive header name, as X-Tenant-Id).
        var messageId = "ses-mailid-" + Guid.NewGuid().ToString("N");
        var mailId = Guid.NewGuid().ToString();

        var row = await RecordedAsync(SesEvent(messageId, "Delivery", new JsonObject { ["timestamp"] = "2026-11-16T10:00:03.000Z" }, mailId), messageId);

        row.MailId.Should().Be(mailId);
        row.MessageId.Should().Be(messageId);
        row.ItemId.Should().NotBe(mailId, "an SES row keeps its own id, so it is never taken for the attempt row");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("{\"$ne\":null}")]
    public async Task A_missing_or_non_GUID_mail_id_header_leaves_MailId_null(string? header)
    {
        // C6, A5: the row groups by its SES message id, as before.
        var messageId = "ses-nomailid-" + Guid.NewGuid().ToString("N");

        var row = await RecordedAsync(SesEvent(messageId, "Delivery", new JsonObject { ["timestamp"] = "2026-11-16T10:00:03.000Z" }, header), messageId);

        row.MailId.Should().BeNull();
    }

    public static TheoryData<string, string?, string> EventDates() => new()
    {
        // event type, the event's own timestamp (null: none in the payload), the stored Date
        { "Delivery", "2026-11-16T10:00:03.000Z", "2026-11-16T10:00:03.000Z" },
        { "Bounce", "2026-11-16T10:00:04.000Z", "2026-11-16T10:00:04.000Z" },
        { "Complaint", "2026-11-16T10:05:00.000Z", "2026-11-16T10:05:00.000Z" },
        { "Delivery", null, AcceptedAt },
        { "Bounce", null, AcceptedAt },
        { "Complaint", null, AcceptedAt },
        { "Delivery", "0001-01-01T00:00:00", AcceptedAt },
        { "Send", null, AcceptedAt },
        { "Reject", null, AcceptedAt },
    };

    [Theory]
    [MemberData(nameof(EventDates))]
    public async Task The_row_date_is_the_events_own_timestamp_or_the_accept_time(string eventType, string? ownTimestamp, string expected)
    {
        // H7, review point 1: Delivery, Bounce and Complaint rows order by when they happened.
        var messageId = "ses-date-" + Guid.NewGuid().ToString("N");
        var body = new JsonObject();
        if (ownTimestamp is not null)
        {
            body["timestamp"] = ownTimestamp;
        }

        if (eventType == "Bounce")
        {
            body["bounceType"] = "Permanent";
            body["bouncedRecipients"] = new JsonArray(new JsonObject { ["emailAddress"] = "recipient@example.test", ["diagnosticCode"] = "550 5.1.1 unknown" });
        }

        var row = await RecordedAsync(SesEvent(messageId, eventType, body, null), messageId);

        row.Date.Should().Be(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
    }
}
