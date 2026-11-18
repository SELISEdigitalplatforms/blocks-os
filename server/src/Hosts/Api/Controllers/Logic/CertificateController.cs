using Blocks.Genesis;
using Api.Composition.Logic;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Certificate storage for the tenant, routed as <c>/api/Certificate/{action}</c>.</summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class CertificateController : ControllerBase
    {
        private readonly ILogicCertificateUpload _certificateUpload;

        /// <summary>Takes logic's certificate upload (over the storage service).</summary>
        public CertificateController(ILogicCertificateUpload certificateUpload)
        {
            _certificateUpload = certificateUpload;
        }

        /// <summary>
        /// Stores a public certificate for the calling tenant and returns the URL to read it back.
        /// </summary>
        /// <remarks>
        /// The file arrives as multipart form data while the flag arrives on the query string, so
        /// both are bound explicitly - a single complex parameter would be inferred as
        /// <c>[FromBody]</c> and reject the upload. Callers also send a <c>TenantId</c> query
        /// parameter; it is ignored, because the tenant comes from the request context.
        /// </remarks>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-token-validation-params")]
        // The global multipart limit was raised to 50 MiB for webhooks; certificates keep their former 15 MB.
        [RequestFormLimits(MultipartBodyLengthLimit = 15 * 1024 * 1024)]
        public Task<LogicUploadCertificateResponse> UploadCertificate(
            IFormFile? certificate,
            [FromQuery] bool isThirdParty)
        {
            return _certificateUpload.UploadAsync(certificate, isThirdParty);
        }
    }
}
