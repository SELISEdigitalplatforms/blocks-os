using System.Text.RegularExpressions;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Logins;
using Moq;
using StackExchange.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Tenant pods must never reach the system keys (<c>fnsys:*</c>: snapshots, the OS JWKS, run grant requests and replies).
    /// The tenant Redis login only matches <c>fn:{tenant}:*</c>, whatever the tenant id, also on the Blocks Redis it falls back to.
    /// </summary>
    public sealed class FnsysIsolationTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private static readonly string[] SystemKeys =
        [
            "fnsys:snapshot:TENANTA", "fnsys:os-jwks", "fnsys:rungrant:req", "fnsys:rungrant:rep:11111111-1111-4111-8111-111111111111", "fnsys:rungrant:seen:x",
        ];

        /// <summary>Redis glob: * any text, ? one character, [..] a class, \x the character x.</summary>
        private static bool GlobMatches(string pattern, string key)
        {
            var regex = new System.Text.StringBuilder("^");
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length) regex.Append(Regex.Escape(pattern[++i].ToString()));
                else if (c == '*') regex.Append(".*");
                else if (c == '?') regex.Append('.');
                else if (c == '[') { var end = pattern.IndexOf(']', i); regex.Append(end < 0 ? @"\[" : pattern[i..(end + 1)]); if (end > 0) i = end; }
                else regex.Append(Regex.Escape(c.ToString()));
            }
            return Regex.IsMatch(key, regex.Append('$').ToString(), RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        }

        [Theory]
        [InlineData("TENANTA")]
        [InlineData("sys")]
        [InlineData("a")]
        [InlineData("Tenant-9")]
        public void TheAclRule_HasNoKeyOrChannelPattern_ThatCoversAnFnsysKey(string tenantId)
        {
            var arguments = RedisAclLoginIssuer.AclArguments(tenantId, "fn-pod-x", "pw").Select(a => (string)a).ToList();

            var patterns = arguments.Where(a => a.StartsWith('~') || a.StartsWith('&') || a.StartsWith("%", StringComparison.Ordinal)).Select(a => a[1..]).ToList();
            patterns.Should().NotBeEmpty();
            foreach (var pattern in patterns)
            {
                foreach (var key in SystemKeys) GlobMatches(pattern, key).Should().BeFalse($"pattern {pattern} must not cover {key}");
            }
            arguments.Should().NotContain("allkeys").And.NotContain("~*").And.NotContain("&*").And.NotContain("allchannels");
        }

        [Fact]
        public async Task ARealTenantLogin_IsRefusedOnEveryFnsysKey_ButWorksInItsOwnKeys()
        {
            var tenant = "T" + Guid.NewGuid().ToString("N")[..10];
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => redis.Redis.GetDatabase());
            await new RedisAclLoginIssuer(cache.Object).ApplyAsync(tenant, "fn-pod-" + tenant, "pw-" + tenant);
            var endpoint = redis.Redis.GetEndPoints().Single();
            var options = new ConfigurationOptions { User = "fn-pod-" + tenant, Password = "pw-" + tenant, AbortOnConnectFail = false };
            options.EndPoints.Add(endpoint);
            await using var pod = await ConnectionMultiplexer.ConnectAsync(options);
            var db = pod.GetDatabase();

            (await db.StringSetAsync(FunctionAppConstants.TenantKeyPrefix(tenant) + "x", "1")).Should().BeTrue();
            foreach (var key in SystemKeys)
            {
                var read = () => db.StringGetAsync(key);
                (await read.Should().ThrowAsync<RedisServerException>()).Which.Message.Should().Contain("NOPERM");
                var write = () => db.StringSetAsync(key, "x");
                (await write.Should().ThrowAsync<RedisServerException>()).Which.Message.Should().Contain("NOPERM");
            }
            var add = () => db.StreamAddAsync("fnsys:rungrant:req", "d", "{}");
            (await add.Should().ThrowAsync<RedisServerException>()).Which.Message.Should().Contain("NOPERM");
            var script = () => db.ScriptEvaluateAsync("return redis.call('GET', KEYS[1])", [(RedisKey)"fnsys:os-jwks"]);
            await script.Should().ThrowAsync<RedisServerException>("a script is checked against the same rule");
        }
    }
}
