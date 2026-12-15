using System.Text.RegularExpressions;

namespace Functions.DomainService.TenantApp
{
    /// <summary>Tenant ids the Function App accepts (they become Redis key patterns and a namespace: no glob characters).</summary>
    public static partial class FunctionAppTenantIds
    {
        [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,58}[A-Za-z0-9])?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex Pattern();

        public static bool IsValid(string? tenantId)
        {
            if (string.IsNullOrEmpty(tenantId)) return false;
            try
            {
                return Pattern().IsMatch(tenantId);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        public static void Require(string? tenantId)
        {
            if (!IsValid(tenantId)) throw FunctionAppException.BadRequest("The project id cannot be used by the function app.");
        }
    }
}
