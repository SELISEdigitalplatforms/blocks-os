namespace Localization.DomainService.Shared.Entities
{
    using Blocks.Genesis;
    using MongoDB.Bson.Serialization.Attributes;

    /// <summary>
    /// The tenant's Localization webhook as stored in <c>BlocksWebhooks</c>. Never bound from a request body or
    /// returned from a controller: the API uses <see cref="DTOs.SaveWebhookRequest"/> and
    /// <see cref="DTOs.WebhookConfigResponse"/>, so the secret stays write-only.
    /// </summary>
    [BsonIgnoreExtraElements]
    public class BlocksWebhook 
    {
        [BsonId]
        public string ItemId { get; set; } = Guid.NewGuid().ToString();
        public DateTime CreateDate { get; set; } = DateTime.UtcNow;
        public DateTime LastUpdateDate { get; set; } = DateTime.UtcNow;
        public required string Url { get; set; }
        public required string ContentType { get; set; }
        public required BlocksWebhookSecret BlocksWebhookSecret { get; set; }
        public bool IsDisabled { get; set; }
    }

    public class BlocksWebhookSecret
    {
        public required string Secret { get; set; }
        public required string HeaderKey { get; set; }
    }
}
