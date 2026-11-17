using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Notification.Services;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Logic's two notification configuration reads, routed as <c>/api/Notification/{action}</c>. Answered by os's
    /// <c>Configuration.DomainService</c> through <see cref="ILogicNotificationReader"/>, which keeps logic's scope
    /// (impersonated reads go to <c>BlocksRootDb</c>) and its response shapes (Task 19, <c>DedupeParityTests</c>).
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class NotificationController
    {
        private readonly ILogicNotificationReader _reader;

        public NotificationController(ILogicNotificationReader reader)
        {
            _reader = reader;
        }

        /// <summary><c>GET</c> — the notification configurations, paged.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::notification::gets")]
        public Task<GetNotificationConfigurationsResponse> Gets([FromQuery] GetNotificationConfigurationsRequest request)
            => _reader.GetsAsync(request);

        /// <summary><c>GET</c> — one notification configuration by item id; <c>null</c> when there is none.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::notification::gets")]
        public Task<NotificationConfiguration?> Get([FromQuery] GetNotificationConfigurationRequest request)
            => _reader.GetAsync(request.ItemId);
    }
}
