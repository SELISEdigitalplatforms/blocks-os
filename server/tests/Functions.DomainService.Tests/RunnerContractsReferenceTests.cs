using System.Xml.Linq;
using FluentAssertions;

namespace Functions.DomainService.Tests;

/// <summary>
/// The runner protocol constants come from the sandbox's Contracts project at its new home, <c>sandbox/</c>, and no
/// project reference of this test project points into <c>import/</c> (which goes away in Task 26).
/// </summary>
public class RunnerContractsReferenceTests
{
    private static string ProjectDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Functions.DomainService.Tests.csproj")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test runs from under its project directory");
        return dir!.FullName;
    }

    private static List<string> ProjectReferences(string projectDirectory) =>
        XDocument.Load(Path.Combine(projectDirectory, "Functions.DomainService.Tests.csproj"))
            .Descendants("ProjectReference")
            .Select(r => (string)r.Attribute("Include")!)
            .Select(include => Path.GetFullPath(Path.Combine(projectDirectory, include.Replace('\\', Path.DirectorySeparatorChar))))
            .ToList();

    [Fact]
    public void The_runner_contracts_come_from_sandbox()
    {
        var projectDirectory = ProjectDirectory();
        var repositoryRoot = Path.GetFullPath(Path.Combine(projectDirectory, "..", "..", ".."));
        var expected = Path.Combine(repositoryRoot, "sandbox", "src", "Blocks.FunctionRunner.Contracts", "Blocks.FunctionRunner.Contracts.csproj");

        ProjectReferences(projectDirectory).Where(p => p.EndsWith("Blocks.FunctionRunner.Contracts.csproj", StringComparison.Ordinal))
            .Should().Equal(expected);
        File.Exists(expected).Should().BeTrue();
    }

    [Fact]
    public void No_project_reference_points_into_import()
    {
        var projectDirectory = ProjectDirectory();
        var import = Path.Combine(Path.GetFullPath(Path.Combine(projectDirectory, "..", "..", "..")), "import") + Path.DirectorySeparatorChar;

        ProjectReferences(projectDirectory).Should().NotContain(p => p.StartsWith(import, StringComparison.Ordinal));
    }
}
