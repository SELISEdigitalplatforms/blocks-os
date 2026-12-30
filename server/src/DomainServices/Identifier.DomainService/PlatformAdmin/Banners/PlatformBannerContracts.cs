using System.Text.Json.Serialization;
using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.PlatformAdmin.Banners
{
    /// <summary>A banner's type; stored and sent as its name.</summary>
    public enum PlatformBannerType
    {
        Info,
        Warning,
        Critical,
        Success,
    }

    /// <summary>
    /// Computed at request time from the server's UTC now, never stored: Off if not enabled, else Ended once its end has
    /// passed, else Scheduled until its start, else Live.
    /// </summary>
    public enum PlatformBannerStatus
    {
        Live,
        Scheduled,
        Ended,
        Off,
    }

    /// <summary>How a banner request ended; the controllers map it to 200, 400, 404 or 409.</summary>
    public enum PlatformBannerOutcome
    {
        Ok,
        Invalid,
        NotFound,
        Conflict,
    }

    /// <summary>
    /// The apps a banner can target: the genesis-react <c>ServiceName</c> each app passes to <c>BlocksAppLayout</c>, plus
    /// blocks-os. The console holds the same list (<c>platform-banner-apps.ts</c>); adding an app is a change on both sides.
    /// </summary>
    public static class PlatformBannerApps
    {
        public static readonly IReadOnlyList<string> All =
        [
            "blocks-os", "blocks-iam", "blocks-agents", "blocks-release", "blocks-utilities", "blocks-studio",
        ];

        /// <summary>Exact, case-sensitive match with one of <see cref="All"/>.</summary>
        public static bool IsKnown(string? app) => app is not null && All.Contains(app, StringComparer.Ordinal);
    }

    /// <summary>The stored limits. Lengths are UTF-16 string lengths, as the console counts them.</summary>
    public static class PlatformBannerLimits
    {
        /// <summary>Checked before each insert: a guard, not a strict limit under two creates at the same instant.</summary>
        public const int MaxBanners = 100;
        public const int MaxNameLength = 80;
        public const int MaxMessageLength = 280;
        public const int MaxLinkTextLength = 24;
        public const int MaxTitleLength = 100;
        public const int MaxContentLength = 5000;
        public const int MinReopenAfterHours = 1;

        /// <summary>30 days.</summary>
        public const int MaxReopenAfterHours = 720;

        /// <summary>Live banners one app gets at once, top of the list first.</summary>
        public const int MaxActivePerApp = 3;
    }

    /// <summary>One banner in the root database's <c>PlatformBanners</c> collection. Platform-wide, never per tenant.</summary>
    [BsonIgnoreExtraElements]
    public sealed class PlatformBanner
    {
        /// <summary>A GUID the server assigns on create.</summary>
        [BsonId]
        public string Id { get; set; } = string.Empty;

        /// <summary>Only platform admins see it.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>One line of plain text.</summary>
        public string Message { get; set; } = string.Empty;

        [BsonRepresentation(BsonType.String)]
        public PlatformBannerType Type { get; set; }

        public bool IsClosable { get; set; }

        /// <summary>
        /// Hours after a user closes it that the banner shows again in that browser. Null: it stays closed until the
        /// version changes. Always null when it is not closable.
        /// </summary>
        public int? ReopenAfterHours { get; set; }

        /// <summary>Every app, including apps added later; <see cref="Apps"/> is then empty.</summary>
        public bool AllApps { get; set; }

        public List<string> Apps { get; set; } = [];

        /// <summary>UTC; null: as soon as it is on.</summary>
        public DateTime? StartsAt { get; set; }

        /// <summary>UTC; null: until it is turned off.</summary>
        public DateTime? EndsAt { get; set; }

        /// <summary>"Show to users".</summary>
        public bool IsEnabled { get; set; }

        /// <summary>Null: no details window and no link on the banner.</summary>
        public PlatformBannerDetails? Details { get; set; }

        /// <summary>0-based position, 0 at the top, kept 0..n-1 without gaps.</summary>
        public int Order { get; set; }

        /// <summary>1 on create, +1 on every save; a reorder leaves it. Users' clients reopen a closed banner when it changes.</summary>
        public int Version { get; set; }

        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime LastUpdatedDate { get; set; }
        public string LastUpdatedBy { get; set; } = string.Empty;

        public PlatformBannerStatus StatusAt(DateTime utcNow)
        {
            if (!IsEnabled)
            {
                return PlatformBannerStatus.Off;
            }

            if (EndsAt <= utcNow)
            {
                return PlatformBannerStatus.Ended;
            }

            return StartsAt > utcNow ? PlatformBannerStatus.Scheduled : PlatformBannerStatus.Live;
        }
    }

    [BsonIgnoreExtraElements]
    public sealed class PlatformBannerDetails
    {
        /// <summary>Empty: the client shows its default link text in the user's language.</summary>
        public string LinkText { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;

        /// <summary>Markdown, stored exactly as written.</summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>Opens by itself once per browser per version.</summary>
        public bool AutoOpen { get; set; }
    }

    /// <summary>Creates the banner when <see cref="Id"/> is empty, else updates it if <see cref="Version"/> is still the stored one.</summary>
    public sealed class SavePlatformBannerRequest
    {
        public string? Id { get; set; }
        public int? Version { get; set; }
        public string? Name { get; set; }
        public string? Message { get; set; }

        /// <summary>A <see cref="PlatformBannerType"/> name; a string so an unknown value is a field error, not a binding failure.</summary>
        public string? Type { get; set; }

        public bool IsClosable { get; set; }

        /// <summary>1 to 720, or null to keep a closed banner closed. Ignored when the banner is not closable.</summary>
        public int? ReopenAfterHours { get; set; }

        public bool AllApps { get; set; }
        public List<string>? Apps { get; set; }

        /// <summary>UTC. A value without a zone is taken as UTC; one with an offset is converted.</summary>
        public DateTime? StartsAt { get; set; }

        public DateTime? EndsAt { get; set; }
        public bool IsEnabled { get; set; }
        public PlatformBannerDetailsRequest? Details { get; set; }
    }

    public sealed class PlatformBannerDetailsRequest
    {
        public string? LinkText { get; set; }
        public string? Title { get; set; }
        public string? Content { get; set; }
        public bool AutoOpen { get; set; }
    }

    /// <summary>Every banner's id once, in the new order.</summary>
    public sealed class ReorderPlatformBannersRequest
    {
        public List<string>? Ids { get; set; }
    }

    /// <summary>
    /// The answer of Delete and Reorder, and the base of the other banner answers: its outcome decides the HTTP status
    /// and is not part of the body.
    /// </summary>
    public class PlatformBannerCommandResponse : BaseResponse
    {
        [JsonIgnore]
        public PlatformBannerOutcome Outcome { get; set; }
    }

    /// <summary>One row of the admin list: no details texts, which only <c>Get</c> returns.</summary>
    public sealed class PlatformBannerListItem
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public bool IsClosable { get; set; }
        public int? ReopenAfterHours { get; set; }
        public bool AllApps { get; set; }
        public IReadOnlyList<string> Apps { get; init; } = [];
        public DateTime? StartsAt { get; set; }
        public DateTime? EndsAt { get; set; }
        public bool IsEnabled { get; set; }
        public bool HasDetails { get; set; }
        public bool AutoOpen { get; set; }
        public int Order { get; set; }
        public int Version { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime LastUpdatedDate { get; set; }
    }

    public sealed class GetPlatformBannersResponse : BaseResponse
    {
        public long TotalCount { get; set; }
        public IReadOnlyList<PlatformBannerListItem> Banners { get; init; } = [];
    }

    /// <summary>Every stored field except who created and last changed it, plus the status.</summary>
    public sealed class PlatformBannerItem
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public bool IsClosable { get; set; }
        public int? ReopenAfterHours { get; set; }
        public bool AllApps { get; set; }
        public IReadOnlyList<string> Apps { get; init; } = [];
        public DateTime? StartsAt { get; set; }
        public DateTime? EndsAt { get; set; }
        public bool IsEnabled { get; set; }
        public PlatformBannerDetailsItem? Details { get; set; }
        public int Order { get; set; }
        public int Version { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime CreatedDate { get; set; }
        public DateTime LastUpdatedDate { get; set; }
    }

    public sealed class PlatformBannerDetailsItem
    {
        public string LinkText { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public bool AutoOpen { get; set; }
    }

    /// <summary>The answer of Get and Save.</summary>
    public sealed class PlatformBannerResponse : PlatformBannerCommandResponse
    {
        public PlatformBannerItem? Banner { get; set; }
    }

    /// <summary>A live banner as any signed-in caller gets it: no name, apps, dates, on/off, order or audit field.</summary>
    public sealed class ActivePlatformBanner
    {
        public string Id { get; set; } = string.Empty;
        public int Version { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public bool IsClosable { get; set; }

        /// <summary>Hours until a closed banner shows again in that browser; null: not until its version changes.</summary>
        public int? ReopenAfterHours { get; set; }

        /// <summary>Null when the banner has no details window.</summary>
        public PlatformBannerDetailsItem? Details { get; set; }
    }

    public sealed class GetActivePlatformBannersResponse : PlatformBannerCommandResponse
    {
        public IReadOnlyList<ActivePlatformBanner> Banners { get; init; } = [];
    }
}
