using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Mail.DomainService.Ses
{
    /// <summary>
    /// The old MailBoxSyncService's SNS handling, with the signature check in front (design §7.1): a message that is not
    /// genuine SNS is rejected before anything is fetched or written. A genuine <c>SubscriptionConfirmation</c> is
    /// confirmed by fetching its <c>SubscribeURL</c>; a genuine <c>Notification</c> carries an SES event whose outgoing
    /// mail status is recorded for the tenant named by the mail's <c>X-Tenant-Id</c> header.
    /// </summary>
    public class SnsEventProcessor(
        IHttpClientFactory httpClientFactory,
        ISnsMessageValidator validator,
        ISesOutgoingMailRecorder recorder,
        ILogger<SnsEventProcessor> logger) : ISnsEventProcessor
    {
        /// <summary>The named client that confirms subscriptions (only ever to a validated amazonaws.com URL).</summary>
        public const string HttpClientName = "sns-subscription-confirmation";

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
