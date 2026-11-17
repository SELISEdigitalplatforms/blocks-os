namespace Monitor.DomainService.Shared.Services
{
    public interface IHttpHelperServices
    {
        Task<(T?, HttpResponseMessage Response)> MakeHttpRequest<T>(string clientName, string url, HttpMethod method, object? payload = null, Dictionary<string, string>? headers = null, string? token = null) where T : class;
        /// <summary>As the overload without a token. When <paramref name="cancellationToken"/> is cancelled, the request
        /// is aborted and the call throws <see cref="OperationCanceledException"/> (no response, nothing logged as an
        /// error). An HttpClient timeout, with the token not cancelled, still answers the 408 "Timeout" response.</summary>
        Task<(T?, HttpResponseMessage Response)> MakeHttpRequest<T>(string clientName, string url, HttpMethod method, object? payload, Dictionary<string, string>? headers, string? token, CancellationToken cancellationToken) where T : class;
        Task<(T?, HttpResponseMessage Response)> MakeHttpDeleteRequest<T>(string clientName, string url, HttpMethod method, object? payload = null, Dictionary<string, string>? headers = null, string? token = null) where T : class;
        Task<(T? data, E? error, HttpResponseMessage Response)> MakeHttpRequest<T, E>(string clientName, string url, HttpMethod method, object? payload = null, Dictionary<string, string>? headers = null, string? token = null) where T : class where E : class;
        Task<(T?,string)> MakeHttpGetRequest<T>(string url, string token = null, Dictionary<string, string> headers = null) where T : class;
        Task<(T?,string)> MakeHttpPostRequest<T>(object payload, string url, Dictionary<string, string> headers = null, string token = null, string contentType = "application/json") where T : class;
    }
}
