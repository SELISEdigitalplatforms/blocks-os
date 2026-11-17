using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Mail.DomainService.Ses
{
    /// <summary>
    /// The old MailBoxSyncService's SNS handling, with the signature check in front (design §7.1): a message that is not
    /// genuine SNS is rejected before anything is fetched or written. A genuine <c>SubscriptionConfirmation</c> is
    /// confirmed by fetching its <c>SubscribeURL</c>; a genuine <c>Notification</c> carries an SES event whose outgoing
    /// mail status is recorded for the tenant named by the mail's <c>X-Tenant-Id</c> header.
    /// <para>
    /// The signature proves only that AWS SNS sent the message; any AWS account can subscribe this receiver to its own
    /// topic. <c>Ses:AllowedTopicArns</c> (a list, or one value with ARNs separated by commas) limits the topics: a
    /// message from any other topic is rejected before its certificate is fetched, a subscription confirmed or anything
    /// recorded. Empty or unset: every topic, as the old receiver.
    /// </para>
    /// </summary>
    public class SnsEventProcessor(
        IHttpClientFactory httpClientFactory,
        ISnsMessageValidator validator,
        ISesOutgoingMailRecorder recorder,
        ILogger<SnsEventProcessor> logger,
        IConfiguration? configuration = null) : ISnsEventProcessor
    {
        /// <summary>The named client that confirms subscriptions (only ever to a validated amazonaws.com URL).</summary>
        public const string HttpClientName = "sns-subscription-confirmation";

        /// <summary>The configuration key of the topic allow-list.</summary>
        public const string AllowedTopicArnsKey = "Ses:AllowedTopicArns";

        private readonly HashSet<string> _allowedTopicArns = AllowedTopicArns(configuration);

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public async Task<SnsProcessResult> ProcessAsync(string body, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                logger.LogWarning("SNS received empty body");
                return SnsProcessResult.Ignored;
            }

            var snsMessage = Deserialize<SnsEnvelope>(body);
            if (snsMessage?.Type is null)
            {
                return SnsProcessResult.Ignored;
            }

            try
            {
                return await ProcessEnvelopeAsync(snsMessage, cancellationToken).ConfigureAwait(false);
            }
            catch (SnsCertificateUnavailableException ex)
            {
                // Could not check, not refused: 503 so SNS retries. Nothing has been written.
                logger.LogWarning(ex, "SNS message could not be checked: the signing certificate is unavailable");
                return SnsProcessResult.Unavailable;
            }
        }

        private async Task<SnsProcessResult> ProcessEnvelopeAsync(SnsEnvelope snsMessage, CancellationToken cancellationToken)
        {
            if (snsMessage.Type is SnsMessageTypes.SubscriptionConfirmation or SnsMessageTypes.Notification
                && _allowedTopicArns.Count > 0
                && (snsMessage.TopicArn is null || !_allowedTopicArns.Contains(snsMessage.TopicArn)))
            {
                logger.LogWarning("SNS {Type} from topic {TopicArn} refused: not in {Key}", snsMessage.Type, snsMessage.TopicArn, AllowedTopicArnsKey);
                return SnsProcessResult.Rejected;
            }

            switch (snsMessage.Type)
            {
                case SnsMessageTypes.SubscriptionConfirmation:
                    if (!await validator.ValidateAsync(snsMessage, cancellationToken).ConfigureAwait(false))
                    {
                        return SnsProcessResult.Rejected;
                    }

                    await ConfirmSubscriptionAsync(snsMessage, cancellationToken).ConfigureAwait(false);
                    return SnsProcessResult.Processed;

                case SnsMessageTypes.Notification:
                    if (!await validator.ValidateAsync(snsMessage, cancellationToken).ConfigureAwait(false))
                    {
                        return SnsProcessResult.Rejected;
                    }

                    return await ProcessNotificationAsync(snsMessage).ConfigureAwait(false);

                default:
                    // As before: logged and answered 200; nothing is fetched or written for it.
                    logger.LogWarning("Unknown SNS message type: {Type}", snsMessage.Type);
                    return SnsProcessResult.Ignored;
            }
        }

        private async Task ConfirmSubscriptionAsync(SnsEnvelope message, CancellationToken cancellationToken)
        {
            // The validator accepted the URL (https, *.amazonaws.com); its query carries the confirmation token.
            logger.LogInformation("Confirming SNS subscription for topic {TopicArn}", message.TopicArn);

            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(new Uri(message.SubscribeURL!), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("SNS subscription confirmation answered {StatusCode}", (int)response.StatusCode);
            }
        }

        private async Task<SnsProcessResult> ProcessNotificationAsync(SnsEnvelope message)
        {
            if (string.IsNullOrWhiteSpace(message.Message))
            {
                logger.LogWarning("SNS Notification message is empty");
                return SnsProcessResult.Ignored;
            }

            var sesEvent = Deserialize<SesEventNotification>(message.Message);
            if (sesEvent is null)
            {
                return SnsProcessResult.Ignored;
            }

            var tenantId = ExtractTenantId(sesEvent);
            if (tenantId is null)
            {
                return SnsProcessResult.Ignored;
            }

            await recorder.RecordAsync(sesEvent, tenantId).ConfigureAwait(false);
            return SnsProcessResult.Processed;
        }

        /// <summary>The allowed topic ARNs: the section's list items, or one value split at commas; empty allows all.</summary>
        private static HashSet<string> AllowedTopicArns(IConfiguration? configuration)
        {
            var section = configuration?.GetSection(AllowedTopicArnsKey);
            var values = section is null ? []
                : section.GetChildren().Select(c => c.Value).Append(section.Value)
                    .SelectMany(v => (v ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return new HashSet<string>(values, StringComparer.Ordinal);
        }

        private static string? ExtractTenantId(SesEventNotification sesEvent)
        {
            return sesEvent.Mail?.Headers?.FirstOrDefault(h => h.Name?.Equals("X-Tenant-Id", StringComparison.OrdinalIgnoreCase) == true)?.Value;
        }

        private static T? Deserialize<T>(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (JsonException)
            {
                return default;
            }
        }
    }
}
