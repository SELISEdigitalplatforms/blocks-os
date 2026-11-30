using Localization.DomainService.Repositories;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Microsoft.Extensions.Logging;

namespace Localization.DomainService.Services.HelperService
{
    public class WebHookService : IWebHookService
    {
        private readonly IBlocksWebhookRepository _blocksWebhookRepository;
        private readonly IHttpHelperServices _httpHelperServices;
        private readonly ILogger<WebHookService> _logger;
        private readonly TimeProvider _timeProvider;

        private static readonly Action<ILogger, int, string, string, Exception?> _logDeliveryFailed = LoggerMessage.Define<int, string, string>(
            LogLevel.Warning, default, "Webhook delivery failed after {AttemptCount} attempts. Host: {WebhookHost}, PayloadType: {PayloadType}");

        internal const int MaxAttempts = 3;
        internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
        // The wait before the second and the third attempt.
        internal static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

        public WebHookService(IBlocksWebhookRepository blocksWebhookRepository, IHttpHelperServices httpHelperServices, ILogger<WebHookService> logger,
            TimeProvider? timeProvider = null)
        {
            _blocksWebhookRepository = blocksWebhookRepository;
            _httpHelperServices = httpHelperServices;
            _logger = logger;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <summary>
        /// Delivers the payload to the tenant webhook in at most <see cref="MaxAttempts"/> attempts of at most
        /// <see cref="AttemptTimeout"/> each, waiting 2 s and then 4 s between them (worst case 36 s). A false,
        /// a throw or a timeout counts as a failed attempt. A timed-out request is abandoned, not cancelled, so
        /// the receiver can still see it. Returns true when no webhook is configured or it is disabled.
        /// </summary>
        public async Task<bool> CallWebhook(object payload)
        {
            var webhook = await _blocksWebhookRepository.GetAsync();
            if (webhook == null || webhook.IsDisabled) return true;

            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                if (attempt > 1)
                {
                    await Task.Delay(RetryDelays[attempt - 2], _timeProvider).ConfigureAwait(false);
                }

                if (await TryDeliverAsync(payload, webhook).ConfigureAwait(false))
                {
                    return true;
                }
            }

            // Only the host: the URL can carry a token in its path or query, and the secret and headers never belong in a log.
            _logDeliveryFailed(_logger, MaxAttempts, GetHost(webhook.Url), DescribePayload(payload), null);
            return false;
        }

        private async Task<bool> TryDeliverAsync(object payload, BlocksWebhook webhook)
        {
            try
            {
                return await _httpHelperServices.MakeHttpRequestForWebhook(payload, webhook).WaitAsync(AttemptTimeout, _timeProvider).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // C6: a throw (or the timeout) counts as a failed attempt.
            catch (Exception)
#pragma warning restore CA1031
            {
                return false;
            }
        }

        private static string GetHost(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "(invalid url)";

        // Anonymous payloads have generated type names; their property names say what was sent.
        private static string DescribePayload(object payload)
        {
            var type = payload?.GetType();
            if (type == null) return "null";
            return type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)
                ? "{" + string.Join(", ", type.GetProperties().Select(p => p.Name)) + "}"
                : type.Name;
        }

        public async Task<ApiResponse> SaveWebhookAsync(BlocksWebhook webhook)
        {
            try
            {
                await _blocksWebhookRepository.SaveAsync(webhook);
            }
            catch (Exception ex)
            {
                _logger.LogError("Error while saving BlocksWebhook {ErrorMessage} : {StackTrace}", ex.Message, ex.StackTrace);
                return new ApiResponse(ex.Message);
            }

            return new ApiResponse();
        }

        public async Task<BlocksWebhook?> GetWebhookAsync()
        {
            return await _blocksWebhookRepository.GetAsync();
        }
    }
}