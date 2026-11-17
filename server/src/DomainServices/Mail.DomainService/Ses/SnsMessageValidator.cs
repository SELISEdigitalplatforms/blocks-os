using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Mail.DomainService.Ses
{
    /// <summary>
    /// Checks that a message posted to the SES receiver really comes from Amazon SNS (design §7.1): the
    /// <c>SigningCertURL</c> is an https <c>.pem</c> on <c>sns.&lt;region&gt;.amazonaws.com</c>, the RSA signature over
    /// SNS's canonical string verifies with that certificate (SignatureVersion 1: SHA1, 2: SHA256), and a
    /// <c>SubscribeURL</c> is an https URL whose host ends in <c>.amazonaws.com</c>. The receiver lives in the process
    /// that holds every service's secrets; without this a forged post could make it fetch any URL.
    /// </summary>
    public interface ISnsMessageValidator
    {
        /// <summary>
        /// True when the message is genuine; false for anything refused. Throws <see cref="SnsCertificateUnavailableException"/>
        /// when the signing certificate could not be fetched, so that is not mistaken for a refusal.
        /// </summary>
        Task<bool> ValidateAsync(SnsEnvelope message, CancellationToken cancellationToken = default);
    }

    /// <summary>Fetches an SNS signing certificate. The validator only calls it for a URL that passed <see cref="SnsMessageValidator.IsSigningCertUrl"/>.</summary>
    public interface ISnsCertificateSource
    {
        Task<X509Certificate2?> GetAsync(Uri certificateUrl, CancellationToken cancellationToken);
    }

    /// <summary>
    /// The signing certificate could not be fetched (non-2xx, DNS, connection, TLS, timeout). Not a refusal: the message
    /// may be genuine, so the receiver answers 503 and SNS retries.
    /// </summary>
    public sealed class SnsCertificateUnavailableException : Exception
    {
        public SnsCertificateUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <inheritdoc />
    public sealed partial class SnsMessageValidator(ISnsCertificateSource certificates, ILogger<SnsMessageValidator> logger) : ISnsMessageValidator
    {
        // sns.<region>.amazonaws.com (and the China partition's amazonaws.com.cn), as AWS documents for SigningCertURL.
        [GeneratedRegex(@"^sns\.[a-z0-9-]+\.amazonaws\.com(\.cn)?$", RegexOptions.CultureInvariant)]
        private static partial Regex SigningHost();

        public async Task<bool> ValidateAsync(SnsEnvelope message, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            try
            {
                var canonical = CanonicalString(message);
                if (canonical is null)
                {
                    logger.LogWarning("SNS message refused: type {Type} or a field it signs is missing", message.Type);
                    return false;
                }

                if (message.Type is SnsMessageTypes.SubscriptionConfirmation or SnsMessageTypes.UnsubscribeConfirmation
                    && !IsSubscribeUrl(message.SubscribeURL))
                {
                    logger.LogWarning("SNS message refused: its SubscribeURL is not an https amazonaws.com URL");
                    return false;
                }

                var algorithm = message.SignatureVersion switch
                {
                    "1" => HashAlgorithmName.SHA1,
                    "2" => HashAlgorithmName.SHA256,
                    _ => default(HashAlgorithmName?),
                };
                if (algorithm is null || string.IsNullOrEmpty(message.Signature))
                {
                    logger.LogWarning("SNS message refused: signature version {Version} or signature missing", message.SignatureVersion);
                    return false;
                }

                if (!IsSigningCertUrl(message.SigningCertURL, out var certificateUrl))
                {
                    logger.LogWarning("SNS message refused: its SigningCertURL is not an https .pem on sns.<region>.amazonaws.com");
                    return false;
                }

                byte[] signature;
                try
                {
                    signature = Convert.FromBase64String(message.Signature);
                }
                catch (FormatException)
                {
                    logger.LogWarning("SNS message refused: the signature is not base64");
                    return false;
                }

                var certificate = await certificates.GetAsync(certificateUrl, cancellationToken).ConfigureAwait(false);
                using var rsa = certificate?.GetRSAPublicKey();
                if (rsa is null)
                {
                    logger.LogWarning("SNS message refused: no RSA signing certificate at its SigningCertURL");
                    return false;
                }

                var valid = rsa.VerifyData(Encoding.UTF8.GetBytes(canonical), signature, algorithm.Value, RSASignaturePadding.Pkcs1);
                if (!valid)
                {
                    logger.LogWarning("SNS message refused: the signature does not verify");
                }

                return valid;
            }
            catch (SnsCertificateUnavailableException)
            {
                // Not a refusal: the message may be genuine. The processor answers 503 so SNS retries.
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new SnsCertificateUnavailableException("The SNS signing certificate could not be fetched.", ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The certificate client's own timeout (the caller did not cancel).
                throw new SnsCertificateUnavailableException("Fetching the SNS signing certificate timed out.", ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "SNS message refused: the signature could not be checked");
                return false;
            }
        }

        /// <summary>An https URL on <c>sns.&lt;region&gt;.amazonaws.com</c> (default port) whose path ends in <c>.pem</c>.</summary>
        public static bool IsSigningCertUrl(string? value, out Uri url)
        {
            url = null!;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)
                || parsed.Scheme != Uri.UriSchemeHttps
                || !parsed.IsDefaultPort
                || !string.IsNullOrEmpty(parsed.UserInfo)
                || !SigningHost().IsMatch(parsed.IdnHost)
                || !parsed.AbsolutePath.EndsWith(".pem", StringComparison.Ordinal))
            {
                return false;
            }

            url = parsed;
            return true;
        }

        /// <summary>An https URL whose host ends in <c>.amazonaws.com</c> (default port, no user info).</summary>
        public static bool IsSubscribeUrl(string? value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps
            && parsed.IsDefaultPort
            && string.IsNullOrEmpty(parsed.UserInfo)
            && parsed.IdnHost.EndsWith(".amazonaws.com", StringComparison.Ordinal);

        /// <summary>
        /// The string SNS signs (AWS "Verifying the signatures of Amazon SNS messages"): name and value lines, in this
        /// order, each followed by a newline. <c>null</c> for an unknown type or a missing signed field.
        /// </summary>
        public static string? CanonicalString(SnsEnvelope message)
        {
            ArgumentNullException.ThrowIfNull(message);
            string[] names = message.Type switch
            {
                SnsMessageTypes.Notification => message.Subject is null
                    ? ["Message", "MessageId", "Timestamp", "TopicArn", "Type"]
                    : ["Message", "MessageId", "Subject", "Timestamp", "TopicArn", "Type"],
                SnsMessageTypes.SubscriptionConfirmation or SnsMessageTypes.UnsubscribeConfirmation =>
                    ["Message", "MessageId", "SubscribeURL", "Timestamp", "Token", "TopicArn", "Type"],
                _ => [],
            };
            if (names.Length == 0)
            {
                return null;
            }

            var builder = new StringBuilder();
            foreach (var name in names)
            {
                var value = name switch
                {
                    "Message" => message.Message,
                    "MessageId" => message.MessageId,
                    "Subject" => message.Subject,
                    "SubscribeURL" => message.SubscribeURL,
                    "Timestamp" => message.Timestamp,
                    "Token" => message.Token,
                    "TopicArn" => message.TopicArn,
                    _ => message.Type,
                };
                if (value is null)
                {
                    return null;
                }

                builder.Append(name).Append('\n').Append(value).Append('\n');
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// Downloads SNS signing certificates over https and keeps them per URL (SNS rotates them rarely; a handful of
    /// regions at most). The download is bounded in time and size.
    /// </summary>
    public sealed class HttpSnsCertificateSource(IHttpClientFactory httpClientFactory, TimeProvider? timeProvider = null) : ISnsCertificateSource
    {
        public const string HttpClientName = "sns-signing-certificates";
        private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(1);
        private const int MaxCertificateBytes = 64 * 1024;
        private const int MaxCached = 32;

        private readonly ConcurrentDictionary<string, X509Certificate2> _cache = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, DateTimeOffset> _failedUntil = new(StringComparer.Ordinal);
        private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

        public async Task<X509Certificate2?> GetAsync(Uri certificateUrl, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(certificateUrl);
            var key = certificateUrl.AbsoluteUri;
            if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var now = _time.GetUtcNow();
            if (_failedUntil.TryGetValue(key, out var until))
            {
                if (now < until)
                {
                    throw new SnsCertificateUnavailableException("The SNS signing certificate fetch failed a moment ago; not retried yet.");
                }

                _failedUntil.TryRemove(key, out _);
            }

            string pem;
            try
            {
                var client = httpClientFactory.CreateClient(HttpClientName);
                using var response = await client.GetAsync(certificateUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new SnsCertificateUnavailableException($"The SNS signing certificate endpoint answered {(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength > MaxCertificateBytes)
                {
                    return null;
                }

                pem = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SnsCertificateUnavailableException or HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Remember the failure for a minute so repeated anonymous posts do not each cause an outbound GET.
                if (_failedUntil.Count < MaxCached)
                {
                    _failedUntil[key] = now + FailureMemory;
                }

                throw ex as SnsCertificateUnavailableException
                    ?? new SnsCertificateUnavailableException("The SNS signing certificate could not be fetched.", ex);
            }

            if (pem.Length > MaxCertificateBytes)
            {
                return null;
            }

            var certificate = X509Certificate2.CreateFromPem(pem);
            if (_cache.Count < MaxCached)
            {
                _cache.TryAdd(key, certificate);
            }

            return certificate;
        }
    }
}
