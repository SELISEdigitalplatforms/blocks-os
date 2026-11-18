namespace Storage.DomainService.Certificates
{
    internal interface ICertificateStorageService
    {
        Task<UploadCertificateResponse> UploadPublicCertificateAsync(UploadCertificateRequest request);
    }
}
