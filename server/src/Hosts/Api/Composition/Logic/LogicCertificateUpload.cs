using Blocks.Genesis;
using Storage.DomainService.Certificates;

namespace Api.Composition.Logic;

/// <summary>
/// The answer of logic's <c>Certificate/UploadCertificate</c>, the same JSON as before (<see cref="BaseResponse"/> plus
/// <c>downloadUrl</c>). Logic's certificate storage is internal to <c>Storage.DomainService</c> now (Task 18), so the
/// public controller reaches it through <see cref="ILogicCertificateUpload"/>.
/// </summary>
public sealed class LogicUploadCertificateResponse : BaseResponse
{
    /// <summary>Permanent, credential-free URL of the stored certificate.</summary>
    public string DownloadUrl { get; set; } = string.Empty;
}

/// <summary>Logic's certificate upload (the tenant's own certificate, or the third-party one).</summary>
public interface ILogicCertificateUpload
{
    Task<LogicUploadCertificateResponse> UploadAsync(IFormFile? certificate, bool isThirdParty);
}

internal sealed class LogicCertificateUpload(ICertificateStorageService storage) : ILogicCertificateUpload
{
    public async Task<LogicUploadCertificateResponse> UploadAsync(IFormFile? certificate, bool isThirdParty)
    {
        var response = await storage.UploadPublicCertificateAsync(new UploadCertificateRequest
        {
            Certificate = certificate,
            IsThirdParty = isThirdParty,
        }).ConfigureAwait(false);

        return new LogicUploadCertificateResponse
        {
            IsSuccess = response.IsSuccess,
            Errors = response.Errors,
            DownloadUrl = response.DownloadUrl,
        };
    }
}
