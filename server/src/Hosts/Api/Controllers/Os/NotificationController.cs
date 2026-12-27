using Blocks.Genesis;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Shared.Services;
using Microsoft.AspNetCore.Mvc;
using Blocks.Genesis.Entities.Os;

namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]
    public class NotificationController : ControllerBase
    {
        // The environment grants whose pages show notification configurations: Notifications, Workflows and Functions.
        private static readonly string[] ConfigurationReaders = ["notification::view", "workflows::view", "functions::view"];

        private readonly IConfigurationService _configurationService;

        public NotificationController(IConfigurationService configurationService)
        {
            _configurationService = configurationService;
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::notification::save")]
        public async Task<BaseResponse> Save([FromBody] SaveNotificationConfigurationRequest request)
        {
            return await _configurationService.SaveNotificationConfigurationAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::notification::gets")]
        [RootConsoleApi]
        public async Task<GetNotificationConfigurationsResponse> Gets([FromQuery] GetNotificationConfigurationsRequest request)
        {
            var response = await _configurationService.GetNotificationConfigurationsAsync(request);
            if (!SeesOnlyNotifyMethods()) return response;

            return new GetNotificationConfigurationsResponse
            {
                IsSuccess = response.IsSuccess,
                Errors = response.Errors,
                TotalCount = response.TotalCount,
                Configurations = response.Configurations?.ConvertAll(c => new NotificationConfiguration { NotifyMethod = c.NotifyMethod })!,
            };
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::notification::gets")]
        public async Task<NotificationConfigurationDetail?> Get([FromQuery] GetNotificationConfigurationRequest request)
        {
            return await _configurationService.GetNotificationConfigurationAsync(request);
        }

        [HttpDelete]
        [ProtectedEndPoint("blocks-os::notification::delete")]
        public async Task<BaseResponse> Delete([FromQuery] DeleteNotificationConfigurationRequest request)
        {
            return await _configurationService.DeleteNotificationConfigurationAsync(request);
        }

        /// <summary>
        /// The bell of every console page calls <c>Gets</c> to learn which hub methods to listen to. An environment member
        /// without a page that shows the configurations gets the same list with only that field filled. The owner, full
        /// access, a request the member access check does not look at and the <c>Audit</c> mode get the whole answer.
        /// </summary>
        private bool SeesOnlyNotifyMethods()
        {
            var access = HttpContext?.GetMemberAccess();
            if (access is null || ConfigurationReaders.Any(access.Has)) return false;

            // A member access is only on the request while the check runs, so without settings it is enforced.
            var mode = HttpContext!.RequestServices?.GetService<MemberAccessSettings>()?.Mode ?? MemberAccessMode.Enforce;
            return mode == MemberAccessMode.Enforce;
        }
    }
}
