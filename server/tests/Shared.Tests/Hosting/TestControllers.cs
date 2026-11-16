using Microsoft.AspNetCore.Mvc;

// Controllers in the namespaces the merged Api uses, so AreaRouteConvention reads their area.
namespace Api.Controllers.Data
{
    [ApiController]
    [Route("[controller]/[action]")]
    public class FilesController : ControllerBase
    {
        [HttpGet]
        public string Get() => "files";
    }

    [ApiController]
    [Route("api/[controller]/[action]")]
    public class LegacyController : ControllerBase
    {
        [HttpGet]
        public string Get() => "legacy";
    }
}

namespace Api.Controllers.Logic
{
    [ApiController]
    public class FnController : ControllerBase
    {
        [HttpGet("~/api/fn/{id}")]
        public string Invoke(string id) => id;
    }

    [ApiController]
    public class SesEventsController : ControllerBase
    {
        [HttpPost("~/logic/SesEvents/Receive")]
        public string Receive() => "ses";
    }
}
