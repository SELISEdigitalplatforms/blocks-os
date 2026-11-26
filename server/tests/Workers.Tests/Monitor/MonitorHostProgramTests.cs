using System.Text.RegularExpressions;
using Blocks.Hosting.Configuration;
using FluentAssertions;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// Moved from the old monitor <c>XUnitTest/Shared/SecretsRegistrationTests.cs</c>
/// (<c>HostProgram_RegistersBlocksSecretsAfterApplicationServices</c>, rows Api and Worker) and
/// <c>XUnitTest/Shared/EntityModelsTests.cs</c> (<c>VerioSystemSettings_StoresApiKeyAndBaseUri</c>; the worker's
/// <c>VerioSystemSettings</c> is the Blocks.Hosting one now). Alert mail reads root mail-configuration passwords from
/// Blocks Secrets (blocks-monitor#253), so each host that runs monitor code must register Blocks Secrets after the
/// monitor services. The hosts are the merged Api (monitor area, shared registrations) and Monitor.Worker.
/// </summary>
public partial class MonitorHostProgramTests
{
    [Theory]
    [InlineData("Api")]
    [InlineData("Worker")]
    public void HostProgram_RegistersBlocksSecretsAfterApplicationServices(string host)
    {
        int applicationIndex, secretsIndex;
        if (host == "Api")
        {
            // AddMonitorArea registers the monitor services; SharedRegistrations.AddShared (called after it) the secrets.
            var program = Code("src/Hosts/Api/Program.cs");
            applicationIndex = program.IndexOf("services.AddMonitorArea(", StringComparison.Ordinal);
            secretsIndex = program.IndexOf("SharedRegistrations.AddShared(", StringComparison.Ordinal);
            Code("src/Hosts/Api/Composition/MonitorArea.cs").Should().Contain("services.AddMonitorServices();");
            Code("src/Hosts/Api/Composition/SharedRegistrations.cs").Should().Contain("services.AddBlocksSecrets();");
        }
        else
        {
            var program = Code("src/Hosts/Workers/Worker/Services/Monitor/MonitorWorkerPart.cs");
            applicationIndex = program.IndexOf("services.AddMonitorServices();", StringComparison.Ordinal);
            secretsIndex = program.IndexOf("services.AddBlocksSecrets();", StringComparison.Ordinal);
        }

        applicationIndex.Should().BeGreaterThan(-1);
        secretsIndex.Should().BeGreaterThan(applicationIndex, $"{host} must register Blocks Secrets after the monitor services");
    }

    [Fact]
    public void VerioSystemSettings_StoresApiKeyAndBaseUri()
    {
        var settings = new VerioSystemSettings { ApiKey = "key", BaseUri = "http://base" };

        settings.ApiKey.Should().Be("key");
        settings.BaseUri.Should().Be("http://base");
    }

    /// <summary>The file without comments, so an explanatory comment alone cannot satisfy a check.</summary>
    private static string Code(string relativeToServer) =>
        LineComment().Replace(File.ReadAllText(Path.Combine(ServerRoot(), relativeToServer)), string.Empty);

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    private static string ServerRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Blocks.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Blocks.slnx not found above " + AppContext.BaseDirectory);
    }
}
