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
}
