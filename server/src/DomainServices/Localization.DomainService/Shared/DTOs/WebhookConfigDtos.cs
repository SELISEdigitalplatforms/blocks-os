using System.Diagnostics.CodeAnalysis;
using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Shared.DTOs
{
    /// <summary>
    /// The webhook config as the API returns it. The stored secret never leaves the server:
    /// <see cref="WebhookSecretView.Secret"/> is the fixed <see cref="Mask"/> when a secret is stored, otherwise empty.
    /// </summary>
    public sealed class WebhookConfigResponse
    {
        /// <summary>
        /// Shown in place of a stored secret. Sent back on save (the console posts its form value), it means
        /// "keep the stored secret", so this literal cannot itself be stored as a secret.
        /// </summary>
        public const string Mask = "********";

        public required string ItemId { get; init; }
        public DateTime CreateDate { get; init; }
        public DateTime LastUpdateDate { get; init; }
        [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "JSON contract shared with the stored entity and the console; validated on save.")]
        public required string Url { get; init; }
        public required string ContentType { get; init; }
        public required WebhookSecretView BlocksWebhookSecret { get; init; }
        public bool HasSecret { get; init; }
        public bool IsDisabled { get; init; }

        public static WebhookConfigResponse From(BlocksWebhook webhook)
        {
            ArgumentNullException.ThrowIfNull(webhook);
            var hasSecret = !string.IsNullOrEmpty(webhook.BlocksWebhookSecret?.Secret);
            return new WebhookConfigResponse
            {
                ItemId = webhook.ItemId,
                CreateDate = webhook.CreateDate,
                LastUpdateDate = webhook.LastUpdateDate,
                Url = webhook.Url,
                ContentType = webhook.ContentType,
                BlocksWebhookSecret = new WebhookSecretView
                {
                    HeaderKey = webhook.BlocksWebhookSecret?.HeaderKey ?? string.Empty,
                    Secret = hasSecret ? Mask : string.Empty,
                },
                HasSecret = hasSecret,
                IsDisabled = webhook.IsDisabled,
            };
        }
    }

    /// <summary>The secret part of <see cref="WebhookConfigResponse"/>: the header name and the mask, never the value.</summary>
    public sealed class WebhookSecretView
    {
        public required string HeaderKey { get; init; }
        public required string Secret { get; init; }
    }

    /// <summary>
    /// The body of <c>Config/SaveWebHook</c>: the same JSON as the stored webhook, with every field optional so the
    /// service can validate it and resolve "keep the stored secret". <see cref="ItemId"/> is accepted and ignored:
    /// a save always targets the tenant's effective row. Dates are not accepted at all.
    /// </summary>
    public sealed class SaveWebhookRequest
    {
        public string? ItemId { get; set; }
        [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "JSON contract shared with the stored entity and the console; validated on save.")]
        public string? Url { get; set; }
        public string? ContentType { get; set; }
        public SaveWebhookSecret? BlocksWebhookSecret { get; set; }
        public bool IsDisabled { get; set; }
    }

    public sealed class SaveWebhookSecret
    {
        public string? HeaderKey { get; set; }

        /// <summary>A new secret; <c>null</c>, empty, whitespace or the mask keeps the stored one.</summary>
        public string? Secret { get; set; }
    }
}
