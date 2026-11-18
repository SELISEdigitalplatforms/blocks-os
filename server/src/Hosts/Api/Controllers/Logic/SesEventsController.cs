using Mail.DomainService.Ses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Amazon SNS posts SES mail events here (old MailBoxSyncService <c>POST /SesEvents/Receive</c>). Anonymous and
    /// outside <c>/api</c> (design §7.1): SNS sends no tenant, so Genesis's tenant validation must not see it. No
    /// controller route: the action route is absolute and not under <c>~/api/</c>, so the area convention leaves it.
    /// A post that is not genuine SNS (signature, certificate or subscribe URL refused) answers 400 and makes no
    /// outbound call; one whose signing certificate could not be fetched answers 503 (SNS retries); everything else
    /// answers 200 as before.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    public class SesEventsController : ControllerBase
    {
        /// <summary>SNS messages are at most 256 KB; the envelope adds a little. Larger bodies are refused unread.</summary>
        public const int MaxBodyBytes = 1024 * 1024;

        private readonly ISnsEventProcessor _snsEventProcessor;

        public SesEventsController(ISnsEventProcessor snsEventProcessor)
        {
            _snsEventProcessor = snsEventProcessor;
        }

        [HttpPost("~/logic/SesEvents/Receive")]
        [RequestSizeLimit(MaxBodyBytes)]
        public async Task<IActionResult> Receive()
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync(HttpContext.RequestAborted);
            var result = await _snsEventProcessor.ProcessAsync(body, HttpContext.RequestAborted);
            return result switch
            {
                SnsProcessResult.Rejected => BadRequest(),
                // The signing certificate could not be fetched: not a refusal, so SNS must retry.
                SnsProcessResult.Unavailable => StatusCode(StatusCodes.Status503ServiceUnavailable),
                _ => Ok(),
            };
        }
    }
}
